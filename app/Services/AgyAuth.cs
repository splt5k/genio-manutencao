using System.Diagnostics;

namespace Genio.Services;

/// <summary>
/// Login do motor, perguntado ao próprio agy ("login --status", sem abrir navegador). Vale para qualquer versão dele
/// e para qualquer nome que ele use no Credential Manager. Sem login, nada é disparado em segundo plano: cada
/// processo do agy sem sessão pede autenticação (e abre o navegador) de novo.
/// </summary>
public static class AgyAuth
{
    public static volatile bool Needed;

    public static bool IsPrompt(string line) => line.Contains("Authentication required", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// O agy 1.6+ só lê a credencial "-unified" se houver um marcador vazio na pasta de dados dele. Numa pasta nova (PC novo)
    /// ele não existe e o motor pede login mesmo com a sessão no Windows. Prepara a pasta e copia marcadores que este PC já tenha.
    /// </summary>
    public static void PrepareHome(string home, string? realProfile = null)
    {
        try
        {
            string dir = Path.Combine(home, ".gemini");
            var names = new List<string>();
            if (CredStore.Read(CredStore.Target + "-unified").exists) names.Add("antigravity-unified-session");
            string real = Path.Combine(realProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");
            if (Directory.Exists(real))
                names.AddRange(Directory.EnumerateFiles(real, "antigravity-*-session").Where(p => new FileInfo(p).Length == 0).Select(p => Path.GetFileName(p)));
            foreach (var n in names.Distinct())
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, n);
                if (!File.Exists(path)) File.Create(path).Dispose();
            }
        }
        catch (Exception ex) { Paths.Log("marcador de sessão: " + ex.Message); }
    }

    /// <returns>true = logado; false = o motor não tem sessão; null = não deu para saber (não bloqueia).</returns>
    public static async Task<bool?> SignedInAsync(string agyPath, string machineId)
    {
        try
        {
            Paths.EnsurePc(machineId);
            var psi = new ProcessStartInfo(agyPath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Paths.Workspace(machineId),
            };
            psi.ArgumentList.Add("login"); psi.ArgumentList.Add("--status");
            string home = Paths.AgyHome(machineId);
            PrepareHome(home);
            psi.Environment["USERPROFILE"] = home; psi.Environment["HOME"] = home;
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(20_000);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            if (p.ExitCode == 0) { Needed = false; return true; }
            string text = await outTask + await errTask;
            if (!text.Contains("not signed in", StringComparison.OrdinalIgnoreCase)) return null;
            Needed = true;
            return false;
        }
        catch (Exception ex) { Paths.Log("login status: " + ex.Message); return null; }
    }
}
