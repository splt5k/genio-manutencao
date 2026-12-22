using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Genio.Services;

public enum EngineMode { Rapido, Seguro, Completo }

public enum EngineEventKind { Ready, Delta, Step, TurnDone, Error, Exited, ConversationLost }

public sealed record EngineEvent(
    EngineEventKind Kind,
    string Text = "",
    string StepType = "",
    string StepState = "",
    string? ConversationId = null,
    bool IsQuota = false,
    TokenUsage? Usage = null,
    bool IsAuth = false);

/// <summary>Uso de tokens de um turno, como o agy informa no evento result. "Input" é o que o agy devolve (o cache vem junto, não é subtraído).</summary>
public sealed record TokenUsage(long Input, long Output, long Thinking, long CacheRead)
{
    public long Total => Input + Output + Thinking;
    public static string K(long n) => n >= 1000 ? (n / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + " mil" : n.ToString();
    /// <summary>Ex.: "12,8 mil entrada (8,1 mil em cache) · 350 saída".</summary>
    public string Label() => $"{K(Input)} entrada" + (CacheRead > 0 ? $" ({K(CacheRead)} em cache)" : "") + $" · {K(Output + Thinking)} saída";
    public static TokenUsage? From(System.Text.Json.JsonElement res)
    {
        if (!res.TryGetProperty("usage", out var u) || u.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        long G(string n) => u.TryGetProperty(n, out var v) && v.TryGetInt64(out var l) ? l : 0;
        var t = new TokenUsage(G("input_tokens"), G("output_tokens"), G("thinking_tokens"), G("cache_read_tokens"));
        return t.Total > 0 ? t : null;
    }
}

public interface IEngine : IAsyncDisposable
{
    event Action<EngineEvent>? Event;
    bool IsRunning { get; }
    bool Busy { get; }
    Task StartAsync();
    Task SendAsync(string text);
    /// <summary>Interrompe o turno em andamento (reinicia o processo mantendo a conversa).</summary>
    Task CancelAsync();
}

/// <summary>Ponte com o agy via stream-json (um processo, uma conversa, vários turnos).</summary>
public sealed class AgyEngine : IEngine
{
    private readonly string _agyPath;
    private readonly string _machineId;
    private readonly EngineMode _mode;
    private readonly string _model;
    private string? _conversationId;
    private Process? _proc;
    private StreamWriter? _stdin;
    private int _busy;
    private int _stopping;
    private bool _suppressResult;

    public event Action<EngineEvent>? Event;
    public string? ConversationId => _conversationId;
    public bool IsRunning => _proc is { HasExited: false };
    public bool Busy => Volatile.Read(ref _busy) == 1;

    private readonly bool _readOnly;

    /// <param name="readOnly">Subagente de coleta: <c>--mode plan</c> (o agy executa leitura e recusa escrita; validado em teste) e não registra o MCP de novo.</param>
    public AgyEngine(string agyPath, string machineId, EngineMode mode, string? conversationId, string model = "", bool readOnly = false)
    {
        _agyPath = agyPath; _machineId = machineId; _mode = mode; _conversationId = conversationId; _model = model; _readOnly = readOnly;
    }

    /// <summary>Registra (ou atualiza o caminho de) o servidor MCP de diagnóstico no agy deste PC. Falha aqui nunca impede o chat.</summary>
    private void RegisterMcp(string home)
    {
        try
        {
            string? self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return;
            var psi = new ProcessStartInfo(_agyPath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Paths.Workspace(_machineId),
            };
            foreach (var a in new[] { "mcp", "add", "genio-diagnostico", "--", self, "--mcp" }) psi.ArgumentList.Add(a);
            psi.Environment["USERPROFILE"] = home;
            psi.Environment["HOME"] = home;
            using var p = Process.Start(psi);
            if (p != null && !p.WaitForExit(8000)) { try { p.Kill(true); } catch { } }
        }
        catch (Exception ex) { Paths.Log("mcp add: " + ex.Message); }
    }

    public Task StartAsync()
    {
        Paths.EnsurePc(_machineId);
        string home = Paths.AgyHome(_machineId);

        var psi = new ProcessStartInfo
        {
            FileName = _agyPath,
            WorkingDirectory = Paths.Workspace(_machineId),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--input-format", "stream-json", "--output-format", "stream-json", "-p=" })
            psi.ArgumentList.Add(a);
        // O print mode do agy não tem como responder a pedidos de aprovação; por isso o motor sempre aprova sozinho
        // e o modo Seguro é garantido pela conversa (a IA descreve e espera o "pode" do técnico; ver Prompts.ModeNote).
        psi.ArgumentList.Add("--dangerously-skip-permissions");
        if (_model.Length > 0) { psi.ArgumentList.Add("--model"); psi.ArgumentList.Add(_model); }
        if (_readOnly) { psi.ArgumentList.Add("--mode"); psi.ArgumentList.Add("plan"); }
        if (!string.IsNullOrEmpty(_conversationId))
        {
            psi.ArgumentList.Add("--conversation");
            psi.ArgumentList.Add(_conversationId);
        }
        // Todo o estado do agy (conversas, cache) vai para a pasta deste PC no pendrive.
        psi.Environment["USERPROFILE"] = home;
        psi.Environment["HOME"] = home;

        if (!_readOnly) RegisterMcp(home);   // vários "agy mcp add" ao mesmo tempo na mesma pasta disputariam o arquivo de configuração

        _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _proc.Exited += (_, _) =>
        {
            if (Volatile.Read(ref _stopping) == 0) Emit(new EngineEvent(EngineEventKind.Exited, "O motor de IA foi encerrado."));
        };
        _proc.Start();
        _job?.Dispose(); _job = ProcJob.Create(); _job?.Assign(_proc);
        _stdin = _proc.StandardInput;
        _stdin.AutoFlush = true;
        _ = Task.Run(() => ReadLoop(_proc.StandardOutput));
        _ = Task.Run(() => ErrLoop(_proc.StandardError));
        Paths.Log($"agy iniciado (modo {_mode}, conversa {_conversationId ?? "nova"})");
        return Task.CompletedTask;
    }

    public async Task SendAsync(string text)
    {
        if (_stdin == null || !IsRunning) throw new InvalidOperationException("Motor parado.");
        Interlocked.Exchange(ref _busy, 1);
        string line = JsonSerializer.Serialize(new
        {
            @event = "user",
            message = new { content = text }
        });
        await _stdin.WriteLineAsync(line);
    }

    public async Task CancelAsync()
    {
        await StopProcessAsync(force: true);
        Interlocked.Exchange(ref _busy, 0);
        Interlocked.Exchange(ref _stopping, 0);
        await StartAsync();
        Emit(new EngineEvent(EngineEventKind.TurnDone, "(interrompido)"));
    }

    private async Task ReadLoop(StreamReader r)
    {
        try
        {
            string? line;
            while ((line = await r.ReadLineAsync()) != null)
            {
                if (line.Length == 0) continue;
                if (line[0] != '{') { HandleText(line); continue; }
                try { HandleJson(line); }
                catch (JsonException) { HandleText(line); }
            }
        }
        catch { }
    }

    private async Task ErrLoop(StreamReader r)
    {
        try
        {
            string? line;
            while ((line = await r.ReadLineAsync()) != null) { if (line.Length > 0) HandleText(line); }
        }
        catch { }
    }

    private void HandleText(string line)
    {
        Paths.Log("agy: " + line);
        if (AgyAuth.IsPrompt(line))
        {
            // Mata na hora: o agy ficaria 60 s esperando um código no stdin (e a mensagem do técnico cairia ali).
            AgyAuth.Needed = true;
            Interlocked.Exchange(ref _stopping, 1);
            _suppressResult = true;
            try { _proc?.Kill(true); } catch { }
            Interlocked.Exchange(ref _busy, 0);
            Emit(new EngineEvent(EngineEventKind.Error, "O motor de IA pediu login.", IsAuth: true));
            return;
        }
        // "error: ..." / "AGY_ERROR: ..." já chegam também no evento result; aqui só registramos em log,
        // exceto a conversa inexistente (ex.: pasta do agy apagada): o app recomeça com o resumo do histórico.
        if (!string.IsNullOrEmpty(_conversationId)
            && line.Contains("conversation", StringComparison.OrdinalIgnoreCase)
            && line.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Exchange(ref _stopping, 1);
            _suppressResult = true;
            Emit(new EngineEvent(EngineEventKind.ConversationLost));
        }
    }

    private void HandleJson(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        string ev = root.TryGetProperty("event", out var e) ? e.GetString() ?? "" : "";
        switch (ev)
        {
            case "init":
                if (root.TryGetProperty("conversation_id", out var cid)) _conversationId = cid.GetString();
                Emit(new EngineEvent(EngineEventKind.Ready, ConversationId: _conversationId));
                break;
            case "step_update":
                {
                    var su = root.GetProperty("step_update");
                    string id = su.TryGetProperty("conversation_id", out var c) ? c.GetString() ?? "" : "";
                    if (id != "") _conversationId = id;
                    string type = su.TryGetProperty("step_type", out var t) ? t.GetString() ?? "" : "";
                    string state = su.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "";
                    string delta = su.TryGetProperty("text_delta", out var d) ? d.GetString() ?? "" : "";
                    if (type == "agent_response" && delta.Length > 0)
                        Emit(new EngineEvent(EngineEventKind.Delta, delta, type, state, _conversationId));
                    else if (type is not ("user_input" or "agent_response" or "error_message"))
                    {
                        Paths.Log($"passo: {type} {state}");
                        Emit(new EngineEvent(EngineEventKind.Step, "", type, state, _conversationId));
                    }
                    break;
                }
            case "result":
                {
                    if (_suppressResult) { _suppressResult = false; break; }
                    var res = root.GetProperty("result");
                    string status = res.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
                    Interlocked.Exchange(ref _busy, 0);
                    if (status == "SUCCESS")
                        Emit(new EngineEvent(EngineEventKind.TurnDone,
                            res.TryGetProperty("response", out var rp) ? rp.GetString() ?? "" : "",
                            ConversationId: _conversationId, Usage: TokenUsage.From(res)));
                    else
                    {
                        string err = res.TryGetProperty("error", out var er) ? er.GetString() ?? "Erro desconhecido." : "Erro desconhecido.";
                        bool quota = err.Contains("quota", StringComparison.OrdinalIgnoreCase)
                                     || err.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase);
                        Emit(new EngineEvent(EngineEventKind.Error, err, IsQuota: quota));
                    }
                    break;
                }
        }
    }

    private void Emit(EngineEvent e)
    {
        try { Event?.Invoke(e); } catch (Exception ex) { Paths.Log("Erro no handler: " + ex.Message); }
    }

    private ProcJob? _job;

    private async Task StopProcessAsync(bool force = false)
    {
        Interlocked.Exchange(ref _stopping, 1);
        try { _stdin?.Close(); } catch { }
        var p = _proc;
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    if (force || !await Task.Run(() => p.WaitForExit(800))) p.Kill(entireProcessTree: true);
                }
            }
            catch { }
            p.Dispose();
        }
        try { _job?.Terminate(); } catch { }   // mata também o que o motor iniciou e se desligou do pai
        _job?.Dispose(); _job = null;
        _proc = null; _stdin = null;
    }

    public async ValueTask DisposeAsync() => await StopProcessAsync();
}

