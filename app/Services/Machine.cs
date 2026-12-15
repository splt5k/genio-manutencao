using System.Management;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Genio.Services;

public sealed class MachineInfo
{
    public string MachineId { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Os { get; set; } = "";
    public string Cpu { get; set; } = "";
    public string RamGb { get; set; } = "";
    public string Board { get; set; } = "";
    public List<string> Gpus { get; set; } = new();
    public string CpuLine { get; set; } = "";
    public string RamLine { get; set; } = "";
    public string BoardLine { get; set; } = "";
    public DateTime BootTime { get; set; }
    public bool IsAdmin { get; set; }
}

public static class Machine
{
    public static MachineInfo Identify()
    {
        var m = new MachineInfo
        {
            Hostname = Environment.MachineName,
            BootTime = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64),
            IsAdmin = new System.Security.Principal.WindowsPrincipal(
                System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)
        };

        string uuid = Wmi("SELECT UUID FROM Win32_ComputerSystemProduct", "UUID");
        bool generic = string.IsNullOrWhiteSpace(uuid) || uuid.Length < 10
            || uuid.StartsWith("00000000") || uuid.StartsWith("FFFFFFFF", StringComparison.OrdinalIgnoreCase);
        if (generic)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                uuid = key?.GetValue("MachineGuid")?.ToString() ?? Environment.MachineName;
            }
            catch { uuid = Environment.MachineName; }
        }
#if DEBUG
        if (Environment.GetEnvironmentVariable("GENIO_FAKE_UUID") is { Length: > 0 } fake) uuid = fake;   // só testes: simula outro PC
#endif
        m.Uuid = uuid;
        m.MachineId = "PC_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uuid)))[..8];

        string caption = Wmi("SELECT Caption FROM Win32_OperatingSystem", "Caption");
        string build = Wmi("SELECT BuildNumber FROM Win32_OperatingSystem", "BuildNumber");
        m.Os = string.IsNullOrEmpty(caption) ? Environment.OSVersion.ToString()
            : caption.Replace("Microsoft ", "") + (build != "" ? $" (build {build})" : "");
        m.Cpu = Wmi("SELECT Name FROM Win32_Processor", "Name");
        if (string.IsNullOrEmpty(m.Cpu)) m.Cpu = "CPU desconhecida";
        if (ulong.TryParse(Wmi("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem", "TotalPhysicalMemory"), out var mem))
            m.RamGb = $"{mem / 1024.0 / 1024 / 1024:0.#} GB";
        string man = Wmi("SELECT Manufacturer FROM Win32_BaseBoard", "Manufacturer");
        string prod = Wmi("SELECT Product FROM Win32_BaseBoard", "Product");
        m.Board = $"{man} {prod}".Trim();
        m.Gpus = Gpu.List();
        m.CpuLine = HwSummary.Cpu(m.Cpu); m.RamLine = HwSummary.Ram(); m.BoardLine = HwSummary.Board(man, prod);
        return m;
    }

    public static string Wmi(string query, string prop, string scope = @"root\cimv2")
    {
        try
        {
            using var s = new ManagementObjectSearcher(scope, query);
            foreach (ManagementBaseObject o in s.Get())
                return o[prop]?.ToString()?.Trim() ?? "";
        }
        catch { }
        return "";
    }
}
