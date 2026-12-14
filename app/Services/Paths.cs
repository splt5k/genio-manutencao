namespace Genio.Services;

/// <summary>Todos os caminhos ficam ao lado do executável (100% portátil).</summary>
public static class Paths
{
    public static readonly string AppDir =
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    public static string Dados => Path.Combine(AppDir, "Dados");
    public static string Motor => Path.Combine(Dados, "motor");
    public static string Pcs => Path.Combine(Dados, "pcs");
    public static string Logs => Path.Combine(Dados, "logs");
    public static string VaultFile => Path.Combine(Dados, "sessao.enc");
    /// <summary>Nome do alvo do Credential Manager onde o agy deste motor lê a sessão (não é segredo). Ausente = alvo padrão.</summary>
    public static string TargetFile => Path.Combine(Dados, "sessao.target");
    public static string ConfigFile => Path.Combine(Dados, "config.json");

    public static string PcDir(string machineId) => Path.Combine(Pcs, machineId);
    public static string AgyHome(string machineId) => Path.Combine(PcDir(machineId), "agyhome");
    public static string Workspace(string machineId) => Path.Combine(PcDir(machineId), "workspace");

    public static void EnsureBase()
    {
        Directory.CreateDirectory(Dados);
        Directory.CreateDirectory(Motor);
        Directory.CreateDirectory(Pcs);
        Directory.CreateDirectory(Logs);
    }

    public static void EnsurePc(string machineId)
    {
        Directory.CreateDirectory(PcDir(machineId));
        Directory.CreateDirectory(AgyHome(machineId));
        Directory.CreateDirectory(Workspace(machineId));
    }

    public static void Log(string text)
    {
        try
        {
            Directory.CreateDirectory(Logs);
            File.AppendAllText(Path.Combine(Logs, $"genio-{DateTime.Now:yyyyMMdd}.log"),
                $"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch { /* log nunca derruba o app */ }
    }
}