/// <summary>Motor simulado (GENIO_DEMO=1): permite testar a interface sem gastar cota da conta.</summary>
public sealed class DemoEngine : IEngine
{
    private int _busy;
    public event Action<EngineEvent>? Event;
    public bool IsRunning { get; private set; }
    public bool Busy => Volatile.Read(ref _busy) == 1;

    public Task StartAsync()
    {
        IsRunning = true;
        Event?.Invoke(new EngineEvent(EngineEventKind.Ready, ConversationId: "demo-" + Guid.NewGuid().ToString("N")[..8]));
        return Task.CompletedTask;
    }

    public Task SendAsync(string text)
    {
        Interlocked.Exchange(ref _busy, 1);
        int gen = Volatile.Read(ref _gen);
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            Event?.Invoke(new EngineEvent(EngineEventKind.Step, "", "run_command", "ACTIVE"));
            await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("GENIO_DEMO_SLOW"), out int slowMs) ? slowMs : 900);
            if (gen != Volatile.Read(ref _gen)) return;   // cancelado enquanto "executava"
            Event?.Invoke(new EngineEvent(EngineEventKind.Step, "", "run_command", "DONE"));
            string shown = text.Contains("[FIM DO CONTEXTO]") ? text[(text.IndexOf("[FIM DO CONTEXTO]") + 17)..].Trim() : text;
            string reply = "Entendi: **" + PcStore.Trunc(shown, 60) + "**.\n\nVou checar o essencial e te aviso. Exemplo de comando:\n\n```powershell\nGet-Volume | Select DriveLetter, SizeRemaining\n```\n\nUse `sfc /scannow` só se houver sinais de corrupção.";
            foreach (var chunk in reply.Chunk(6))
            {
                await Task.Delay(25);
                Event?.Invoke(new EngineEvent(EngineEventKind.Delta, new string(chunk), "agent_response", "ACTIVE"));
            }
            Interlocked.Exchange(ref _busy, 0);
            TokenUsage? demoUsage = null;
#if DEBUG
            if (long.TryParse(Environment.GetEnvironmentVariable("GENIO_DEMO_INPUT"), out var din)) demoUsage = new TokenUsage(din, 300, 0, 0);
#endif
            Event?.Invoke(new EngineEvent(EngineEventKind.TurnDone, reply, Usage: demoUsage));
        });
        return Task.CompletedTask;
    }

    private int _gen;

    public Task CancelAsync()
    {
        Interlocked.Increment(ref _gen);
        Interlocked.Exchange(ref _busy, 0);
        Event?.Invoke(new EngineEvent(EngineEventKind.TurnDone, "(interrompido)"));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() { IsRunning = false; return ValueTask.CompletedTask; }
}
