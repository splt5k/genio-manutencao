using Avalonia;

namespace Genio;

static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("GENIO_CRED_TARGET") is { Length: > 0 } ct) Services.CredStore.Target = ct;   // só testes
        if (args.Contains("--selftest")) { Environment.ExitCode = Services.SelfTest.Run(); return; }
#endif
        if (args.Length >= 2 && args[0] == "--voicetest") { Environment.ExitCode = Services.VoiceCheck.Run(args[1]); return; }
        if (args.Contains("--mcp")) { Environment.ExitCode = Services.McpServer.Run(); return; }
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Services.Paths.Log("FATAL: " + ex);
            try { if (Services.AppSession.Machine.MachineId != "") Services.SessionGuard.Release(Services.AppSession.Machine.MachineId, Services.AppSession.Password); } catch { }
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                // Software = o mais compatível em PCs de clientes (sem GPU/driver) e dispensa ANGLE.
                RenderingMode = new[] { Win32RenderingMode.Software }
            });
}
