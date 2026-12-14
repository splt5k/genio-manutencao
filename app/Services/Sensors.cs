using LibreHardwareMonitor.Hardware;

namespace Genio.Services;

/// <summary>Uma leitura de temperatura. Group: "CPU", "GPU", "Placa-mãe" ou "Disco".</summary>
public sealed record TempReading(string Group, string Name, double Value);

/// <summary>
/// Lê temperaturas com o LibreHardwareMonitorLib. GPU e discos funcionam sem driver. CPU e placa-mãe (VRM, Super I/O)
/// só funcionam se o driver de sensores PawnIO estiver instalado; sem ele a leitura volta vazia (nunca 0).
/// Usar sempre da mesma thread (o Computer não é thread-safe).
/// </summary>
public sealed class Sensors : IDisposable
{
    private Computer? _pc;

    public bool Opened { get; private set; }
    /// <summary>Há processador, mas nenhuma temperatura válida veio dele (driver de sensores ausente).</summary>
    public bool CpuUnavailable { get; private set; }
    /// <summary>Há placa-mãe identificada, mas sem sensores legíveis.</summary>
    public bool BoardUnavailable { get; private set; }

    public bool Open()
    {
        try
        {
            _pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
            _pc.Open();
            Opened = true;
        }
        catch (Exception ex) { Paths.Log("sensores: " + ex.Message); Opened = false; }
        return Opened;
    }

    public List<TempReading> Read()
    {
        var res = new List<TempReading>();
        if (_pc == null || !Opened) return res;
        bool hasCpu = false, cpuOk = false, hasBoard = false, boardOk = false;
        foreach (var hw in _pc.Hardware)
        {
            try
            {
                Collect(hw, res);
                if (hw.HardwareType == HardwareType.Cpu) { hasCpu = true; cpuOk = res.Any(r => r.Group == "CPU"); }
                if (hw.HardwareType == HardwareType.Motherboard) { hasBoard = true; boardOk = res.Any(r => r.Group == "Placa-mãe"); }
            }
            catch (Exception ex) { Paths.Log("sensor " + hw.Name + ": " + ex.Message); }
        }
        CpuUnavailable = hasCpu && !cpuOk;
        BoardUnavailable = hasBoard && !boardOk;
        return res;
    }

    private static bool Valid(float? v) => v is > 1 and < 130 && !float.IsNaN(v.Value);

    private static void Collect(IHardware hw, List<TempReading> res)
    {
        hw.Update();
        var temps = hw.Sensors.Where(s => s.SensorType == SensorType.Temperature && Valid(s.Value)).ToList();
        switch (hw.HardwareType)
        {
            case HardwareType.Cpu:
            {
                var best = temps.Where(s => !IsThreshold(s.Name)).OrderByDescending(s => s.Value).FirstOrDefault();
                if (best != null) res.Add(new TempReading("CPU", hw.Name, best.Value!.Value));
                break;
            }
            case HardwareType.GpuNvidia: case HardwareType.GpuAmd: case HardwareType.GpuIntel:
            {
                var core = temps.FirstOrDefault(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)) ?? temps.FirstOrDefault();
                if (core != null) res.Add(new TempReading("GPU", hw.Name, core.Value!.Value));
                var hot = temps.FirstOrDefault(s => s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase));
                if (hot != null) res.Add(new TempReading("GPU", "Hot spot", hot.Value!.Value));
                break;
            }
            case HardwareType.Storage:
            {
                var t = temps.FirstOrDefault(s => s.Name.Contains("Composite", StringComparison.OrdinalIgnoreCase))
                        ?? temps.FirstOrDefault(s => !IsThreshold(s.Name));
                if (t != null) res.Add(new TempReading("Disco", hw.Name.Trim(), t.Value!.Value));
                break;
            }
            default:   // placa-mãe e Super I/O (VRM, chipset, sistema)
                foreach (var s in temps.Where(s => !IsThreshold(s.Name) && s.Value!.Value >= 10))   // <10 °C num chip de placa = sensor sem leitura real
                {
                    string n = s.Name.StartsWith("Temperature #") ? "Sensor da placa " + s.Name["Temperature ".Length..] : s.Name;
                    res.Add(new TempReading("Placa-mãe", n, s.Value!.Value));
                }
                break;
        }
        foreach (var sub in hw.SubHardware) Collect(sub, res);
    }

    private static bool IsThreshold(string n) =>
        n.Contains("Warning", StringComparison.OrdinalIgnoreCase) || n.Contains("Critical", StringComparison.OrdinalIgnoreCase)
        || n.Contains("Limit", StringComparison.OrdinalIgnoreCase);

    public void Dispose() { try { _pc?.Close(); } catch { } _pc = null; Opened = false; }
}
