using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Genio.Services;

public enum ReconcileOutcome
{
    Applied,
    NotApplied,
    Unconfirmed
}

public sealed record JournalRecord(
    long Seq,
    long SessionEpoch,
    long TurnId,
    string ActionId,
    string Phase,
    string MachineId,
    string ToolName,
    ReversibleKind ReversibleKind,
    string TargetKey,
    string Description,
    string Risk,
    string CommandText,
    string StateBeforeJson,
    string ExpectedAfterJson,
    string StateAfterJson,
    string Outcome,
    string QuarantineId,
    string UtcMeta,
    string Checksum);

/// <summary>
/// Diario append-only de acoes com checksum SHA-256, recuperacao de intencoes orfas e bloqueio de alvo nao confirmado.
/// </summary>
public sealed class ActionJournal
{
    private readonly string _machineId;
    private readonly string _filePath;
    private readonly object _lock = new();
    private readonly List<JournalRecord> _records = new();
    private readonly HashSet<string> _lockedTargets = new(StringComparer.OrdinalIgnoreCase);
    private long _nextSeq = 1;

    public ActionJournal(string machineId, string? customFilePath = null)
    {
        _machineId = machineId;
        _filePath = string.IsNullOrWhiteSpace(customFilePath) ? Paths.JournalFile(machineId) : customFilePath;
    }

    public string FilePath => _filePath;
    public int CorruptedLinesSkipped { get; private set; }

    public IReadOnlyList<JournalRecord> Records
    {
        get { lock (_lock) return _records.ToList(); }
    }

    public IReadOnlyCollection<string> LockedTargets
    {
        get { lock (_lock) return _lockedTargets.ToList(); }
    }

    public bool IsTargetLocked(string targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return false;
        lock (_lock) return _lockedTargets.Contains(targetKey.Trim());
    }

    public void UnlockTarget(string targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return;
        lock (_lock) _lockedTargets.Remove(targetKey.Trim());
    }

