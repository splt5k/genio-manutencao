using System.Text.Json;

namespace Genio.Services;

public sealed class PcState
{
    public string MachineId { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Hostname { get; set; } = "";
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public int Runs { get; set; } = 1;
    public DateTime? LastBoot { get; set; }
    public bool EngagementOpen { get; set; }
    public string? ConversationId { get; set; }
    public string Mode { get; set; } = "rapido";
    /// <summary>Id do modelo escolhido no agy (vazio = padrão do agy).</summary>
    public string Model { get; set; } = "";
    /// <summary>Id do modelo dos subagentes de coleta (vazio = subagentes desligados).</summary>
    public string SubModel { get; set; } = "";
}

public sealed record TimelineEntry(DateTime Ts, string Kind, string Text);
public sealed record ChatEntry(DateTime Ts, string Role, string Text, bool Legacy = false);

public enum Arrival { NewPc, KnownPc, SameBootResume, RebootResume }

/// <summary>Histórico por PC, guardado em Dados\pcs\&lt;PC_id&gt; (nunca mistura máquinas).</summary>
public sealed class PcStore
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly string _dir;
    private readonly object _lock = new();

    public PcState State { get; private set; }
    public Arrival Arrival { get; private set; }
    public int PreviousEngagements { get; private set; }

    private PcStore(string dir, PcState state, Arrival arrival)
    {
        _dir = dir; State = state; Arrival = arrival;
    }

    private string StateFile => Path.Combine(_dir, "state.json");
    private string TimelineFile => Path.Combine(_dir, "timeline.jsonl");
    private string ChatFile => Path.Combine(_dir, "chat.jsonl");

    public static PcStore Open(MachineInfo m)
    {
        Paths.EnsurePc(m.MachineId);
        string dir = Paths.PcDir(m.MachineId);
        string stateFile = Path.Combine(dir, "state.json");
        PcState state;
        Arrival arrival;

        PcState? old = null;
        if (File.Exists(stateFile))
        {
            try { old = JsonSerializer.Deserialize<PcState>(File.ReadAllText(stateFile)); } catch { }
        }

        if (old == null)
        {
            state = new PcState { MachineId = m.MachineId, Uuid = m.Uuid, Hostname = m.Hostname, LastBoot = m.BootTime };
            arrival = Arrival.NewPc;
            if (!Paths.IsReadOnly)
                File.WriteAllText(Path.Combine(dir, "specs.json"), JsonSerializer.Serialize(m, Pretty));
        }
        else
        {
            state = old;
            state.Runs++;
            state.Hostname = m.Hostname;
            // Reboot real = o horário de boot mudou (tolerância de 2 min p/ arredondamento do TickCount).
            bool rebooted = state.LastBoot is null || Math.Abs((m.BootTime - state.LastBoot.Value).TotalMinutes) > 2;
            arrival = state.EngagementOpen
                ? (rebooted ? Arrival.RebootResume : Arrival.SameBootResume)
                : Arrival.KnownPc;
            state.LastBoot = m.BootTime;
        }
        state.LastSeen = DateTime.Now;

        var store = new PcStore(dir, state, arrival);
        store.PreviousEngagements = store.ReadTimeline().Count(e => e.Kind == "inicio");
        if (!state.EngagementOpen) state.EngagementOpen = true;
        store.Save();
        return store;
    }

    public void Save()
    {
        if (Paths.IsReadOnly) return;
        lock (_lock)
        {
            Paths.AtomicWriteText(StateFile, JsonSerializer.Serialize(State, Pretty));
        }
    }

    public void Log(string kind, string text)
    {
        if (Paths.IsReadOnly) return;
        lock (_lock)
        {
            try
            {
                string line = JsonSerializer.Serialize(new TimelineEntry(DateTime.Now, kind, text));
                File.AppendAllText(TimelineFile, line + Environment.NewLine);
            }
            catch { }
        }
    }

    public List<TimelineEntry> ReadTimeline()
    {
        var list = new List<TimelineEntry>();
        lock (_lock)
        {
            if (!File.Exists(TimelineFile)) return list;
            foreach (var line in File.ReadLines(TimelineFile))
            {
                try
                {
                    var e = JsonSerializer.Deserialize<TimelineEntry>(line);
                    if (e != null) list.Add(e);
                }
                catch { }
            }
        }
        return list;
    }

    /// <summary>Resumo curto do que aconteceu neste PC, para entrar no contexto da IA ao retomar.</summary>
    public string BuildResumeSummary(int max = 25)
    {
        var tl = ReadTimeline().Where(e => e.Kind is "usuario" or "acao" or "ia" or "reboot" or "nota").TakeLast(max);
        return string.Join("\n", tl.Select(e => $"- [{e.Ts:dd/MM HH:mm}] ({e.Kind}) {Trunc(e.Text, 220)}"));
    }

