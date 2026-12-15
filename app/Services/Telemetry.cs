using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Genio.Services;

public sealed record DiskVm(string Name, string Label, double TotalGb, double FreeGb)
{
    public double UsedPct => TotalGb <= 0 ? 0 : (TotalGb - FreeGb) / TotalGb * 100;
}

public sealed record ProcVm(string Name, double CpuPct, double MemMb);

public enum Sev { Info, Warn, Bad }

/// <summary>Kind identifica o assunto do alerta para a tela de detalhes: "errors", "services", "disk" ou vazio.</summary>
public sealed record Alert(Sev Severity, string Title, string Detail, string Kind = "");

/// <summary>Erros do Event Log agrupados por origem + id.</summary>
public sealed record ErrorGroup(string Provider, int Id, int Count, DateTime Last, string Message);

/// <summary>Disco físico: modelo, tipo (SSD/HD), saúde e tamanho.</summary>
public sealed record PhysDisk(string Name, string Media, string Health, int HealthCode, double SizeGb);

public sealed class Snapshot
{
    public List<TempReading> Temps = new();
    public bool SensorsOpened, CpuTempUnavailable, BoardTempUnavailable;
    public double Cpu;
    public double MemPct;
    public double MemUsedGb, MemTotalGb;
    public double NetDownKBs, NetUpKBs;
    public TimeSpan Uptime;
    public List<DiskVm> Disks = new();
    public List<ProcVm> Procs = new();
}

public sealed class HealthReport
{
    public List<Alert> Alerts = new();
    public List<string> RecentErrors = new();
    public int ErrorCount24h;
    public string DiskHealth = "";
    public List<ErrorGroup> ErrorGroups = new();
    public List<string> FailedServices = new();
    public List<PhysDisk> PhysDisks = new();
    public double? TempC;
    public bool PendingReboot;
    public DateTime At = DateTime.Now;
}

