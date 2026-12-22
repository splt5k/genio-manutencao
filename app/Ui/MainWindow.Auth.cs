using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

public sealed partial class MainWindow
{
    private bool _cleaned;
    private bool _closeConfirmed;

    // ================= overlay generico =================
    private void ShowOverlay(Control card)
    {
        _overlay.Children.Clear();
        _overlay.Children.Add(new Border
        {
            Width = 480,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Pal.B(Pal.Surface),
            BorderBrush = Pal.B(Pal.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(24),
            BoxShadow = BoxShadows.Parse(ThemeManager.IsLight ? "0 14 40 0 #330F172A" : "0 14 50 0 #AA000000"),
            Child = card
        });
        _overlay.IsVisible = true;
        _rootGrid.IsEnabled = false;
    }

    private void HideOverlay()
    {
        _confirmOpen = false;
        _procFreeze = false;
        _overlay.IsVisible = false;
        _overlay.Children.Clear();
        _rootGrid.IsEnabled = true;
    }

    private static StackPanel DialogHeader(string title, string subtitle)
    {
        var logoHost = new Grid { Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Left };
        logoHost.Children.Add(new Logo());
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                logoHost,
                new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = subtitle, Classes = { "muted" }, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }
            }
        };
    }

    private static TextBox PasswordBox(string watermark) => new() { PasswordChar = '●', Watermark = watermark, RevealPassword = false };

    // ================= autenticacao (sessao em memoria por padrao; cofre portatil Argon2id opcional) =================
    private async Task BeginAuthAsync()
    {
        try
        {
            SessionGuard.Release(AppSession.Machine.MachineId, null);

            if (Vault.Exists)
            {
                ShowUnlock();
            }
            else
            {
                ShowOnboarding();
            }
        }
        catch (Exception ex)
        {
            Paths.Log("Auth: " + ex);
            AddNotice("Erro ao abrir a sessão", ex.Message, true);
        }
        await Task.CompletedTask;
    }

    private void ShowUnlock(string? error = null)
    {
        SetStatus("Aguardando a senha mestra do cofre portátil.");
        var pwd = PasswordBox("Senha mestra (cofre Argon2id)");
        var err = new TextBlock { Text = error ?? "", Foreground = Pal.B(Pal.Bad), FontSize = 12, IsVisible = error != null, TextWrapping = TextWrapping.Wrap };
        var go = new Button { Content = "Desbloquear", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var busy = new Spinner { Width = 15, Height = 15, Thickness = 2, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center };
        var reset = new Button { Content = "Esqueci a senha / usar apenas nesta sessão", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, FontSize = 12 };

        async Task Submit()
        {
            string p = pwd.Text ?? "";
            if (p.Length == 0) return;
            go.IsEnabled = false;
            busy.IsVisible = true;
            err.IsVisible = false;
            go.Content = "Verificando…";

            var (json, key) = await Task.Run(() => Vault.TryOpenWithKey(p));
            if (json == null)
            {
                go.IsEnabled = true;
                busy.IsVisible = false;
                go.Content = "Desbloquear";
                err.Text = "Senha incorreta ou cofre inválido.";
                err.IsVisible = true;
                pwd.Text = "";
                pwd.Focus();
                return;
            }
            AppSession.RememberOnDrive = true;
            AppSession.VaultKey = key;
            AppSession.SessionJson = json;
            await ProceedWithSessionAsync(json, p);
        }

        go.Click += async (_, _) => await Submit();
        pwd.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Submit(); } };
        reset.Click += (_, _) => ShowConfirmReset();

        var card = DialogHeader("Desbloquear cofre portátil", "Digite a senha mestra para abrir a sessão criptografada (Argon2id + AES-256-GCM) neste pendrive.");
        card.Spacing = 12;
        card.Children.Add(pwd);
        card.Children.Add(err);
        card.Children.Add(busy);
        card.Children.Add(go);
        card.Children.Add(reset);
        ShowOverlay(card);
        Dispatcher.UIThread.Post(() => pwd.Focus(), DispatcherPriority.Background);
    }

    private void ShowConfirmReset()
    {
        var card = DialogHeader("Reconfigurar a sessão?", "Isso apaga o cofre atual (vault.enc) deste pendrive. Você poderá entrar novamente e escolher entre manter apenas na memória ou salvar no cofre.");
        card.Spacing = 12;
        var yes = new Button { Content = "Apagar cofre e reconfigurar", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Voltar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) =>
        {
            try { if (File.Exists(Paths.VaultFile)) File.Delete(Paths.VaultFile); } catch { }
            AppSession.ClearSecrets();
            AppSession.RememberOnDrive = false;
            AppSession.Store.Log("nota", "Cofre de sessão removido para reconfiguração.");
            ShowOnboarding();
        };
        no.Click += (_, _) => ShowUnlock();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private void ShowOnboarding(string? error = null)
    {
        SetStatus("Configurar sessão Google.");
        var (hasCred, existing) = CredStore.Read();
        string existingTarget = CredStore.Target;
        if (!hasCred && CredStore.FindSessions().FirstOrDefault() is { target: not null } alt)
        {
            hasCred = true;
            existing = alt.json;
            existingTarget = alt.target;
        }
#if DEBUG
        if (Environment.GetEnvironmentVariable("GENIO_FAKE_SESSION") == "1") existing = "{\"fake\":true}";
#endif
        bool hasLocal = existing != null;

        var card = DialogHeader("Conectar conta Google", "Por padrão, a sessão fica apenas na memória desta execução (nenhum arquivo gravado no pendrive). Você pode optar por salvá-la no cofre portátil com senha mestra.");
        card.Spacing = 12;
        if (error != null) card.Children.Add(new TextBlock { Text = error, Foreground = Pal.B(Pal.Bad), FontSize = 12, TextWrapping = TextWrapping.Wrap });

        var fromLocal = new Button
        {
            Content = "Usar a sessão deste computador",
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsEnabled = hasLocal,
            IsVisible = hasLocal
        };
        var fromFile = new Button
        {
            Content = "Importar de um arquivo (.json)…",
            Classes = { "ghost" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        var login = new Button
        {
            Content = hasLocal ? "Entrar com outra conta Google (navegador)" : "Entrar com Google (navegador + terminal)",
            Classes = { hasLocal ? "ghost" : "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };

        login.Click += async (_, _) =>
        {
            login.IsEnabled = false;
            fromFile.IsEnabled = false;
            login.Content = "Aguardando o login (navegador e terminal)…";
            SetStatus("Conclua o login no navegador.", true);
            string id = AppSession.Machine.MachineId;
            SessionGuard.Release(id, null);
            if (!SessionGuard.Stash()) { ShowOnboarding("Não consegui guardar a sessão deste PC; nada foi alterado."); return; }
            var preLogin = CredStore.ListTargets();
            SessionGuard.Adopt(id, null, preLogin);
            AgyAuth.Needed = true;
            var res = await Task.Run(BrowserLogin);
            AgyAuth.Needed = false;
            if (_cleaned) return;
            SetStatus("Pronto.");
            if (res == null)
            {
                SessionGuard.Release(id, null);
                ShowOnboarding("Não encontrei a sessão depois do login. Tente novamente.");
                return;
            }
            SessionGuard.Adopt(id, res.Value.target, preLogin, AgyInfo.Account(res.Value.json).email);
            try { File.WriteAllText(Paths.TargetFile, res.Value.target); } catch { }
            ShowSessionPersistenceStep(res.Value.json);
        };

        fromLocal.Click += (_, _) =>
        {
            try { File.WriteAllText(Paths.TargetFile, existingTarget); } catch { }
            ShowSessionPersistenceStep(existing!);
        };

        fromFile.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Escolha o arquivo da sessão",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Sessão (JSON)") { Patterns = new[] { "*.json" } } }
            });
            if (files.Count == 0) return;
            try
            {
                await using var s = await files[0].OpenReadAsync();
                using var r = new StreamReader(s);
                string json = await r.ReadToEndAsync();
                using var _ = JsonDocument.Parse(json);
                try { File.Delete(Paths.TargetFile); } catch { }
                ShowSessionPersistenceStep(json);
            }
            catch (Exception ex) { ShowOnboarding("Arquivo inválido: " + ex.Message); }
        };

        if (hasLocal) { card.Children.Add(fromLocal); card.Children.Add(login); }
        else { card.Children.Add(login); card.Children.Add(fromLocal); }
        card.Children.Add(fromFile);
        card.Children.Add(new TextBlock
        {
            Text = "A credencial do Gênio é removida automaticamente do PC do cliente ao encerrar.",
            Classes = { "muted" },
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        });
        ShowOverlay(card);
    }

    private void ShowSessionPersistenceStep(string sessionJson, string? error = null)
    {
        var card = DialogHeader("Como guardar esta sessão?", "Por segurança, o padrão é manter apenas nesta sessão (em memória). Marque abaixo somente se quiser levar a sessão no pendrive.");
        card.Spacing = 12;

        var rememberDrive = new CheckBox
        {
            Content = "Lembrar neste pendrive",
            IsChecked = false,
            FontSize = 13,
            FontWeight = FontWeight.Medium
        };
        var pwArea = new StackPanel { Spacing = 8, IsVisible = false };
        var p1 = PasswordBox($"Nova senha mestra (mín. {Vault.MinPasswordLength} caracteres)");
        var p2 = PasswordBox("Repita a senha mestra");
        var pwHint = new TextBlock
        {
            Text = $"Criptografia portátil Argon2id (32 MB, 3 iterações) + AES-256-GCM. Mínimo de {Vault.MinPasswordLength} caracteres.",
            Classes = { "muted" },
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        pwArea.Children.Add(p1);
        pwArea.Children.Add(p2);
        pwArea.Children.Add(pwHint);

        rememberDrive.IsCheckedChanged += (_, _) =>
        {
            pwArea.IsVisible = rememberDrive.IsChecked == true;
            if (pwArea.IsVisible) Dispatcher.UIThread.Post(() => p1.Focus(), DispatcherPriority.Background);
        };

        var err = new TextBlock { Text = error ?? "", Foreground = Pal.B(Pal.Bad), FontSize = 12, IsVisible = error != null, TextWrapping = TextWrapping.Wrap };
        var go = new Button { Content = "Continuar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };

        async Task Submit()
        {
            if (rememberDrive.IsChecked == true)
            {
                string a = p1.Text ?? "", b = p2.Text ?? "";
                if (a.Length < Vault.MinPasswordLength)
                {
                    err.Text = $"Use pelo menos {Vault.MinPasswordLength} caracteres na senha mestra.";
                    err.IsVisible = true;
                    return;
                }
                if (a != b)
                {
                    err.Text = "As senhas não conferem.";
                    err.IsVisible = true;
                    return;
                }
                go.IsEnabled = false;
                go.Content = "Criptografando cofre…";
                try
                {
                    await Task.Run(() => Vault.Save(sessionJson, a));
                    var (_, key) = await Task.Run(() => Vault.TryOpenWithKey(a));
                    AppSession.RememberOnDrive = true;
                    AppSession.VaultKey = key;
                    AppSession.SessionJson = sessionJson;
                    AppSession.Store.Log("nota", "Sessão Google salva no cofre portátil (Argon2id).");
                    await ProceedWithSessionAsync(sessionJson, a);
                }
                catch (Exception ex)
                {
                    go.IsEnabled = true;
                    go.Content = "Continuar";
                    err.Text = "Falha ao salvar cofre: " + ex.Message;
                    err.IsVisible = true;
                }
            }
            else
            {
                AppSession.RememberOnDrive = false;
                AppSession.SessionJson = sessionJson;
                AppSession.Password = null;
                AppSession.VaultKey = null;
                AppSession.Store.Log("nota", "Sessão Google mantida apenas em memória.");
                await ProceedWithSessionAsync(sessionJson, null);
            }
        }

        go.Click += async (_, _) => await Submit();
        p2.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Submit(); } };

        card.Children.Add(rememberDrive);
        card.Children.Add(pwArea);
        card.Children.Add(err);
        card.Children.Add(go);
        ShowOverlay(card);
    }

    private static (string json, string target)? BrowserLogin()
    {
        try
        {
            var before = CredStore.FindSessions().ToDictionary(t => t.target, t => t.json);
            var (had, jsonBefore) = CredStore.Read();
            var psi = new System.Diagnostics.ProcessStartInfo(AppSession.MotorPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Paths.Workspace(AppSession.Machine.MachineId),
            };
            psi.ArgumentList.Add("login");
            string home = Paths.AgyHome(AppSession.Machine.MachineId);
            psi.Environment["USERPROFILE"] = home;
            psi.Environment["HOME"] = home;
            using var p = System.Diagnostics.Process.Start(psi)!;
            _loginProc = p;
            if (!p.WaitForExit(300_000)) { try { p.Kill(true); } catch { } Paths.Log("login: tempo esgotado (5 min)"); return null; }
            Paths.Log($"login: agy saiu com código {p.ExitCode}");

            for (int i = 0; i < 10; i++)
            {
                var (exists, json) = CredStore.Read();
                if (exists && json != null && json.TrimStart().StartsWith('{') && (!had || json != jsonBefore)) return (json, CredStore.Target);
                var found = CredStore.FindSessions().Where(t => !before.TryGetValue(t.target, out var old) || old != t.json).ToList();
                if (found.Count > 0) return (found[0].json, found[0].target);
                Thread.Sleep(500);
            }
            return null;
        }
        catch (Exception ex) { Paths.Log("login: " + ex.Message); return null; }
        finally { _loginProc = null; }
    }

    private static volatile System.Diagnostics.Process? _loginProc;

    private static void KillLogin()
    {
        try { if (_loginProc is { } p) { p.Kill(true); p.WaitForExit(3000); } } catch { }
    }

    private async Task ProceedWithSessionAsync(string json, string? password)
    {
        AppSession.Password = password;
        AppSession.SessionJson = json;
        try
        {
            string id = AppSession.Machine.MachineId;
            if (SessionGuard.IsInjected(id)) SessionGuard.Release(id, password);
            string tgt = File.Exists(Paths.TargetFile) ? File.ReadAllText(Paths.TargetFile).Trim() : CredStore.Target;
            var local = CredStore.FindSessions();
            bool hasLocal = local.Count > 0 || CredStore.Read(tgt).exists;
            string? account = AgyInfo.Account(json).email;
            bool usePc = local.Count > 0 && local.All(s => s.json == json || (account != null && AgyInfo.Account(s.json).email == account));
            if (!usePc && hasLocal && !SessionGuard.Stash())
            {
                usePc = true;
                AddNotice("Usando a conta deste PC", "Não consegui guardar a sessão deste computador, então não troquei de conta.", true);
            }
            if (!usePc && !SessionGuard.Inject(id, json, tgt))
            {
                SessionGuard.Release(id, password);
                usePc = true;
                AddNotice("Não consegui injetar a sessão", "O Windows recusou gravar no Credential Manager.", true);
            }
            if (!usePc && AppSession.MotorPath != null && !AppSession.Demo)
            {
                SetStatus("Conferindo a sessão com o motor de IA…", true);
                await SessionGuard.ConfirmAsync(id, json, AppSession.MotorPath);
            }
        }
        catch (Exception ex) { Paths.Log("inject: " + ex); }
        HideOverlay();
        await StartEngineAsync();
    }

    private void ShowBusyCloseDialog()
    {
        var card = DialogHeader("A IA ainda está trabalhando", "Se sair agora, a resposta em andamento será interrompida. O atendimento fica pausado.");
        card.Spacing = 12;
        var go = new Button { Content = "Sair e pausar", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var stay = new Button { Content = "Continuar aguardando", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        go.Click += (_, _) => FinishAndClose(false);
        stay.Click += (_, _) => HideOverlay();
        card.Children.Add(go);
        card.Children.Add(stay);
        ShowOverlay(card);
    }

    private void FinishAndClose(bool endEngagement)
    {
        SetStatus("Limpando este PC e salvando…", true);
        Cleanup(endEngagement);
        _closeConfirmed = true;
        Close();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed) return;
        CancelVoiceImmediate();

        if (AppSession.SessionJson == null && AppSession.Password == null)
        {
            _cleaned = true;
            KillLogin();
            try { SessionGuard.Release(AppSession.Machine.MachineId, null); } catch { }
            try { if (AppSession.Store.Arrival is Arrival.NewPc or Arrival.KnownPc) { AppSession.Store.State.EngagementOpen = false; AppSession.Store.Save(); } } catch { }
            _closeConfirmed = true;
            return;
        }
        if (e.CloseReason == WindowCloseReason.OSShutdown || e.CloseReason == WindowCloseReason.ApplicationShutdown)
        {
            Cleanup(false);
            return;
        }
        e.Cancel = true;
        if (_engine?.Busy == true || _subs.Any(s => !s.Done)) { ShowBusyCloseDialog(); return; }
        FinishAndClose(false);
    }

    private void Cleanup(bool endEngagement)
    {
        if (_cleaned) return;
        _cleaned = true;
        CancelVoiceImmediate();
        try { _drainTimer?.Stop(); } catch { }
        try { _telemetry?.Dispose(); } catch { }
        try { CancelAllSubs(wait: true); } catch { }
        try { _engine?.DisposeAsync().AsTask().Wait(1500); } catch { }
        KillLogin();
        try { SessionGuard.Release(AppSession.Machine.MachineId, AppSession.Password); } catch (Exception ex) { Paths.Log("release: " + ex.Message); }
        try
        {
            AppSession.Store.Save();
            if (endEngagement) AppSession.Store.EndEngagement();
            else AppSession.Store.Log("nota", "Atendimento pausado.");
        }
        catch { }
        AppSession.ClearSecrets();
    }
}
