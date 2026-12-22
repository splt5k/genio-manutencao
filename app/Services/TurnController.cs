using System.Diagnostics;

namespace Genio.Services;

public enum TurnPhase
{
    Idle,
    Running,
    Draining,
    Completed,
    Stopped
}

public enum StopOutcome
{
    None,
    Cancelled,
    PartialEffect,
    Unconfirmed
}

public sealed record StopResult(
    StopOutcome Outcome,
    long VisualReactionMs,
    bool AutoRestoreInput,
    bool EngineForceKilled,
    bool WaitingOnCritical,
    bool WaitingOnWindows,
    string Message);

/// <summary>
/// Controla epoca, turno ativo, cancelamento em etapas, drenagem de operacoes criticas/Windows
/// e restauracao automatica de rascunho quando nao houve texto nem acao executada.
/// </summary>
public sealed class TurnController
{
    private readonly object _lock = new();
    private readonly SemaphoreSlim _stopLock = new(1, 1);

    private long _sessionEpoch = 1;
    private long _turnId = 0;
    private TurnPhase _phase = TurnPhase.Idle;
    private StopOutcome _lastStopOutcome = StopOutcome.None;
    private bool _engineDirty;
    private bool _hadFirstText;
    private bool _hadExecutedAction;
    private string? _activeDrainToolName;
    private ToolClass? _activeDrainClass;
    private ExecutionGate? _activeGate;

    public event Action<TurnPhase, string>? PhaseChanged;
    public event Action<long, string>? ForceKillUnlocked;
    public event Action<string, TimeSpan>? WindowsDrainTick;

    public long SessionEpoch { get { lock (_lock) return _sessionEpoch; } }
    public long TurnId { get { lock (_lock) return _turnId; } }
    public TurnPhase Phase { get { lock (_lock) return _phase; } }
    public StopOutcome LastStopOutcome { get { lock (_lock) return _lastStopOutcome; } }
    public bool EngineDirty { get { lock (_lock) return _engineDirty; } }
    public bool HadFirstText { get { lock (_lock) return _hadFirstText; } }
    public bool HadExecutedAction { get { lock (_lock) return _hadExecutedAction; } }
    public string? ActiveDrainToolName { get { lock (_lock) return _activeDrainToolName; } }
    public ToolClass? ActiveDrainClass { get { lock (_lock) return _activeDrainClass; } }
    public bool IsDraining { get { lock (_lock) return _phase == TurnPhase.Draining; } }

    public long BumpEpoch()
    {
        lock (_lock)
        {
            _sessionEpoch++;
            return _sessionEpoch;
        }
    }

    public (long epoch, long turnId) BeginTurn(bool bumpEpoch = false)
    {
        long epoch;
        long turnId;
        lock (_lock)
        {
            if (bumpEpoch) _sessionEpoch++;
            _turnId++;
            _phase = TurnPhase.Running;
            _lastStopOutcome = StopOutcome.None;
            _hadFirstText = false;
            _hadExecutedAction = false;
            _activeDrainToolName = null;
            _activeDrainClass = null;
            epoch = _sessionEpoch;
            turnId = _turnId;
        }
        PhaseChanged?.Invoke(TurnPhase.Running, "Turno iniciado");
        return (epoch, turnId);
    }

    public bool IsCurrent(long epoch, long turnId)
    {
        lock (_lock)
        {
            return _sessionEpoch == epoch && _turnId == turnId && _phase == TurnPhase.Running;
        }
    }

    public void MarkFirstText(long epoch, long turnId)
    {
        lock (_lock)
        {
            if (_sessionEpoch == epoch && _turnId == turnId)
                _hadFirstText = true;
        }
    }

    public void MarkActionExecuted(long epoch, long turnId)
    {
        lock (_lock)
        {
            if (_sessionEpoch == epoch && _turnId == turnId)
                _hadExecutedAction = true;
        }
    }

