using System.Diagnostics;
using System.Text;

namespace Genio.Services;

public sealed record ToolExecResult(
    bool Success,
    bool Blocked,
    string Output,
    string? RawLogPath,
    string? Error,
    bool IsMutation,
    string? ActionId,
    ToolClass Class);

public sealed class ActiveExecution
{
    public ActiveExecution(
        ProcJob? job,
        ToolClass toolClass,
        string toolName,
        CancellationTokenSource cts,
        TaskCompletionSource<bool> completion)
    {
        Job = job;
        Class = toolClass;
        ToolName = toolName;
        Cts = cts;
        Completion = completion;
        StartedUtc = DateTime.UtcNow;
    }

    public ProcJob? Job { get; }
    public ToolClass Class { get; }
    public string ToolName { get; }
    public CancellationTokenSource Cts { get; }
    public TaskCompletionSource<bool> Completion { get; }
    public DateTime StartedUtc { get; }
}

/// <summary>
/// Porta unica de execucao de ferramentas: impoe limite por turno, bloqueio de duplicatas,
/// isolamento por ProcJob e registro obrigatorio no ActionJournal para mutacoes.
/// </summary>
public sealed class ExecutionGate
{
    public const int MaxCallsPerTurn = 8;

    private readonly object _lock = new();
    private readonly List<ActiveExecution> _active = new();
    private readonly HashSet<string> _seenCalls = new(StringComparer.OrdinalIgnoreCase);

    private long _turnEpoch;
    private long _turnId;
    private int _callsThisTurn;
    private bool _blocked;

    public void ResetTurn(long epoch, long turnId)
    {
        lock (_lock)
        {
            _turnEpoch = epoch;
            _turnId = turnId;
            _callsThisTurn = 0;
            _seenCalls.Clear();
            _blocked = false;
        }
    }

    public void SetBlocked(bool blocked)
    {
        lock (_lock) _blocked = blocked;
    }

    public ActiveExecution? ActiveCriticalTool()
    {
        lock (_lock)
        {
            return _active.FirstOrDefault(a => a.Class == ToolClass.LocalCritical);
        }
    }

    public ActiveExecution? ActiveWindowsDelegatedTool()
    {
        lock (_lock)
        {
            return _active.FirstOrDefault(a => a.Class == ToolClass.WindowsDelegated);
        }
    }

    public int TerminateInterruptibleTools()
    {
        List<ActiveExecution> targets;
        lock (_lock)
        {
            targets = _active.Where(a => a.Class == ToolClass.Interruptible).ToList();
        }
        foreach (var exec in targets)
        {
            try { exec.Cts.Cancel(); } catch { }
            try { exec.Job?.Terminate(); } catch { }
        }
        return targets.Count;
    }

    /// <summary>
    /// Mata operacoes LocalCritical ativas. Nunca afeta operacoes WindowsDelegated.
    /// </summary>
    public int ForceKillActiveCritical()
    {
        List<ActiveExecution> targets;
        lock (_lock)
        {
            targets = _active.Where(a => a.Class == ToolClass.LocalCritical).ToList();
        }
        foreach (var exec in targets)
        {
            try { exec.Cts.Cancel(); } catch { }
            try { exec.Job?.Terminate(); } catch { }
        }
        return targets.Count;
    }

