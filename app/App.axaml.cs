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
        var cfg = Paths.LoadConfig();
        RequestedThemeVariant = string.Equals(cfg.Theme, "light", StringComparison.OrdinalIgnoreCase)
            ? Avalonia.Styling.ThemeVariant.Light
            : Avalonia.Styling.ThemeVariant.Dark;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) =>
            {
                TempCleanup.CleanLocalTmp();
                Paths.ReleaseInstanceLock();
            };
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
            if (!Paths.IsReadOnly)
                await Task.Run(Paths.EnsureBase);

            splash.Step("Identificando este computador…", null);
            AppSession.Machine = await Task.Run(Machine.Identify);

            splash.Step("Carregando o histórico deste PC…", null);
            AppSession.Store = await Task.Run(() => PcStore.Open(AppSession.Machine));

            await Task.Run(() =>
            {
                var journal = new ActionJournal(AppSession.Machine.MachineId);
                var adapter = new WindowsSystemStateAdapter();
                journal.LoadAndRecover(rec => ProbeOrphanRecord(rec, adapter));
                AppSession.Journal = journal;

                var convs = new ConversationStore();
                convs.LoadOrMigrate(AppSession.Machine.MachineId, AppSession.Store.ReadChat());
                AppSession.Conversations = convs;
            });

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

    private static ReconcileOutcome ProbeOrphanRecord(JournalRecord rec, WindowsSystemStateAdapter adapter)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rec.StateBeforeJson) || string.IsNullOrWhiteSpace(rec.ExpectedAfterJson))
                return ReconcileOutcome.Unconfirmed;

            switch (rec.ReversibleKind)
            {
                case ReversibleKind.Service:
                    {
                        var before = System.Text.Json.JsonSerializer.Deserialize<ServiceState>(rec.StateBeforeJson);
                        var after = System.Text.Json.JsonSerializer.Deserialize<ServiceState>(rec.ExpectedAfterJson);
                        if (before == null || after == null) return ReconcileOutcome.Unconfirmed;
                        var cur = adapter.ReadService(after.Name);
                        if (cur == null) return ReconcileOutcome.Unconfirmed;
                        if (cur == after) return ReconcileOutcome.Applied;
                        if (cur == before) return ReconcileOutcome.NotApplied;
                        return ReconcileOutcome.Unconfirmed;
                    }
                case ReversibleKind.StartupItem:
                    {
                        var before = System.Text.Json.JsonSerializer.Deserialize<StartupState>(rec.StateBeforeJson);
                        var after = System.Text.Json.JsonSerializer.Deserialize<StartupState>(rec.ExpectedAfterJson);
                        if (before == null || after == null) return ReconcileOutcome.Unconfirmed;
                        var cur = adapter.ReadStartup(after.Scope, after.Name);
                        if (cur == null) return ReconcileOutcome.Unconfirmed;
                        if (cur == after) return ReconcileOutcome.Applied;
                        if (cur == before) return ReconcileOutcome.NotApplied;
                        return ReconcileOutcome.Unconfirmed;
                    }
                case ReversibleKind.RegistryKey:
                    {
                        var before = System.Text.Json.JsonSerializer.Deserialize<RegistryState>(rec.StateBeforeJson);
                        var after = System.Text.Json.JsonSerializer.Deserialize<RegistryState>(rec.ExpectedAfterJson);
                        if (before == null || after == null) return ReconcileOutcome.Unconfirmed;
                        var cur = adapter.ReadRegistry(after.Hive, after.SubKey, after.ValueName);
                        if (cur == null) return ReconcileOutcome.Unconfirmed;
                        if (cur == after) return ReconcileOutcome.Applied;
                        if (cur == before) return ReconcileOutcome.NotApplied;
                        return ReconcileOutcome.Unconfirmed;
                    }
                case ReversibleKind.QuarantineFile:
                    {
                        var before = System.Text.Json.JsonSerializer.Deserialize<QuarantineState>(rec.StateBeforeJson);
                        var after = System.Text.Json.JsonSerializer.Deserialize<QuarantineState>(rec.ExpectedAfterJson);
                        if (before == null || after == null) return ReconcileOutcome.Unconfirmed;
                        var cur = adapter.ReadQuarantine(after.QuarantineId, after.OriginalPath);
                        if (cur == null) return ReconcileOutcome.Unconfirmed;
                        if (cur == after) return ReconcileOutcome.Applied;
                        if (cur == before) return ReconcileOutcome.NotApplied;
                        return ReconcileOutcome.Unconfirmed;
                    }
                default:
                    return ReconcileOutcome.Unconfirmed;
            }
        }
        catch
        {
            return ReconcileOutcome.Unconfirmed;
        }
    }
}
