using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Genio.Services;
using Genio.Ui;

namespace Genio;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => TempCleanup.ScheduleAfterExit();
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            _ = BootAsync(desktop, splash);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task BootAsync(IClassicDesktopStyleApplicationLifetime desktop, SplashWindow splash)
    {
        var started = Environment.TickCount64;
        try
        {
            splash.Step("Preparando as pastas do Gênio…", null);
            await Task.Run(Paths.EnsureBase);

            splash.Step("Identificando este computador…", null);
            AppSession.Machine = await Task.Run(Machine.Identify);

            splash.Step("Carregando o histórico deste PC…", null);
            AppSession.Store = await Task.Run(() => PcStore.Open(AppSession.Machine));

            var progress = new Progress<(string text, double? pct)>(p => splash.Step(p.text, p.pct));
            splash.Step("Verificando o motor de IA…", null);
            AppSession.MotorPath = await MotorService.EnsureAsync(progress);

            splash.Step("Abrindo o painel…", null);
            long left = 1000 - (Environment.TickCount64 - started);
            if (left > 0) await Task.Delay((int)left); // evita "piscar" quando tudo já está pronto

            var main = new MainWindow();
            desktop.MainWindow = main;
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            main.Show();
            splash.Close();
        }
        catch (Exception ex)
        {
            Paths.Log("Falha no boot: " + ex);
            splash.Fail("Não foi possível iniciar: " + ex.Message);
        }
    }
}