    public void CompleteTurn(long epoch, long turnId)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessionEpoch == epoch && _turnId == turnId && _phase == TurnPhase.Running)
            {
                _phase = TurnPhase.Completed;
                _activeDrainToolName = null;
                _activeDrainClass = null;
                changed = true;
            }
        }
        if (changed) PhaseChanged?.Invoke(TurnPhase.Completed, "Concluido");
    }

    public void ClearEngineDirty()
    {
        lock (_lock) _engineDirty = false;
    }

    /// <summary>
    /// Acionado pela UI apos o tempo de drenagem de uma operacao LocalCritical expirar e o usuario confirmar.
    /// Nunca mata operacoes WindowsDelegated.
    /// </summary>
    public void NotifyForceKillRequested()
    {
        ExecutionGate? gate;
        lock (_lock) gate = _activeGate;
        gate?.ForceKillActiveCritical();
    }

    public async Task<StopResult> StopAsync(
        Action onImmediateFreeze,
        Func<int, Task<bool>>? cancelEngineNative,
        Func<Task>? forceKillEngine,
        ExecutionGate? gate,
        int engineTimeoutMs = 500,
        int criticalDrainTimeoutMs = 15000,
        CancellationToken callerCt = default)
    {
        long startTicks = Stopwatch.GetTimestamp();
        await _stopLock.WaitAsync(callerCt).ConfigureAwait(false);
        try
        {
            long stoppedTurnId;
            bool hadFirstText;
            bool hadExecutedAction;
            var windowsTool = gate?.ActiveWindowsDelegatedTool();
            var criticalTool = gate?.ActiveCriticalTool();
            bool waitingWindows = windowsTool != null;
            bool waitingCritical = !waitingWindows && criticalTool != null;

            lock (_lock)
            {
                _sessionEpoch++;
                stoppedTurnId = _turnId;
                hadFirstText = _hadFirstText;
                hadExecutedAction = _hadExecutedAction;
                _activeGate = gate;

                if (waitingWindows)
                {
                    _phase = TurnPhase.Draining;
                    _activeDrainToolName = windowsTool!.ToolName;
                    _activeDrainClass = ToolClass.WindowsDelegated;
                }
                else if (waitingCritical)
                {
                    _phase = TurnPhase.Draining;
                    _activeDrainToolName = criticalTool!.ToolName;
                    _activeDrainClass = ToolClass.LocalCritical;
                }
                else
                {
                    _phase = TurnPhase.Stopped;
                    _activeDrainToolName = null;
                    _activeDrainClass = null;
                }
            }

            gate?.SetBlocked(true);
            try { onImmediateFreeze?.Invoke(); }
            catch (Exception ex) { Paths.Log("turn freeze error: " + ex.Message); }

            long visualReactionMs = (long)Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            if (waitingWindows)
                PhaseChanged?.Invoke(TurnPhase.Draining, "O Windows está concluindo esta etapa");
            else if (waitingCritical)
                PhaseChanged?.Invoke(TurnPhase.Draining, $"Aguardando '{criticalTool!.ToolName}' concluir");
            else
                PhaseChanged?.Invoke(TurnPhase.Stopped, "Cancelado");

            bool engineForceKilled = false;
            bool nativeCancelled = false;
            if (cancelEngineNative != null)
            {
                try
                {
                    var cancelTask = cancelEngineNative(engineTimeoutMs);
                    var delayTask = Task.Delay(engineTimeoutMs);
                    var finished = await Task.WhenAny(cancelTask, delayTask).ConfigureAwait(false);
                    if (finished == cancelTask)
                        nativeCancelled = await cancelTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Paths.Log("engine cancel error: " + ex.Message);
                    nativeCancelled = false;
                }
            }

            if (!nativeCancelled)
            {
                if (forceKillEngine != null)
                {
                    try { await forceKillEngine().ConfigureAwait(false); }
                    catch (Exception ex) { Paths.Log("engine force kill error: " + ex.Message); }
                }
                lock (_lock) _engineDirty = true;
                engineForceKilled = true;
            }

            gate?.TerminateInterruptibleTools();

            bool stillPendingAfterCallerCancel = false;
            if (waitingWindows && windowsTool != null)
            {
                var drainSw = Stopwatch.StartNew();
                while (!windowsTool.Completion.Task.IsCompleted)
                {
                    WindowsDrainTick?.Invoke("O Windows está concluindo esta etapa", drainSw.Elapsed);
                    try
                    {
                        var finished = await Task.WhenAny(
                            windowsTool.Completion.Task,
                            Task.Delay(500, callerCt)).ConfigureAwait(false);
                        if (finished == windowsTool.Completion.Task) break;
                    }
                    catch (OperationCanceledException)
                    {
                        stillPendingAfterCallerCancel = !windowsTool.Completion.Task.IsCompleted;
                        break;
                    }
                }
            }
            else if (waitingCritical && criticalTool != null)
            {
                bool completedInTime = false;
                try
                {
                    var delayTask = Task.Delay(Math.Max(0, criticalDrainTimeoutMs), callerCt);
                    var finished = await Task.WhenAny(criticalTool.Completion.Task, delayTask).ConfigureAwait(false);
                    completedInTime = finished == criticalTool.Completion.Task;
                }
                catch (OperationCanceledException)
                {
                    stillPendingAfterCallerCancel = !criticalTool.Completion.Task.IsCompleted;
                }

                if (!completedInTime && !stillPendingAfterCallerCancel)
                {
                    int sec = Math.Max(1, criticalDrainTimeoutMs / 1000);
                    ForceKillUnlocked?.Invoke(
                        stoppedTurnId,
                        $"A operação '{criticalTool.ToolName}' ainda não terminou após {sec}s. Você pode continuar aguardando ou forçar o encerramento.");

                    try
                    {
                        await criticalTool.Completion.Task.WaitAsync(callerCt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        stillPendingAfterCallerCancel = !criticalTool.Completion.Task.IsCompleted;
                    }
                }
            }

            StopOutcome outcome;
            string message;
            if (stillPendingAfterCallerCancel)
            {
                outcome = StopOutcome.Unconfirmed;
                message = "Cancelamento não confirmado";
            }
            else if (hadExecutedAction || waitingCritical || waitingWindows)
            {
                outcome = StopOutcome.PartialEffect;
                message = "Encerrado com efeito parcial";
            }
            else
            {
                outcome = StopOutcome.Cancelled;
                message = "Cancelado";
            }

            lock (_lock)
            {
                _phase = TurnPhase.Stopped;
                _lastStopOutcome = outcome;
                _activeDrainToolName = null;
                _activeDrainClass = null;
            }

            PhaseChanged?.Invoke(TurnPhase.Stopped, message);

            bool autoRestoreInput = !hadFirstText && !hadExecutedAction;
            return new StopResult(
                Outcome: outcome,
                VisualReactionMs: visualReactionMs,
                AutoRestoreInput: autoRestoreInput,
                EngineForceKilled: engineForceKilled,
                WaitingOnCritical: waitingCritical,
                WaitingOnWindows: waitingWindows,
                Message: message);
        }
        finally
        {
            lock (_lock) _activeGate = null;
            _stopLock.Release();
        }
    }
}
