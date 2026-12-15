using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Genio.Services;

/// <summary>Placas de vídeo reais do PC (ignora adaptadores virtuais), com memória de vídeo quando o Windows informa.</summary>
public static class Gpu
{
    private static readonly Regex Virtual = new("virtual|remote|mirror|parsec|indirect|citrix|vnc|teamviewer|splashtop|spacedesk|duet", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<string> List()
    {
        var res = new List<string>();
        try
        {
            var mem = VramByName();
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name FROM Win32_VideoController");
            foreach (ManagementBaseObject o in s.Get())
            {
                string n = o["Name"]?.ToString()?.Trim() ?? "";
                if (n.Length == 0 || Virtual.IsMatch(n) || res.Any(x => x.StartsWith(n, StringComparison.OrdinalIgnoreCase))) continue;
                res.Add(mem.TryGetValue(n, out var gb) && gb >= 1 ? $"{n} · {Fmt.Gb(gb)}" : n);
            }
        }
        catch (Exception ex) { Paths.Log("gpu: " + ex.Message); }
        return res;
    }

    /// <summary>Win32_VideoController.AdapterRAM trava em 4 GB; a memória real está no registro da classe de vídeo.</summary>
    private static Dictionary<string, double> VramByName()
    {
        var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return d;
            foreach (var name in cls.GetSubKeyNames())
            {
                using var k = cls.OpenSubKey(name);
                string? desc = k?.GetValue("DriverDesc")?.ToString();
                if (desc == null) continue;
                object? v = k!.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                double bytes = v switch { long l => l, int i => (uint)i, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0), byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0), _ => 0 };
                if (bytes > 0) d[desc] = bytes / 1073741824.0;
            }
        }
        catch { }
        return d;
    }
}