    /// <summary>Texto completo da conversa (a timeline guarda só trechos). Role: "user" ou "ia".</summary>
    public void AppendChat(string role, string text)
    {
        if (Paths.IsReadOnly) return;
        lock (_lock)
        {
            try { File.AppendAllText(ChatFile, JsonSerializer.Serialize(new ChatEntry(DateTime.Now, role, text)) + Environment.NewLine); }
            catch { }
        }
    }

    /// <summary>
    /// Conversas feitas por versões antigas só têm trechos na timeline (400/500 caracteres). Se ainda não existe chat.jsonl,
    /// recupera dali as mensagens do atendimento atual (desde o último "inicio") para o chat poder ser remontado.
    /// </summary>
    public int SeedChatFromTimeline()
    {
        if (Paths.IsReadOnly) return 0;
        lock (_lock) { if (File.Exists(ChatFile) && new FileInfo(ChatFile).Length > 0) return 0; }
        var tl = ReadTimeline();
        int start = tl.FindLastIndex(e => e.Kind == "inicio");
        var items = tl.Skip(start < 0 ? 0 : start).Where(e => e.Kind is "usuario" or "ia").ToList();
        lock (_lock)
        {
            try
            {
                var lines = items.Select(e => JsonSerializer.Serialize(new ChatEntry(e.Ts, e.Kind == "usuario" ? "user" : "ia", e.Text)));
                if (items.Count > 0) File.AppendAllLines(ChatFile, lines);
            }
            catch { }
        }
        return items.Count;
    }

    /// <summary>
    /// Respostas gravadas por versões antigas foram cortadas em 500 caracteres + "…". Fecha marcações abertas
    /// (código, negrito) e avisa que o texto foi cortado, em vez de mostrar markdown quebrado.
    /// </summary>
    public static string FixTruncated(string t)
    {
        if (t.Length < 495 || t.Length > 505 || !t.EndsWith('…')) return t;
        t = t[..^1].TrimEnd();
        int ticks = t.Count(c => c == '`');
        if (ticks % 2 == 1) t = t[..t.LastIndexOf('`')].TrimEnd();
        int bold = 0, i = -1;
        while ((i = t.IndexOf("**", i + 1, StringComparison.Ordinal)) >= 0) { bold++; i++; }
        if (bold % 2 == 1) t = t[..t.LastIndexOf("**", StringComparison.Ordinal)].TrimEnd();
        return t + "…\n\n*(resposta cortada: foi registrada por uma versão antiga)*";
    }

    // ---------- atendimentos (histórico por PC) ----------
    public sealed record Engagement(int Number, DateTime Start, DateTime End, bool Current, string Status);
    private sealed record Segment(int Num, DateTime Start, DateTime End, bool Ended);

    /// <summary>
    /// Trechos de atividade: cada "inicio" abre um atendimento novo e cada "reabrir" volta a um atendimento antigo.
    /// Um atendimento pode ter vários trechos (pausas e reaberturas).
    /// </summary>
    private List<Segment> ReadSegments()
    {
        var tl = ReadTimeline();
        var marks = new List<(int num, DateTime ts)>();
        int counter = 0;
        foreach (var e in tl)
        {
            if (e.Kind == "inicio") marks.Add((++counter, e.Ts));
            else if (e.Kind == "reabrir" && int.TryParse(e.Text.TrimStart('#'), out int n)) marks.Add((n, e.Ts));
        }
        var res = new List<Segment>();
        for (int i = 0; i < marks.Count; i++)
        {
            DateTime s = marks[i].ts, e = i + 1 < marks.Count ? marks[i + 1].ts : DateTime.Now;
            bool ended = tl.Any(x => x.Kind == "fim" && x.Ts >= s && x.Ts < e);
            res.Add(new Segment(marks[i].num, s, e, ended));
        }
        return res;
    }

    /// <summary>Atendimentos do PC, do mais antigo ao mais novo.</summary>
    public List<Engagement> ReadEngagements()
    {
        var segs = ReadSegments();
        var tl = ReadTimeline();
        int cur = segs.Count > 0 ? segs[^1].Num : 0;
        var res = new List<Engagement>();
        foreach (var gr in segs.GroupBy(s => s.Num).OrderBy(g => g.Key))
        {
            bool current = gr.Key == cur && State.EngagementOpen;
            bool ended = gr.Last().Ended;
            string status = current ? "em andamento" : ended ? "encerrado" : "pausado";
            DateTime last = tl.Where(x => gr.Any(s => x.Ts >= s.Start && x.Ts < s.End)).Select(x => x.Ts).DefaultIfEmpty(gr.First().Start).Max();
            res.Add(new Engagement(gr.Key, gr.First().Start, last, current, status));
        }
        return res;
    }

    public Engagement? CurrentEngagement() => ReadEngagements().LastOrDefault(e => e.Number == (ReadSegments().LastOrDefault()?.Num ?? -1));