/// <summary>Coleta métricas em tempo real (leve) e uma varredura de saúde mais lenta.</summary>
public sealed class Telemetry : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private readonly CancellationTokenSource _cts = new();
    private long _pIdle, _pKernel, _pUser;
    private long _pRx, _pTx; private long _pNetTick;
    private readonly Dictionary<int, (TimeSpan cpu, long tick)> _procPrev = new();
    private List<DiskVm> _disks = new();
    private List<ProcVm> _procs = new();
    private long _lastDisks, _lastProcs;

    public event Action<Snapshot>? Sampled;
    public event Action<HealthReport>? HealthUpdated;

    // sensores de temperatura: lidos por uma única thread (o leitor não é thread-safe) e publicados por referência
    private volatile List<TempReading> _temps = new();
    private volatile bool _sensorsOpened, _cpuUnavailable, _boardUnavailable;

    public void Start()
    {
        _ = Task.Run(() => FastLoop(_cts.Token));
        _ = Task.Run(() => SlowLoop(_cts.Token));
        RestartSensors();
    }

    private CancellationTokenSource? _sensCts;
    /// <summary>(Re)abre o leitor de sensores; usado depois de instalar o driver PawnIO.</summary>
    public void RestartSensors()
    {
        try { _sensCts?.Cancel(); } catch { }
        _sensCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var t = _sensCts.Token; _sensorsOpened = false; _cpuUnavailable = false; _boardUnavailable = false;
        _ = Task.Run(() => SensorLoop(t));
    }

    public void Dispose() => _cts.Cancel();

    private async Task SensorLoop(CancellationToken ct)
    {
        using var sensors = new Sensors();
        try
        {
            if (!sensors.Open()) return;
            _sensorsOpened = true;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            do
            {
                try
                {
                    _temps = sensors.Read();
                    _cpuUnavailable = sensors.CpuUnavailable; _boardUnavailable = sensors.BoardUnavailable;
                }
                catch (Exception ex) { Paths.Log("sensores: " + ex.Message); }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Paths.Log("sensores: " + ex.Message); }
    }

    // ---------------- rápido (1 s) ----------------
    private async Task FastLoop(CancellationToken ct)
    {
        GetSystemTimes(out _pIdle, out _pKernel, out _pUser);
        (_pRx, _pTx) = NetTotals(); _pNetTick = Environment.TickCount64;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { Sampled?.Invoke(Sample()); } catch (Exception ex) { Paths.Log("telemetria: " + ex.Message); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private Snapshot Sample()
    {
        var s = new Snapshot();

        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long dIdle = idle - _pIdle, dKernel = kernel - _pKernel, dUser = user - _pUser;
            long total = dKernel + dUser; // kernel já inclui idle
            s.Cpu = total <= 0 ? 0 : Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
            _pIdle = idle; _pKernel = kernel; _pUser = user;
        }

        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms))
        {
            s.MemTotalGb = ms.ullTotalPhys / 1073741824.0;
            s.MemUsedGb = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            s.MemPct = ms.dwMemoryLoad;
        }

        var (rx, tx) = NetTotals();
        long now = Environment.TickCount64;
        double dt = Math.Max(0.2, (now - _pNetTick) / 1000.0);
        s.NetDownKBs = Math.Max(0, (rx - _pRx) / 1024.0 / dt);
        s.NetUpKBs = Math.Max(0, (tx - _pTx) / 1024.0 / dt);
        _pRx = rx; _pTx = tx; _pNetTick = now;

        s.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);

        if (now - _lastDisks > 5000) { _lastDisks = now; _disks = ReadDisks(); }
        s.Disks = _disks;
        if (now - _lastProcs > 3000) { _lastProcs = now; _procs = ReadProcs(now); }
        s.Procs = _procs;
        s.Temps = _temps; s.SensorsOpened = _sensorsOpened;
        s.CpuTempUnavailable = _cpuUnavailable; s.BoardTempUnavailable = _boardUnavailable;
        return s;
    }

    private static (long rx, long tx) NetTotals()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback
                    || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                var st = n.GetIPStatistics();
                rx += st.BytesReceived; tx += st.BytesSent;
            }
        }
        catch { }
        return (rx, tx);
    }

    private static List<DiskVm> ReadDisks()
    {
        var list = new List<DiskVm>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DiskVm(d.Name.TrimEnd('\\'), d.VolumeLabel,
                    d.TotalSize / 1073741824.0, d.AvailableFreeSpace / 1073741824.0));
            }
            catch { }
        }
        return list;
    }

    private List<ProcVm> ReadProcs(long nowTick)
    {
        var res = new List<ProcVm>();
        var seen = new HashSet<int>();
        int cores = Environment.ProcessorCount;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == 0) continue;
                TimeSpan cpu = p.TotalProcessorTime;
                double pct = 0;
                if (_procPrev.TryGetValue(p.Id, out var prev))
                {
                    double dWall = (nowTick - prev.tick) / 1000.0;
                    if (dWall > 0) pct = Math.Clamp((cpu - prev.cpu).TotalSeconds / dWall / cores * 100, 0, 100);
                }
                _procPrev[p.Id] = (cpu, nowTick);
                seen.Add(p.Id);
                res.Add(new ProcVm(p.ProcessName, pct, p.WorkingSet64 / 1048576.0));
            }
            catch { }
            finally { p.Dispose(); }
        }
        foreach (var k in _procPrev.Keys.Where(k => !seen.Contains(k)).ToList()) _procPrev.Remove(k);
        // agrega por nome (chrome com 20 processos vira uma linha)
        return res.GroupBy(r => r.Name)
            .Select(g => new ProcVm(g.Key, g.Sum(x => x.CpuPct), g.Sum(x => x.MemMb)))
            .OrderByDescending(x => x.CpuPct * 4 + x.MemMb / 200.0)
            .Take(6).ToList();
    }

    // ---------------- lento (45 s) ----------------
    private async Task SlowLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { HealthUpdated?.Invoke(Scan()); } catch (Exception ex) { Paths.Log("saúde: " + ex.Message); }
                await Task.Delay(TimeSpan.FromSeconds(45), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static string FirstLine(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = string.Join(" ", s.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return s.Length > 220 ? s[..220] + "…" : s;
    }

    public static HealthReport Scan()
    {
        var r = new HealthReport();

        // Erros/críticos do System nas últimas 24 h
        try
        {
            var q = new EventLogQuery("System", PathType.LogName,
                "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]")
            { ReverseDirection = true };
            using var rd = new EventLogReader(q);
            var groups = new Dictionary<(string, int), (int count, DateTime last, string msg)>();
            for (EventRecord? ev = rd.ReadEvent(); ev != null; ev = rd.ReadEvent())
            {
                r.ErrorCount24h++;
                string prov = ev.ProviderName ?? "?"; int id = ev.Id;
                if (r.RecentErrors.Count < 5)
                    r.RecentErrors.Add($"{ev.TimeCreated:HH:mm} · {prov} ({id})");
                var key = (prov, id);
                if (groups.TryGetValue(key, out var g)) groups[key] = (g.count + 1, g.last, g.msg);
                else
                {
                    // a leitura vem do mais novo para o mais antigo: a 1ª ocorrência é a última do grupo
                    string msg = "";
                    if (groups.Count < 40)
                    {
                        try { msg = FirstLine(ev.FormatDescription()); } catch { }
                    }
                    groups[key] = (1, ev.TimeCreated ?? DateTime.Now, msg);
                }
                ev.Dispose();
                if (r.ErrorCount24h >= 500) break;
            }
            r.ErrorGroups = groups.Select(kv => new ErrorGroup(kv.Key.Item1, kv.Key.Item2, kv.Value.count, kv.Value.last, kv.Value.msg))
                .OrderByDescending(x => x.Count).ThenByDescending(x => x.Last).Take(15).ToList();
        }
        catch { }
        if (r.ErrorCount24h >= 50) r.Alerts.Add(new(Sev.Bad, "Muitos erros no sistema", $"{r.ErrorCount24h} erros/críticos nas últimas 24 h.", "errors"));
        else if (r.ErrorCount24h >= 10) r.Alerts.Add(new(Sev.Warn, "Erros no Event Log", $"{r.ErrorCount24h} erros nas últimas 24 h.", "errors"));

        // Saúde física dos discos
        try
        {
            using var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT FriendlyName, HealthStatus, MediaType, Size FROM MSFT_PhysicalDisk");
            var parts = new List<string>();
            foreach (ManagementBaseObject d in s.Get())
            {
                int h = Convert.ToInt32(d["HealthStatus"] ?? 5);
                string hs = h switch { 0 => "Saudável", 1 => "Aviso", 2 => "Não saudável", _ => "Desconhecido" };
                string fn = (d["FriendlyName"]?.ToString() ?? "?").Trim();
                int mt = Convert.ToInt32(d["MediaType"] ?? 0);
                string media = mt switch { 3 => "HD", 4 => "SSD", 5 => "SCM", _ => "Disco" };
                double sz = 0; try { sz = Convert.ToDouble(d["Size"] ?? 0) / 1073741824.0; } catch { }
                r.PhysDisks.Add(new PhysDisk(fn, media, hs, h, sz));
                parts.Add($"{fn}: {hs}");
                if (h == 1) r.Alerts.Add(new(Sev.Warn, "Disco com aviso de saúde", fn, "disk"));
                if (h == 2) r.Alerts.Add(new(Sev.Bad, "Disco NÃO saudável", fn, "disk"));
            }
            r.DiskHealth = string.Join(" · ", parts);
        }
        catch { }

        // Serviços automáticos parados (ignora os "atrasados"/de gatilho que normalmente param sozinhos)
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT DisplayName, DelayedAutoStart FROM Win32_Service WHERE StartMode='Auto' AND State='Stopped' AND ExitCode<>0");
            var names = new List<string>();
            foreach (ManagementBaseObject o in s.Get()) names.Add(o["DisplayName"]?.ToString() ?? "?");
            r.FailedServices = names;
            if (names.Count > 0)
                r.Alerts.Add(new(names.Count >= 4 ? Sev.Warn : Sev.Info, $"{names.Count} serviço(s) automático(s) com falha",
                    string.Join(", ", names.Take(4)) + (names.Count > 4 ? "…" : ""), "services"));
        }
        catch { }

        // Reinicialização pendente
        try
        {
            r.PendingReboot =
                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") != null
                || Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") != null;
            if (r.PendingReboot) r.Alerts.Add(new(Sev.Warn, "Reinicialização pendente", "O Windows aguarda reiniciar para concluir atualizações/instalações."));
        }
        catch { }

        // Temperatura (quando a BIOS expõe)
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementBaseObject o in s.Get())
            {
                double c = Convert.ToDouble(o["CurrentTemperature"]) / 10.0 - 273.15;
                if (c is > 28 and < 125) { r.TempC = Math.Max(r.TempC ?? 0, c); }
            }
            if (r.TempC is > 85) r.Alerts.Add(new(Sev.Bad, "Temperatura alta", $"{r.TempC:0} °C"));
        }
        catch { }

        // Uptime longo e pouco espaço no disco do sistema
        double days = TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays;
        if (days > 30) r.Alerts.Add(new(Sev.Info, "PC ligado há muito tempo", $"{days:0} dias sem reiniciar."));
        foreach (var d in ReadDisks())
        {
            double freePct = d.TotalGb <= 0 ? 100 : d.FreeGb / d.TotalGb * 100;
            if (freePct < 8) r.Alerts.Add(new(Sev.Bad, $"Disco {d.Name} quase cheio", $"{d.FreeGb:0.#} GB livres ({freePct:0}%)."));
            else if (freePct < 15) r.Alerts.Add(new(Sev.Warn, $"Pouco espaço em {d.Name}", $"{d.FreeGb:0.#} GB livres ({freePct:0}%)."));
        }

        r.At = DateTime.Now;
        return r;
    }
}
