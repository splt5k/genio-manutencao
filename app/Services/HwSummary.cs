using System.Management;
using System.Text.RegularExpressions;

namespace Genio.Services;

/// <summary>Linhas de resumo do hardware para o cartão do PC. Só mostra o que o Windows/SMBIOS informa de fato; o que não dá para saber fica de fora.</summary>
public static class HwSummary
{
    private static List<ManagementBaseObject> Query(string q)
    {
        var l = new List<ManagementBaseObject>();
        try { using var s = new ManagementObjectSearcher(@"root\cimv2", q); foreach (ManagementBaseObject o in s.Get()) l.Add(o); }
        catch (Exception ex) { Paths.Log("hw: " + ex.Message); }
        return l;
    }

    private static string Ghz(double mhz) => (mhz / 1000.0).ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Ex.: "AMD Ryzen 7 7800X3D (8/16) (4,2 GHz)". O clock é o base; o boost não existe no Windows.</summary>
    public static string Cpu(string rawName)
    {
        string n = Regex.Replace(rawName ?? "", @"\((R|TM|tm|r)\)|@\s*[\d.,]+\s*GHz|\b\d+-Core Processor\b|\bProcessor\b|\bCPU\b", " ", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+", " ").Trim();
        if (n.Length == 0) n = rawName ?? "CPU desconhecida";
        var p = Query("SELECT NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
        if (p.Count == 0) return n;
        int cores = 0, threads = 0; uint mhz = 0;
        foreach (var o in p)
        {
            cores += Convert.ToInt32(o["NumberOfCores"] ?? 0);
            threads += Convert.ToInt32(o["NumberOfLogicalProcessors"] ?? 0);
            mhz = Math.Max(mhz, Convert.ToUInt32(o["MaxClockSpeed"] ?? 0u));
        }
        string s = n;
        if (cores > 0 && threads > 0) s += $" ({cores}/{threads})";
        if (mhz > 0) s += $" ({Ghz(mhz)} GHz)";
        return s;
    }

    /// <summary>Ex.: "2x16 GB DDR5 (6000 MT/s) (Dual channel)". Vazio se o SMBIOS não informar os módulos.</summary>
    public static string Ram()
    {
        var m = Query("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, BankLabel, DeviceLocator FROM Win32_PhysicalMemory");
        if (m.Count == 0) return "";
        var sizes = m.Select(o => Convert.ToUInt64(o["Capacity"] ?? 0UL) / 1073741824.0).Where(g => g > 0).ToList();
        if (sizes.Count == 0) return "";
        string size = sizes.Distinct().Count() == 1 ? $"{sizes.Count}x{sizes[0]:0.#} GB" : string.Join(" + ", sizes.Select(g => $"{g:0.#}")) + " GB";
        size = size.Replace('.', ',');
        string type = Convert.ToInt32(m[0]["SMBIOSMemoryType"] ?? 0) switch
        {
            20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5", 30 => "LPDDR", 31 => "LPDDR2", 32 => "LPDDR3", 33 => "LPDDR4", 35 => "LPDDR5", _ => ""
        };
        var speeds = m.Select(o => Convert.ToUInt32(o["ConfiguredClockSpeed"] ?? 0u) is > 0 and var c ? c : Convert.ToUInt32(o["Speed"] ?? 0u)).Where(x => x > 0).ToList();
        string s = size + (type.Length > 0 ? " " + type : "");
        if (speeds.Count > 0) s += $" ({speeds.Min()} MT/s)";
        string ch = Channels(m);
        if (ch.Length > 0) s += $" ({ch})";
        return s;
    }

    private static string Channels(List<ManagementBaseObject> mods)
    {
        if (mods.Count == 1) return "Single channel";
        var set = new HashSet<string>();
        foreach (var o in mods)
        {
            string t = $"{o["BankLabel"]} {o["DeviceLocator"]}";
            var r = Regex.Match(t, @"CHANNEL[\s_-]*([A-H])|CH[\s_-]?([A-H])\b|DIMM[\s_-]?([A-H])\d", RegexOptions.IgnoreCase);
            if (!r.Success) return "";
            set.Add((r.Groups[1].Success ? r.Groups[1] : r.Groups[2].Success ? r.Groups[2] : r.Groups[3]).Value.ToUpperInvariant());
        }
        return set.Count switch { 1 => "Single channel", 2 => "Dual channel", 3 => "Triple channel", 4 => "Quad channel", _ => "" };
    }

    /// <summary>Ex.: "B650 AORUS ELITE AX (BIOS FC4e)".</summary>
    public static string Board(string manufacturer, string product)
    {
        string b = string.IsNullOrWhiteSpace(product) ? manufacturer : product;
        var bios = Query("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
        string v = bios.Count > 0 ? bios[0]["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? "" : "";
        return v.Length > 0 ? $"{b.Trim()} (BIOS {v})" : b.Trim();
    }
}