    public static string ComputeChecksum(JournalRecord r)
    {
        string canonical = string.Join(
            "\n",
            r.Seq,
            r.SessionEpoch,
            r.TurnId,
            r.ActionId ?? "",
            r.Phase ?? "",
            r.MachineId ?? "",
            r.ToolName ?? "",
            (int)r.ReversibleKind,
            r.TargetKey ?? "",
            r.Description ?? "",
            r.Risk ?? "",
            r.CommandText ?? "",
            r.StateBeforeJson ?? "",
            r.ExpectedAfterJson ?? "",
            r.StateAfterJson ?? "",
            r.Outcome ?? "",
            r.QuarantineId ?? "",
            r.UtcMeta ?? "");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyChecksum(JournalRecord r)
    {
        if (r == null || string.IsNullOrWhiteSpace(r.Checksum)) return false;
        string expected = ComputeChecksum(r);
        return string.Equals(expected, r.Checksum, StringComparison.OrdinalIgnoreCase);
    }

    public JournalRecord WriteIntent(
        long sessionEpoch,
        long turnId,
        string actionId,
        string toolName,
        ReversibleKind reversible,
        string targetKey,
        string description,
        string risk,
        string commandText,
        string stateBeforeJson,
        string expectedAfterJson,
        string quarantineId = "")
    {
        lock (_lock)
        {
            var rec = CreateSignedRecord(
                sessionEpoch,
                turnId,
                actionId,
                phase: "intent",
                toolName,
                reversible,
                targetKey,
                description,
                risk,
                commandText,
                stateBeforeJson,
                expectedAfterJson,
                stateAfterJson: "",
                outcome: "",
                quarantineId);

            AppendDurable(rec);
            _records.Add(rec);
            return rec;
        }
    }

    public JournalRecord WriteResult(
        long sessionEpoch,
        long turnId,
        string actionId,
        string toolName,
        ReversibleKind reversible,
        string targetKey,
        string description,
        string risk,
        string stateAfterJson,
        string outcome,
        string quarantineId = "")
    {
        lock (_lock)
        {
            var intent = FindIntentLocked(actionId);
            var rec = CreateSignedRecord(
                sessionEpoch,
                turnId,
                actionId,
                phase: "result",
                toolName,
                reversible,
                targetKey,
                description,
                risk,
                commandText: intent?.CommandText ?? "",
                stateBeforeJson: intent?.StateBeforeJson ?? "",
                expectedAfterJson: intent?.ExpectedAfterJson ?? "",
                stateAfterJson,
                outcome: NormalizeOutcome(outcome),
                quarantineId: string.IsNullOrEmpty(quarantineId) ? intent?.QuarantineId ?? "" : quarantineId);

            AppendDurable(rec);
            _records.Add(rec);
            return rec;
        }
    }

    public JournalRecord WriteRevert(
        long sessionEpoch,
        long turnId,
        string actionId,
        string toolName,
        ReversibleKind reversible,
        string targetKey,
        string stateAfterJson,
        string outcome)
    {
        lock (_lock)
        {
            var intent = FindIntentLocked(actionId);
            var rec = CreateSignedRecord(
                sessionEpoch,
                turnId,
                actionId,
                phase: "revert",
                toolName,
                reversible,
                targetKey,
                description: intent?.Description ?? "",
                risk: intent?.Risk ?? "",
                commandText: intent?.CommandText ?? "",
                stateBeforeJson: intent?.StateBeforeJson ?? "",
                expectedAfterJson: intent?.ExpectedAfterJson ?? "",
                stateAfterJson,
                outcome: NormalizeOutcome(outcome),
                quarantineId: intent?.QuarantineId ?? "");

            AppendDurable(rec);
            _records.Add(rec);
            return rec;
        }
    }

    public List<JournalRecord> LoadAndRecover(Func<JournalRecord, ReconcileOutcome> probeRealState)
    {
        var reconciled = new List<JournalRecord>();
        lock (_lock)
        {
            _records.Clear();
            _lockedTargets.Clear();
            CorruptedLinesSkipped = 0;
            _nextSeq = 1;

            if (!File.Exists(_filePath)) return reconciled;

            foreach (var rawLine in File.ReadLines(_filePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                JournalRecord? parsed = null;
                try
                {
                    parsed = JsonSerializer.Deserialize<JournalRecord>(rawLine);
                }
                catch
                {
                    parsed = null;
                }

                if (parsed == null || !VerifyChecksum(parsed))
                {
                    CorruptedLinesSkipped++;
                    continue;
                }

                _records.Add(parsed);
                if (parsed.Seq >= _nextSeq) _nextSeq = parsed.Seq + 1;
            }

            var resolvedActionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var latestStateByAction = new Dictionary<string, JournalRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var rec in _records)
            {
                if (string.Equals(rec.Phase, "result", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(rec.Phase, "reconcile", StringComparison.OrdinalIgnoreCase))
                {
                    resolvedActionIds.Add(rec.ActionId);
                    latestStateByAction[rec.ActionId] = rec;
                }
                else if (string.Equals(rec.Phase, "revert", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(rec.Outcome, "reverted", StringComparison.OrdinalIgnoreCase))
                {
                    latestStateByAction[rec.ActionId] = rec;
                }
            }

            // Reconstroi bloqueios de alvos com ultimo desfecho nao confirmado.
            foreach (var rec in latestStateByAction.Values)
            {
                if (string.Equals(rec.Outcome, "unconfirmed", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(rec.TargetKey))
                {
                    _lockedTargets.Add(rec.TargetKey.Trim());
                }
            }

            var orphanIntents = _records
                .Where(r => string.Equals(r.Phase, "intent", StringComparison.OrdinalIgnoreCase) &&
                            !resolvedActionIds.Contains(r.ActionId))
                .ToList();

            foreach (var intent in orphanIntents)
            {
                ReconcileOutcome probeOutcome;
                try
                {
                    probeOutcome = probeRealState(intent);
                }
                catch (Exception ex)
                {
                    Paths.Log($"journal reconcile probe failed ({intent.ActionId}): {ex.Message}");
                    probeOutcome = ReconcileOutcome.Unconfirmed;
                }

                string outcomeText = probeOutcome switch
                {
                    ReconcileOutcome.Applied => "applied",
                    ReconcileOutcome.NotApplied => "not_applied",
                    _ => "unconfirmed"
                };

                string stateAfter = probeOutcome == ReconcileOutcome.Applied
                    ? intent.ExpectedAfterJson
                    : "";

                var rec = CreateSignedRecord(
                    intent.SessionEpoch,
                    intent.TurnId,
                    intent.ActionId,
                    phase: "reconcile",
                    intent.ToolName,
                    intent.ReversibleKind,
                    intent.TargetKey,
                    intent.Description,
                    intent.Risk,
                    intent.CommandText,
                    intent.StateBeforeJson,
                    intent.ExpectedAfterJson,
                    stateAfterJson: stateAfter,
                    outcome: outcomeText,
                    quarantineId: intent.QuarantineId);

                if (!Paths.IsReadOnly)
                {
                    try
                    {
                        AppendDurable(rec);
                    }
                    catch (Exception ex)
                    {
                        Paths.Log($"journal reconcile write failed ({intent.ActionId}): {ex.Message}");
                    }
                }

                _records.Add(rec);
                if (probeOutcome == ReconcileOutcome.Unconfirmed && !string.IsNullOrWhiteSpace(intent.TargetKey))
                    _lockedTargets.Add(intent.TargetKey.Trim());
                reconciled.Add(rec);
            }
        }
        return reconciled;
    }

    public List<JournalRecord> GetAppliedReversibleActions()
    {
        lock (_lock)
        {
            return GetActiveAppliedInternal(onlyReversible: true);
        }
    }

    public List<JournalRecord> GetActiveAppliedActions()
    {
        lock (_lock)
        {
            return GetActiveAppliedInternal(onlyReversible: false);
        }
    }

    public string BuildFactualSummaryForAi()
    {
        var active = GetActiveAppliedActions();
        if (active.Count == 0)
            return "Alterações aplicadas no PC: nenhuma.";

        const int maxItems = 8;
        var parts = active
            .Take(maxItems)
            .Select(a =>
            {
                string label = !string.IsNullOrWhiteSpace(a.Description)
                    ? a.Description.Trim()
                    : $"{a.ToolName} ({a.TargetKey})";
                return label.Replace('\n', ' ').Replace('\r', ' ');
            })
            .ToList();

        string suffix = active.Count > maxItems ? $" (+{active.Count - maxItems} outras)" : "";
        return $"Alterações aplicadas no PC ({active.Count}): {string.Join("; ", parts)}{suffix}.";
    }

    private List<JournalRecord> GetActiveAppliedInternal(bool onlyReversible)
    {
        var intents = new Dictionary<string, JournalRecord>(StringComparer.OrdinalIgnoreCase);
        var applied = new Dictionary<string, JournalRecord>(StringComparer.OrdinalIgnoreCase);
        var reverted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in _records)
        {
            if (string.Equals(rec.Phase, "intent", StringComparison.OrdinalIgnoreCase))
            {
                intents[rec.ActionId] = rec;
            }
            else if (string.Equals(rec.Phase, "result", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(rec.Phase, "reconcile", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(rec.Outcome, "applied", StringComparison.OrdinalIgnoreCase))
                    applied[rec.ActionId] = rec;
                else
                    applied.Remove(rec.ActionId);
            }
            else if (string.Equals(rec.Phase, "revert", StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(rec.Outcome, "reverted", StringComparison.OrdinalIgnoreCase))
            {
                reverted.Add(rec.ActionId);
            }
        }

        var result = new List<JournalRecord>();
        foreach (var (actionId, rec) in applied)
        {
            if (reverted.Contains(actionId)) continue;
            var merged = MergeWithIntent(rec, intents.TryGetValue(actionId, out var intent) ? intent : null);
            if (onlyReversible && merged.ReversibleKind == ReversibleKind.None) continue;
            result.Add(merged);
        }

        result.Sort((a, b) => b.Seq.CompareTo(a.Seq));
        return result;
    }

    private static JournalRecord MergeWithIntent(JournalRecord rec, JournalRecord? intent)
    {
        if (intent == null) return rec;
        return rec with
        {
            Description = string.IsNullOrEmpty(rec.Description) ? intent.Description : rec.Description,
            Risk = string.IsNullOrEmpty(rec.Risk) ? intent.Risk : rec.Risk,
            CommandText = string.IsNullOrEmpty(rec.CommandText) ? intent.CommandText : rec.CommandText,
            StateBeforeJson = string.IsNullOrEmpty(rec.StateBeforeJson) ? intent.StateBeforeJson : rec.StateBeforeJson,
            ExpectedAfterJson = string.IsNullOrEmpty(rec.ExpectedAfterJson) ? intent.ExpectedAfterJson : rec.ExpectedAfterJson,
            QuarantineId = string.IsNullOrEmpty(rec.QuarantineId) ? intent.QuarantineId : rec.QuarantineId
        };
    }

    private JournalRecord? FindIntentLocked(string actionId)
    {
        for (int i = _records.Count - 1; i >= 0; i--)
        {
            var r = _records[i];
            if (string.Equals(r.Phase, "intent", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
            {
                return r;
            }
        }
        return null;
    }

    private JournalRecord CreateSignedRecord(
        long sessionEpoch,
        long turnId,
        string actionId,
        string phase,
        string toolName,
        ReversibleKind reversible,
        string targetKey,
        string description,
        string risk,
        string commandText,
        string stateBeforeJson,
        string expectedAfterJson,
        string stateAfterJson,
        string outcome,
        string quarantineId)
    {
        long seq = _nextSeq++;
        var unsignedRec = new JournalRecord(
            Seq: seq,
            SessionEpoch: sessionEpoch,
            TurnId: turnId,
            ActionId: actionId ?? "",
            Phase: phase,
            MachineId: _machineId ?? "",
            ToolName: toolName ?? "",
            ReversibleKind: reversible,
            TargetKey: targetKey ?? "",
            Description: description ?? "",
            Risk: risk ?? "",
            CommandText: commandText ?? "",
            StateBeforeJson: stateBeforeJson ?? "",
            ExpectedAfterJson: expectedAfterJson ?? "",
            StateAfterJson: stateAfterJson ?? "",
            Outcome: outcome ?? "",
            QuarantineId: quarantineId ?? "",
            UtcMeta: DateTime.UtcNow.ToString("O"),
            Checksum: "");
        return unsignedRec with { Checksum = ComputeChecksum(unsignedRec) };
    }

    private void AppendDurable(JournalRecord rec)
    {
        if (Paths.IsReadOnly)
            throw new InvalidOperationException("Diário não gravável - alteração bloqueada.");

        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            string line = JsonSerializer.Serialize(rec) + "\n";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            using var fs = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Diário não gravável - alteração bloqueada.", ex);
        }
    }

    private static string NormalizeOutcome(string outcome)
    {
        return (outcome ?? "").Trim().ToLowerInvariant();
    }
}
