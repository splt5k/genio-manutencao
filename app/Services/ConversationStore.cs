using System.Text;
using System.Text.Json;

namespace Genio.Services;

public sealed record AttachmentRef(string Path, string Name, bool IsImage);

public sealed record BranchTurn(
    string Id,
    string Role,
    string Text,
    DateTime Ts,
    List<AttachmentRef>? Attachments = null,
    string? ToolSummary = null,
    string? SentPayload = null,
    string? StopStatus = null,
    bool IsLocalAnswer = false);

public sealed record ConversationBranch(
    string Id,
    string Label,
    DateTime CreatedUtc,
    bool IsArchived,
    List<BranchTurn> Turns);

public sealed record CachedReading(
    string MachineId,
    string ToolName,
    string ArgsHash,
    string Category,
    string Content,
    long MonotonicTickMs,
    long TtlMs);

/// <summary>
/// Arvore de ramos de conversa persistida atomicamente por maquina, com migracao de chat.jsonl
/// legado e cache de leituras compartilhado entre ramos do mesmo MachineId (relogio monotonico).
/// </summary>
public sealed class ConversationStore
{
    private sealed class BranchesDocument
    {
        public string MachineId { get; set; } = "";
        public string ActiveBranchId { get; set; } = "";
        public string? LastRewindBackupBranchId { get; set; }
        public List<ConversationBranch> Branches { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly Dictionary<string, CachedReading> _readingCache = new(StringComparer.OrdinalIgnoreCase);

    private string _machineId = "";
    private string _activeBranchId = "";
    private string? _lastRewindBackupBranchId;
    private List<ConversationBranch> _branches = new();

    public ConversationBranch ActiveBranch
    {
        get
        {
            lock (_lock)
            {
                EnsureActiveBranchLocked();
                return _branches.First(b => b.Id == _activeBranchId);
            }
        }
    }

    public IReadOnlyList<ConversationBranch> ArchivedBranches
    {
        get
        {
            lock (_lock)
            {
                return _branches
                    .Where(b => b.IsArchived && b.Id != _activeBranchId)
                    .OrderByDescending(b => b.CreatedUtc)
                    .ToList();
            }
        }
    }

    public string? LastRewindBackupBranchId
    {
        get { lock (_lock) return _lastRewindBackupBranchId; }
    }

    public void LoadOrMigrate(string machineId, IEnumerable<ChatEntry>? legacyChat = null)
    {
        lock (_lock)
        {
            _machineId = machineId ?? "";
            _branches = new List<ConversationBranch>();
            _activeBranchId = "";
            _lastRewindBackupBranchId = null;

            if (!string.IsNullOrWhiteSpace(_machineId))
            {
                string file = Paths.BranchesFile(_machineId);
                byte[]? rawBytes = Paths.ReadWithBackupFallback(file);
                if (rawBytes != null && rawBytes.Length > 0)
                {
                    try
                    {
                        string raw = Encoding.UTF8.GetString(rawBytes);
                        var doc = JsonSerializer.Deserialize<BranchesDocument>(raw);
                        if (doc != null && doc.Branches != null && doc.Branches.Count > 0)
                        {
                            _branches = doc.Branches;
                            _activeBranchId = doc.ActiveBranchId;
                            _lastRewindBackupBranchId = doc.LastRewindBackupBranchId;
                            EnsureActiveBranchLocked();
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Paths.Log($"branches load failed ({_machineId}): {ex.Message}");
                    }
                }
            }

            var initialTurns = new List<BranchTurn>();
            if (legacyChat != null)
            {
                foreach (var entry in legacyChat)
                {
                    initialTurns.Add(new BranchTurn(
                        Id: NewId(),
                        Role: entry.Role ?? "assistant",
                        Text: entry.Text ?? "",
                        Ts: entry.Ts));
                }
            }

            var mainBranch = new ConversationBranch(
                Id: NewId(),
                Label: "Principal",
                CreatedUtc: DateTime.UtcNow,
                IsArchived: false,
                Turns: initialTurns);

            _branches.Add(mainBranch);
            _activeBranchId = mainBranch.Id;
            SaveLocked();
        }
    }

    public void Save()
    {
        lock (_lock) SaveLocked();
    }

    public void AddTurn(BranchTurn turn)
    {
        lock (_lock)
        {
            EnsureActiveBranchLocked();
            var active = _branches.First(b => b.Id == _activeBranchId);
            active.Turns.Add(turn);
            SaveLocked();
        }
    }

    /// <summary>
    /// Caminho rapido: remove o ultimo turno de usuario quando ainda nao houve resposta/acao,
    /// sem criar ramo arquivado.
    /// </summary>
    public bool RemoveEmptyCancelledTurn()
    {
        lock (_lock)
        {
            EnsureActiveBranchLocked();
            var active = _branches.First(b => b.Id == _activeBranchId);
            if (active.Turns.Count == 0) return false;
            var last = active.Turns[^1];
            if (!string.Equals(last.Role, "user", StringComparison.OrdinalIgnoreCase)) return false;
            active.Turns.RemoveAt(active.Turns.Count - 1);
            SaveLocked();
            return true;
        }
    }

    public (string text, List<AttachmentRef> attachments) EditUserTurn(int turnIndex)
    {
        lock (_lock)
        {
            EnsureActiveBranchLocked();
            int idx = _branches.FindIndex(b => b.Id == _activeBranchId);
            var oldActive = _branches[idx];
            if (turnIndex < 0 || turnIndex >= oldActive.Turns.Count)
                throw new ArgumentOutOfRangeException(nameof(turnIndex));

            var target = oldActive.Turns[turnIndex];
            if (!string.Equals(target.Role, "user", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Somente turnos do usuario podem ser editados.");

            _branches[idx] = oldActive with { IsArchived = true, Label = "Versão anterior" };
            _lastRewindBackupBranchId = oldActive.Id;

            var prefix = oldActive.Turns.Take(turnIndex).ToList();
            var nextBranch = new ConversationBranch(
                Id: NewId(),
                Label: "Principal",
                CreatedUtc: DateTime.UtcNow,
                IsArchived: false,
                Turns: prefix);

            _branches.Add(nextBranch);
            _activeBranchId = nextBranch.Id;
            SaveLocked();

            var atts = target.Attachments != null ? target.Attachments.ToList() : new List<AttachmentRef>();
            return (target.Text, atts);
        }
    }

    public bool RewindToTurn(int turnIndex)
    {
        lock (_lock)
        {
            EnsureActiveBranchLocked();
            int idx = _branches.FindIndex(b => b.Id == _activeBranchId);
            var oldActive = _branches[idx];
            if (turnIndex < 0 || turnIndex >= oldActive.Turns.Count) return false;

            _branches[idx] = oldActive with { IsArchived = true, Label = "Versão anterior" };
            _lastRewindBackupBranchId = oldActive.Id;

            var prefix = oldActive.Turns.Take(turnIndex + 1).ToList();
            var nextBranch = new ConversationBranch(
                Id: NewId(),
                Label: "Principal",
                CreatedUtc: DateTime.UtcNow,
                IsArchived: false,
                Turns: prefix);

            _branches.Add(nextBranch);
            _activeBranchId = nextBranch.Id;
            SaveLocked();
            return true;
        }
    }

    public bool RestoreRewind()
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(_lastRewindBackupBranchId)) return false;
            int backupIdx = _branches.FindIndex(b => b.Id == _lastRewindBackupBranchId);
            if (backupIdx < 0) return false;

            int activeIdx = _branches.FindIndex(b => b.Id == _activeBranchId);
            if (activeIdx >= 0)
            {
                var current = _branches[activeIdx];
                _branches[activeIdx] = current with { IsArchived = true, Label = "Versão anterior" };
            }

            var backup = _branches[backupIdx];
            _branches[backupIdx] = backup with { IsArchived = false, Label = "Restaurar conversa" };
            _activeBranchId = backup.Id;
            _lastRewindBackupBranchId = null;
            SaveLocked();
            return true;
        }
    }

    public void ClearForNewEngagement()
    {
        lock (_lock)
        {
            EnsureActiveBranchLocked();
            int activeIdx = _branches.FindIndex(b => b.Id == _activeBranchId);
            if (activeIdx >= 0 && _branches[activeIdx].Turns.Count > 0)
            {
                _branches[activeIdx] = _branches[activeIdx] with { IsArchived = true, Label = "Versão anterior" };
            }

            var fresh = new ConversationBranch(
                Id: NewId(),
                Label: "Principal",
                CreatedUtc: DateTime.UtcNow,
                IsArchived: false,
                Turns: new List<BranchTurn>());
            _branches.Add(fresh);
            _activeBranchId = fresh.Id;
            _lastRewindBackupBranchId = null;
            SaveLocked();
        }
    }

    public void CacheReading(string machineId, string toolName, string argsHash, string category, string content, long ttlMs)
    {
        if (string.IsNullOrWhiteSpace(machineId) || string.IsNullOrWhiteSpace(toolName) || ttlMs <= 0)
            return;

        lock (_lock)
        {
            string key = CacheKey(machineId, toolName, argsHash);
            _readingCache[key] = new CachedReading(
                MachineId: machineId,
                ToolName: toolName,
                ArgsHash: argsHash ?? "",
                Category: category ?? "",
                Content: content ?? "",
                MonotonicTickMs: Environment.TickCount64,
                TtlMs: ttlMs);
        }
    }

    public CachedReading? TryGetValidReading(string machineId, string toolName, string argsHash)
    {
        if (string.IsNullOrWhiteSpace(machineId) || string.IsNullOrWhiteSpace(toolName))
            return null;

        lock (_lock)
        {
            string key = CacheKey(machineId, toolName, argsHash);
            if (!_readingCache.TryGetValue(key, out var entry)) return null;
            if (!string.Equals(entry.MachineId, machineId, StringComparison.OrdinalIgnoreCase)) return null;

            long elapsed = Environment.TickCount64 - entry.MonotonicTickMs;
            if (elapsed < 0 || elapsed > entry.TtlMs)
            {
                _readingCache.Remove(key);
                return null;
            }
            return entry;
        }
    }

    public void InvalidateCategories(IEnumerable<string> categories)
    {
        if (categories == null) return;
        var set = new HashSet<string>(
            categories.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (set.Count == 0) return;

        lock (_lock)
        {
            if (set.Contains("all"))
            {
                _readingCache.Clear();
                return;
            }

            var keysToRemove = _readingCache
                .Where(kv => set.Contains(kv.Value.Category))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in keysToRemove)
                _readingCache.Remove(k);
        }
    }

    private void EnsureActiveBranchLocked()
    {
        if (_branches.Any(b => b.Id == _activeBranchId)) return;
        if (_branches.Count > 0)
        {
            _activeBranchId = _branches[^1].Id;
            return;
        }
        var branch = new ConversationBranch(NewId(), "Principal", DateTime.UtcNow, false, new List<BranchTurn>());
        _branches.Add(branch);
        _activeBranchId = branch.Id;
    }

    private void SaveLocked()
    {
        if (Paths.IsReadOnly || string.IsNullOrWhiteSpace(_machineId)) return;
        try
        {
            var doc = new BranchesDocument
            {
                MachineId = _machineId,
                ActiveBranchId = _activeBranchId,
                LastRewindBackupBranchId = _lastRewindBackupBranchId,
                Branches = _branches
            };
            string json = JsonSerializer.Serialize(doc, JsonOpts);
            Paths.AtomicWriteText(Paths.BranchesFile(_machineId), json);
        }
        catch (Exception ex)
        {
            Paths.Log($"branches save failed ({_machineId}): {ex.Message}");
        }
    }

    private static string CacheKey(string machineId, string toolName, string? argsHash) =>
        $"{machineId.Trim()}|{toolName.Trim()}|{(argsHash ?? "").Trim()}";

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];
}
