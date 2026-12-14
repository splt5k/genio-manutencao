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
}

public sealed record TimelineEntry(DateTime Ts, string Kind, string Text);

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
        lock (_lock)
        {
            string tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(State, Pretty));
            File.Move(tmp, StateFile, overwrite: true);
        }
    }

    public void Log(string kind, string text)
    {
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

    public void EndEngagement()
    {
        State.EngagementOpen = false;
        State.ConversationId = null;
        Save();
        Log("fim", "Atendimento encerrado pelo técnico.");
    }

    public static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