    private List<ChatEntry> ReadChatFile(string file)
    {
        var list = new List<ChatEntry>();
        try
        {
            if (!File.Exists(file)) return list;
            foreach (var l in File.ReadAllLines(file))
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                try { var e = JsonSerializer.Deserialize<ChatEntry>(l); if (e != null) list.Add(e.Role == "ia" ? e with { Text = FixTruncated(e.Text) } : e); } catch { }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Conversa de um atendimento (todos os seus trechos). Une o texto completo (chat.jsonl e arquivados) com os
    /// trechos da timeline de versões antigas, sem duplicar mensagens que existem nos dois.
    /// </summary>
    public List<ChatEntry> ReadEngagementChat(Engagement g)
    {
        var segs = ReadSegments().Where(s => s.Num == g.Number).ToList();
        bool In(DateTime t) => segs.Any(s => t >= s.Start && t < s.End.AddSeconds(1));
        var all = new List<ChatEntry>();
        lock (_lock)
        {
            all.AddRange(ReadChatFile(ChatFile));
            foreach (var f in Directory.GetFiles(_dir, "chat_*.jsonl")) all.AddRange(ReadChatFile(f));
        }
        var full = all.Where(c => In(c.Ts)).DistinctBy(c => (c.Ts, c.Role, c.Text)).ToList();
        foreach (var x in ReadTimeline().Where(x => x.Kind is "usuario" or "ia" && In(x.Ts)))
        {
            string role = x.Kind == "usuario" ? "user" : "ia";
            if (full.Any(c => c.Role == role && Math.Abs((c.Ts - x.Ts).TotalSeconds) < 3)) continue;
            full.Add(new ChatEntry(x.Ts, role, role == "ia" ? FixTruncated(x.Text) : x.Text, true));
        }
        return full.OrderBy(c => c.Ts).ToList();
    }

    /// <summary>Guarda qual conversa do agy pertence ao atendimento atual (permite reabri-lo depois com todo o contexto).</summary>
    public void NoteConversation(string id)
    {
        int n = ReadSegments().LastOrDefault()?.Num ?? 0;
        if (n > 0 && SavedConversation(n) != id) Log("conversa", $"{n}|{id}");
    }

    public string? SavedConversation(int n)
    {
        var e = ReadTimeline().LastOrDefault(x => x.Kind == "conversa" && x.Text.StartsWith(n + "|"));
        return e == null ? null : e.Text[(n.ToString().Length + 1)..];
    }

    /// <summary>Conclui o atendimento atual (fica no histórico como encerrado) e abre um do zero.</summary>
    public int StartNewEngagement()
    {
        Log("fim", "Atendimento encerrado pelo técnico.");
        ArchiveChat();
        State.ConversationId = null;
        State.EngagementOpen = true;
        int n = ReadTimeline().Count(e => e.Kind == "inicio") + 1;
        Log("inicio", $"Novo atendimento (#{n}).");
        Save();
        return n;
    }

    /// <summary>Volta a um atendimento antigo: retoma a conversa do agy dele (se ainda existir) e continua dali.</summary>
    public string? ReopenEngagement(int n)
    {
        ArchiveChat();
        State.ConversationId = SavedConversation(n);
        State.EngagementOpen = true;
        Log("reabrir", $"#{n}");
        Save();
        return State.ConversationId;
    }

    /// <summary>Resumo para a IA quando a conversa do agy não pode ser retomada: o que se falou e o que foi alterado.</summary>
    public string BuildEngagementSummary(int n, int max = 14)
    {
        var g = ReadEngagements().FirstOrDefault(e => e.Number == n);
        if (g == null) return BuildResumeSummary();
        var chat = ReadEngagementChat(g);
        return string.Join("\n", chat.TakeLast(max).Select(c => $"- [{c.Ts:dd/MM HH:mm}] {(c.Role == "user" ? "técnico" : "você")}: {Trunc(c.Text.Replace("\n", " "), 320)}"));
    }

    public List<ChatEntry> ReadChat()
    {
        var list = new List<ChatEntry>();
        lock (_lock)
        {
            try
            {
                if (!File.Exists(ChatFile)) return list;
                foreach (var l in File.ReadAllLines(ChatFile))
                {
                    if (string.IsNullOrWhiteSpace(l)) continue;
                    try { var e = JsonSerializer.Deserialize<ChatEntry>(l); if (e != null) list.Add(e.Role == "ia" ? e with { Text = FixTruncated(e.Text) } : e); } catch { }
                }
            }
            catch { }
        }
        return list;
    }

    /// <summary>Ao encerrar o atendimento a conversa vai para um arquivo datado (não se perde, mas o próximo atendimento começa limpo).</summary>
    public void ArchiveChat()
    {
        if (Paths.IsReadOnly) return;
        lock (_lock)
        {
            try { if (File.Exists(ChatFile)) File.Move(ChatFile, Path.Combine(_dir, $"chat_{DateTime.Now:yyyyMMdd_HHmmss}.jsonl")); }
            catch { }
        }
    }

    public void EndEngagement()
    {
        ArchiveChat();
        State.EngagementOpen = false;
        State.ConversationId = null;
        Save();
        Log("fim", "Atendimento encerrado pelo técnico.");
    }

    public static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
