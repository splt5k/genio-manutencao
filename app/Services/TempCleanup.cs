using System.Diagnostics;

namespace Genio.Services;

/// <summary>
/// O .NET single-file extrai bibliotecas nativas (~16 MB) em %TEMP%\.net\. Ao sair, agenda a remoção
/// dessa pasta (o próprio processo ainda a usa, por isso a limpeza roda depois, destacada).
/// </summary>
public static class TempCleanup
{
    public static void ScheduleAfterExit()
    {
        try
        {
            string tempNet = Path.Combine(Path.GetTempPath(), ".net");
            string? dir = null;
            foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            {
                string? d = Path.GetDirectoryName(m.FileName);
                if (d != null && d.StartsWith(tempNet, StringComparison.OrdinalIgnoreCase)
                    && m.FileName.Contains("GenioManutencao", StringComparison.OrdinalIgnoreCase))
                { dir = d; break; }
            }
            if (dir == null) return;
            // sobe até a pasta "<temp>\.net\GenioManutencao"
            string? app = dir;
            while (app != null && !string.Equals(Path.GetDirectoryName(app), tempNet, StringComparison.OrdinalIgnoreCase))
                app = Path.GetDirectoryName(app);
            if (app == null) return;

            var psi = new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & rd /s /q \"{app}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
            Process.Start(psi);
        }
        catch (Exception ex) { Paths.Log("limpeza temp: " + ex.Message); }
    }
}
