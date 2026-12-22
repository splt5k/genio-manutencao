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
        if (args.Length >= 2 && args[0] == "--ctxdump")   // só dev: grava o contexto enviado ao gerente (com subagentes ligados) para testar o prompt de verdade
        {
            var m = new Services.MachineInfo { Hostname = "PC-TESTE", MachineId = "PC_TESTE", Os = "Windows 11 Pro", Cpu = "CPU teste", RamGb = "16 GB", Board = "placa teste" };
            File.WriteAllText(args[1], Ui.Prompts.Context(m, Services.EngineMode.Rapido, null, true), new System.Text.UTF8Encoding(false)); return;
        }
#endif
        if (args.Length >= 2 && args[0] == "--voicetest") { Environment.ExitCode = Services.VoiceCheck.Run(args[1]); return; }
        if (args.Contains("--mcp")) { Environment.ExitCode = Services.McpServer.Run(); return; }
        Services.Paths.InitializePortableEnvironment(acquireMutex: true);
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
        finally
        {
            Services.TempCleanup.CleanLocalTmp();
            Services.Paths.ReleaseInstanceLock();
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