    public async Task<ToolExecResult> ExecuteReadAsync(
        long epoch,
        long turnId,
        string toolName,
        string argsJson,
        Func<ProcJob, CancellationToken, Task<string>> runner,
        string? machineId = null,
        Func<string, string>? outputFilter = null,
        CancellationToken ct = default)
    {
        var spec = ToolPolicy.ResolveSpec(toolName);
        if (spec.IsMutation)
        {
            return new ToolExecResult(
                false, true, "", null,
                $"Ferramenta '{toolName}' é de alteração e não pode rodar no fluxo de leitura.",
                IsMutation: true, ActionId: null, Class: spec.Class);
        }

        string? blockReason = TryReserveCall(epoch, turnId, toolName, argsJson);
        if (blockReason != null)
        {
            return new ToolExecResult(false, true, "", null, blockReason, false, null, spec.Class);
        }

        var job = ProcJob.Create();
        if (job == null)
        {
            return new ToolExecResult(
                false, false, "", null,
                "Falha ao criar Job Object isolado para a ferramenta.",
                false, null, spec.Class);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var exec = new ActiveExecution(
            job,
            ToolClass.Interruptible,
            toolName,
            linkedCts,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

        lock (_lock) _active.Add(exec);
        try
        {
            string rawOutput = await runner(job, linkedCts.Token).ConfigureAwait(false);
            string? rawLogPath = TrySaveRawToolLog(machineId, toolName, rawOutput);
            string finalOutput = outputFilter != null ? outputFilter(rawOutput) : rawOutput;
            return new ToolExecResult(true, false, finalOutput, rawLogPath, null, false, null, ToolClass.Interruptible);
        }
        catch (OperationCanceledException)
        {
            return new ToolExecResult(false, false, "", null, "Execução cancelada.", false, null, ToolClass.Interruptible);
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, false, "", null, ex.Message, false, null, ToolClass.Interruptible);
        }
        finally
        {
            lock (_lock) _active.Remove(exec);
            exec.Completion.TrySetResult(true);
            try { job.Terminate(); } catch { }
            job.Dispose();
        }
    }

    public async Task<ToolExecResult> ExecuteMutationAsync(
        long epoch,
        long turnId,
        ActionJournal journal,
        string machineId,
        string toolName,
        string targetKey,
        string description,
        string risk,
        string commandText,
        string stateBeforeJson,
        string expectedAfterJson,
        Func<ProcJob?, CancellationToken, Task<(bool ok, string stateAfterJson, string output, string quarantineId)>> runner,
        Action<string[]>? onInvalidateCache = null,
        CancellationToken ct = default)
    {
        var spec = ToolPolicy.ResolveSpec(toolName, commandText);

        if (Paths.IsReadOnly)
        {
            return new ToolExecResult(
                false, true, "", null,
                "Modo somente leitura - alteração bloqueada.",
                true, null, spec.Class);
        }

        if (journal == null)
        {
            return new ToolExecResult(
                false, true, "", null,
                "Diário indisponível - alteração bloqueada.",
                true, null, spec.Class);
        }

        if (journal.IsTargetLocked(targetKey))
        {
            return new ToolExecResult(
                false, true, "", null,
                $"Alvo '{targetKey}' bloqueado por estado não confirmado no diário.",
                true, null, spec.Class);
        }

        string normKey = $"{targetKey}|{commandText}";
        string? blockReason = TryReserveCall(epoch, turnId, toolName, normKey);
        if (blockReason != null)
        {
            return new ToolExecResult(false, true, "", null, blockReason, true, null, spec.Class);
        }

        string actionId = Guid.NewGuid().ToString("N")[..12];
        try
        {
            journal.WriteIntent(
                epoch, turnId, actionId, toolName, spec.Reversible,
                targetKey, description, risk, commandText,
                stateBeforeJson, expectedAfterJson);
        }
        catch (InvalidOperationException ex)
        {
            return new ToolExecResult(false, true, "", null, ex.Message, true, actionId, spec.Class);
        }

        // WindowsDelegated nunca recebe ProcJob para evitar encerramento forçado acidental.
        ProcJob? job = spec.Class == ToolClass.LocalCritical ? ProcJob.Create() : null;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var exec = new ActiveExecution(
            job,
            spec.Class,
            toolName,
            linkedCts,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

        lock (_lock) _active.Add(exec);
        try
        {
            var (ok, stateAfterJson, output, quarantineId) = await runner(job, linkedCts.Token).ConfigureAwait(false);
            string outcome = ok ? "applied" : "failed";
            try
            {
                journal.WriteResult(
                    epoch, turnId, actionId, toolName, spec.Reversible,
                    targetKey, description, risk, stateAfterJson, outcome, quarantineId);
            }
            catch (Exception jex)
            {
                Paths.Log($"journal result write failed ({actionId}): {jex.Message}");
                return new ToolExecResult(
                    false, false, output, null,
                    $"Ação executada, mas falha ao gravar resultado no diário: {jex.Message}",
                    true, actionId, spec.Class);
            }

            if (ok)
            {
                var cats = ToolPolicy.AffectedCacheCategories(toolName);
                if (cats.Length > 0) onInvalidateCache?.Invoke(cats);
            }

            return new ToolExecResult(
                ok, false, output, null,
                ok ? null : "Alteração não concluída com sucesso.",
                true, actionId, spec.Class);
        }
        catch (OperationCanceledException)
        {
            try
            {
                journal.WriteResult(
                    epoch, turnId, actionId, toolName, spec.Reversible,
                    targetKey, description, risk, "", "unconfirmed");
            }
            catch { }
            return new ToolExecResult(false, false, "", null, "Execução interrompida - estado não confirmado.", true, actionId, spec.Class);
        }
        catch (Exception ex)
        {
            try
            {
                journal.WriteResult(
                    epoch, turnId, actionId, toolName, spec.Reversible,
                    targetKey, description, risk, "", "failed");
            }
            catch { }
            return new ToolExecResult(false, false, "", null, ex.Message, true, actionId, spec.Class);
        }
        finally
        {
            lock (_lock) _active.Remove(exec);
            exec.Completion.TrySetResult(true);
            job?.Dispose();
        }
    }

    public Task<ToolExecResult> RunInterruptibleProcessAsync(
        long epoch,
        long turnId,
        string toolName,
        string fileName,
        string arguments,
        int timeoutMs = 30000,
        CancellationToken ct = default)
    {
        string argsJson = $"{fileName} {arguments}";
        return ExecuteReadAsync(
            epoch,
            turnId,
            toolName,
            argsJson,
            async (job, token) =>
            {
                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    }
                };

                proc.Start();
                job.Assign(proc);

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeoutCts.CancelAfter(Math.Max(100, timeoutMs));
                try
                {
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { job.Terminate(); } catch { }
                    if (token.IsCancellationRequested) throw;
                    throw new TimeoutException($"Comando '{toolName}' excedeu {timeoutMs / 1000}s.");
                }

                string stdout = await stdoutTask.ConfigureAwait(false);
                string stderr = await stderrTask.ConfigureAwait(false);
                if (proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
                    return $"{stdout}\n[stderr ({proc.ExitCode})]\n{stderr}".Trim();
                return stdout;
            },
            ct: ct);
    }

    private string? TryReserveCall(long epoch, long turnId, string toolName, string argsRaw)
    {
        lock (_lock)
        {
            if (_blocked)
                return "Execução bloqueada enquanto o turno está parando ou drenando.";

            if (epoch != _turnEpoch || turnId != _turnId)
            {
                _turnEpoch = epoch;
                _turnId = turnId;
                _callsThisTurn = 0;
                _seenCalls.Clear();
            }

            if (_callsThisTurn >= MaxCallsPerTurn)
                return $"Limite de {MaxCallsPerTurn} chamadas de ferramenta por turno atingido.";

            string normalized = NormalizeArgs(argsRaw);
            string key = $"{toolName.Trim().ToLowerInvariant()}|{normalized}";
            if (!_seenCalls.Add(key))
                return $"Chamada duplicada bloqueada no mesmo turno: '{toolName}'.";

            _callsThisTurn++;
            return null;
        }
    }

    private static string NormalizeArgs(string argsRaw)
    {
        if (string.IsNullOrWhiteSpace(argsRaw)) return "";
        return string.Join(" ", argsRaw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? TrySaveRawToolLog(string? machineId, string toolName, string content)
    {
        if (Paths.IsReadOnly || string.IsNullOrWhiteSpace(machineId) || string.IsNullOrEmpty(content))
            return null;
        try
        {
            string dir = Paths.ToolLogsDir(machineId);
            Directory.CreateDirectory(dir);
            string safeTool = string.Concat(toolName.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'));
            if (string.IsNullOrEmpty(safeTool)) safeTool = "tool";
            string file = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{safeTool}.log");
            File.WriteAllText(file, content, Encoding.UTF8);
            return file;
        }
        catch
        {
            return null;
        }
    }
}
