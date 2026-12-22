using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

    // ================= overlay genérico =================
    private void ShowOverlay(Control card)
    {
        _overlay.Children.Clear();
        _overlay.Children.Add(new Border
        {
            Width = 480, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = Pal.B("#131923"), BorderBrush = Pal.B("#2A3548"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(26),
            BoxShadow = BoxShadows.Parse("0 14 50 0 #AA000000"),
            Child = card
        });
        _overlay.IsVisible = true;
        _rootGrid.IsEnabled = false; // bloqueia o resto da tela (teclado e mouse) enquanto o diálogo está aberto
    }

    private void HideOverlay() { _confirmOpen = false; _procFreeze = false; _overlay.IsVisible = false; _overlay.Children.Clear(); _rootGrid.IsEnabled = true; }

    private static StackPanel DialogHeader(string title, string subtitle)
    {
        var logoHost = new Grid { Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Left };
        logoHost.Children.Add(new Logo());
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                logoHost,
                new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = subtitle, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap }
            }
        };
    }

    private static TextBox PasswordBox(string watermark) => new() { PasswordChar = '●', Watermark = watermark, RevealPassword = false };

    // ================= autenticação =================
    private async Task BeginAuthAsync()
    {
        try
        {
            // Sobra de uma execução anterior que caiu (ou reboot no meio): salva o token atual no cofre
            // (se a senha estiver em cache) e apaga a credencial deste PC antes de reinjetar.
            string? leftoverPw = UnlockCache.TryLoad(AppSession.Machine.MachineId, AppSession.Machine.Uuid);
            SessionGuard.Release(AppSession.Machine.MachineId, leftoverPw);

            if (Vault.Exists)
            {
                string? cached = UnlockCache.TryLoad(AppSession.Machine.MachineId, AppSession.Machine.Uuid);
                if (cached != null)
                {
                    SetStatus("Abrindo a sessão guardada neste PC…", true);
                    string? json = await Task.Run(() => Vault.TryOpen(cached));
                    if (json != null) { await ProceedWithSessionAsync(json, cached); return; }
                }
                ShowUnlock();
            }
            else ShowOnboarding();
        }
        catch (Exception ex)
        {
            Paths.Log("Auth: " + ex);
            AddNotice("Erro ao abrir a sessão", ex.Message, true);
        }
    }

    private void ShowUnlock(string? error = null)
    {
        SetStatus("Aguardando a senha mestra.");
        var pwd = PasswordBox("Senha mestra");
        var remember = new CheckBox { Content = "Lembrar neste PC até encerrar o atendimento", IsChecked = true, FontSize = 12 };
        var err = new TextBlock { Text = error ?? "", Foreground = Pal.B(Pal.Bad), FontSize = 12, IsVisible = error != null, TextWrapping = TextWrapping.Wrap };
        var go = new Button { Content = "Desbloquear", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var busy = new Spinner { Width = 16, Height = 16, Thickness = 2, IsVisible = false };
        var reset = new Button { Content = "Esqueci a senha / reconfigurar sessão", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, FontSize = 12 };

        async Task Submit()
        {
            string p = pwd.Text ?? "";
            if (p.Length == 0) return;
            go.IsEnabled = false; busy.IsVisible = true; err.IsVisible = false; go.Content = "Verificando…";
            string? json = await Task.Run(() => Vault.TryOpen(p));
            if (json == null)
            {
                go.IsEnabled = true; busy.IsVisible = false; go.Content = "Desbloquear";
                err.Text = "Senha incorreta. Tente novamente."; err.IsVisible = true; pwd.Text = ""; pwd.Focus();
                return;
            }
            if (remember.IsChecked == true)
                try { UnlockCache.Save(AppSession.Machine.MachineId, AppSession.Machine.Uuid, p); } catch (Exception ex) { Paths.Log("cache: " + ex.Message); }
            await ProceedWithSessionAsync(json, p);
        }
        go.Click += async (_, _) => await Submit();
        pwd.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Submit(); } };
        reset.Click += (_, _) => ShowConfirmReset();

        var card = DialogHeader("Desbloquear sessão", "A sessão Google do Gênio está criptografada neste pendrive. Digite a senha mestra para liberá-la neste PC.");
        card.Spacing = 12;
        card.Children.Add(pwd); card.Children.Add(remember); card.Children.Add(err);
        card.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new Border { Width = 0 }, busy } });
        card.Children.Add(go); card.Children.Add(reset);
        ShowOverlay(card);
        Dispatcher.UIThread.Post(() => pwd.Focus(), DispatcherPriority.Background);
    }

    private void ShowConfirmReset()
    {
        var card = DialogHeader("Reconfigurar a sessão?", "Isso apaga o cofre atual (sessao.enc) deste pendrive. Você precisará importar a sessão Google de novo e criar uma nova senha.");
        card.Spacing = 12;
        var yes = new Button { Content = "Apagar cofre e reconfigurar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Voltar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => { try { File.Delete(Paths.VaultFile); } catch { } UnlockCache.Clear(AppSession.Machine.MachineId); AppSession.Store.Log("nota", "Cofre de sessão recriado."); ShowOnboarding(); };
        no.Click += (_, _) => ShowUnlock();
        card.Children.Add(yes); card.Children.Add(no);
        ShowOverlay(card);
    }

    private void ShowOnboarding(string? error = null)
    {
        SetStatus("Primeira configuração da sessão.");
        var (hasCred, existing) = CredStore.Read();
        string existingTarget = CredStore.Target;
        if (!hasCred && CredStore.FindSessions().FirstOrDefault() is { target: not null } alt) { hasCred = true; existing = alt.json; existingTarget = alt.target; }
#if DEBUG
        if (Environment.GetEnvironmentVariable("GENIO_FAKE_SESSION") == "1") existing = "{\"fake\":true}";
#endif
        bool hasLocal = existing != null;

        var card = DialogHeader("Configurar a sessão Google", "Primeiro uso deste pendrive: entre com a sua conta Google uma vez. A sessão fica criptografada (AES-256) com uma senha mestra e acompanha a pasta para qualquer PC.");
        card.Spacing = 12;
        if (error != null) card.Children.Add(new TextBlock { Text = error, Foreground = Pal.B(Pal.Bad), TextWrapping = TextWrapping.Wrap });

        var fromLocal = new Button
        {
            Content = hasLocal ? "Importar a sessão deste computador" : "Nenhuma sessão do Gemini encontrada neste computador",
            Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = hasLocal, IsVisible = hasLocal
        };
        var fromFile = new Button { Content = "Importar de um arquivo (.json)…", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        // Login por navegador: sempre disponível. Se o PC já tem sessão, ela é guardada de lado e devolvida depois.
        var login = new Button
        {
            Content = hasLocal ? "Entrar com outra conta Google (navegador)" : "Entrar com Google (navegador + terminal)",
            Classes = { hasLocal ? "ghost" : "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        login.Click += async (_, _) =>
        {
            login.IsEnabled = false; fromFile.IsEnabled = false;
            login.Content = "Aguardando o login (navegador e terminal)…";
            SetStatus("Conclua o login no navegador e, se pedir, escolha o plano na janela do terminal.", true);
            string id = AppSession.Machine.MachineId;
            SessionGuard.Release(id, null);
            if (!SessionGuard.Stash()) { ShowOnboarding("Não consegui guardar a sessão deste PC, então não abri o login (nada foi alterado)."); return; }
            var preLogin = CredStore.ListTargets();
            SessionGuard.Adopt(id, null, preLogin);   // marca antes: se cair no meio do login, a próxima abertura limpa e devolve
            AgyAuth.Needed = true;   // sem credencial no PC agora: nada em segundo plano pode pedir outro login
            var res = await Task.Run(BrowserLogin);
            AgyAuth.Needed = false;
            if (_cleaned) return;    // fecharam a janela: a sessão do PC já voltou e não pode ser adotada como nossa
            SetStatus("Pronto.");
            if (res == null)
            {
                SessionGuard.Release(id, null);
                ShowOnboarding("Não encontrei a sessão depois do login. Tente de novo; se repetir, envie o arquivo Dados\\logs do pendrive.");
                return;
            }
            SessionGuard.Adopt(id, res.Value.target, preLogin, AgyInfo.Account(res.Value.json).email);   // será removida ao sair
            try { File.WriteAllText(Paths.TargetFile, res.Value.target); } catch { }   // o motor lê a sessão neste alvo
            ShowCreatePassword(res.Value.json);
        };
        fromLocal.Click += (_, _) => { try { File.WriteAllText(Paths.TargetFile, existingTarget); } catch { } ShowCreatePassword(existing!); };
        fromFile.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Escolha o arquivo da sessão", AllowMultiple = false,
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
                ShowCreatePassword(json);
            }
            catch (Exception ex) { ShowOnboarding("Arquivo inválido: " + ex.Message); }
        };
        if (hasLocal) { card.Children.Add(fromLocal); card.Children.Add(login); }
        else { card.Children.Add(login); card.Children.Add(fromLocal); }
        card.Children.Add(fromFile);
        card.Children.Add(new TextBlock { Text = "O login abre o navegador e uma janela de terminal: conclua no navegador e, se o terminal pedir para escolher o plano, escolha e tecle Enter. A credencial do Gênio é removida ao sair." + (hasLocal ? " Para usar outra conta, a sessão deste PC é guardada e devolvida ao fechar o Gênio; enquanto ele estiver aberto, o agy deste PC usa a conta do Gênio." : ""), Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
        ShowOverlay(card);
    }

    /// <summary>Executa <c>agy login</c> (abre o navegador), espera até 5 min e devolve a sessão criada e o alvo onde foi gravada, ou null.</summary>
    private static (string json, string target)? BrowserLogin()
    {
        try
        {
            // Foto das credenciais ANTES: só vale como resultado do login o que for novo ou tiver mudado (nunca uma credencial que já era do PC).
            var before = CredStore.FindSessions().ToDictionary(t => t.target, t => t.json);
            var (had, jsonBefore) = CredStore.Read();
            var psi = new System.Diagnostics.ProcessStartInfo(AppSession.MotorPath!)
            {
                UseShellExecute = false, CreateNoWindow = false,   // janela de terminal visível: o agy pergunta o plano ("Select a plan:") e precisa do teclado
                WorkingDirectory = Paths.Workspace(AppSession.Machine.MachineId),
            };
            psi.ArgumentList.Add("login");
            string home = Paths.AgyHome(AppSession.Machine.MachineId);
            psi.Environment["USERPROFILE"] = home; psi.Environment["HOME"] = home;
            using var p = System.Diagnostics.Process.Start(psi)!;
            _loginProc = p;
            if (!p.WaitForExit(300_000)) { try { p.Kill(true); } catch { } Paths.Log("login: tempo esgotado (5 min)"); return null; }
            Paths.Log($"login: agy saiu com código {p.ExitCode}");

            // O agy pode demorar um instante para gravar, e (em PCs novos) pode usar outro nome de alvo: procura nos dois.
            for (int i = 0; i < 10; i++)
            {
                var (exists, json) = CredStore.Read();
                if (exists && json != null && json.TrimStart().StartsWith('{') && (!had || json != jsonBefore)) return (json, CredStore.Target);
                var found = CredStore.FindSessions().Where(t => !before.TryGetValue(t.target, out var old) || old != t.json).ToList();
                if (found.Count > 0)
                {
                    Paths.Log("login: sessão encontrada em alvo alternativo: " + found[0].target);
                    return (found[0].json, found[0].target);
                }
                Thread.Sleep(500);
            }
            try   // diagnóstico: onde o agy gravou algo nos últimos minutos (só nomes, nunca conteúdo)
            {
                var since = DateTime.Now.AddMinutes(-6);
                var roots = new[] { home, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "antigravity"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini") };
                var changed = roots.Where(Directory.Exists)
                    .SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories).Where(f => !f.Contains("\\builtin\\") && !f.Contains("\\brain\\")))
                    .Where(f => File.GetLastWriteTime(f) > since).Take(15).Select(f => Path.GetFileName(f));
                Paths.Log("login: arquivos alterados pelo agy: " + string.Join(", ", changed));
            }
            catch { }
            Paths.Log("login: nenhuma credencial encontrada após o login (exit " + p.ExitCode + ")");
            return null;
        }
        catch (Exception ex) { Paths.Log("login: " + ex.Message); return null; }
        finally { _loginProc = null; }
    }

    private static volatile System.Diagnostics.Process? _loginProc;

    /// <summary>Encerra um login em andamento, para ele não gravar credencial depois da limpeza.</summary>
    private static void KillLogin()
    {
        try { if (_loginProc is { } p) { p.Kill(true); p.WaitForExit(3000); } } catch { }
    }


    private void ShowCreatePassword(string sessionJson, string? error = null)
    {
        var card = DialogHeader("Crie a senha mestra", "Ela protege a sessão guardada no pendrive. Sem ela, ninguém abre o cofre (nem você: anote em local seguro).");
        card.Spacing = 12;
        var p1 = PasswordBox("Nova senha (mín. 6 caracteres)");
        var p2 = PasswordBox("Repita a senha");
        var err = new TextBlock { Text = error ?? "", Foreground = Pal.B(Pal.Bad), FontSize = 12, IsVisible = error != null, TextWrapping = TextWrapping.Wrap };
        var go = new Button { Content = "Criar cofre e continuar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };

        async Task Submit()
        {
            string a = p1.Text ?? "", b = p2.Text ?? "";
            if (a.Length < 6) { err.Text = "Use pelo menos 6 caracteres."; err.IsVisible = true; return; }
            if (a != b) { err.Text = "As senhas não conferem."; err.IsVisible = true; return; }
            go.IsEnabled = false; go.Content = "Criptografando…";
            await Task.Run(() => Vault.Save(sessionJson, a));
            try { UnlockCache.Save(AppSession.Machine.MachineId, AppSession.Machine.Uuid, a); } catch { }
            AppSession.Store.Log("nota", "Sessão Google importada e protegida com senha mestra.");
            await ProceedWithSessionAsync(sessionJson, a);
        }
        go.Click += async (_, _) => await Submit();
        p2.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Submit(); } };
        card.Children.Add(p1); card.Children.Add(p2); card.Children.Add(err); card.Children.Add(go);
        ShowOverlay(card);
        Dispatcher.UIThread.Post(() => p1.Focus(), DispatcherPriority.Background);
    }

    private async Task ProceedWithSessionAsync(string json, string password)
    {
        AppSession.Password = password;
        try
        {
            string id = AppSession.Machine.MachineId;
            if (SessionGuard.IsInjected(id)) SessionGuard.Release(id, password);   // sobra nossa (inclui alvo alternativo do login): troca pela versão do cofre
            string tgt = File.Exists(Paths.TargetFile) ? File.ReadAllText(Paths.TargetFile).Trim() : CredStore.Target;
            var local = CredStore.FindSessions();   // qualquer nome, não só o salvo
            bool hasLocal = local.Count > 0 || CredStore.Read(tgt).exists;
            string? account = AgyInfo.Account(json).email;
            // Mesma conta já logada no PC: usa como está, sem alterar nem apagar. Outra conta: guarda a do PC e usa a do Gênio.
            bool usePc = local.Count > 0 && local.All(s => s.json == json || (account != null && AgyInfo.Account(s.json).email == account));
            if (!usePc && hasLocal && !SessionGuard.Stash())
            {
                usePc = true;
                AddNotice("Usando a conta deste PC", "Não consegui guardar a sessão deste computador, então não troquei de conta.", true);
            }
            if (!usePc && !SessionGuard.Inject(id, json, tgt))
            {
                SessionGuard.Release(id, password);   // devolve a sessão do PC
                usePc = true;
                AddNotice("Não consegui injetar a sessão", "O Windows recusou gravar no Credential Manager. Execute como Administrador.", true);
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

    // ================= encerrar =================
    private void ShowCloseDialog()
    {
        var card = DialogHeader("Encerrar o atendimento", "Use ao terminar o caso neste PC. Para só pausar e voltar depois, feche a janela no X: a conversa fica guardada e continua de onde parou.");
        card.Spacing = 10;
        Button Big(string title, string sub, string cls)
        {
            var b = new Button
            {
                Classes = { cls }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = cls == "primary" ? Pal.B("#1A1305") : Pal.B("#E6EAF2") }, new TextBlock { Text = sub, FontSize = 11.5, Foreground = cls == "primary" ? Pal.B("#4A3A10") : Pal.B(Pal.Muted), TextWrapping = TextWrapping.Wrap } } }
            };
            Avalonia.Automation.AutomationProperties.SetName(b, title); // leitores de tela / automação enxergam o título
            return b;
        }
        var pause = new Button();
        var end = Big("Encerrar e sair", "Fecha o caso: remove a sessão Google e a senha lembrada deste PC. O histórico e as conversas ficam salvos no pendrive.", "primary");
        var cancel = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };

        end.Click += (_, _) => FinishAndClose(true);
        cancel.Click += (_, _) => { if (_engine != null || !Vault.Exists || AppSession.Password != null) HideOverlay(); else BeginAuthAfterCancel(); };
        card.Children.Add(end); card.Children.Add(cancel);
        ShowOverlay(card);
    }

    private void BeginAuthAfterCancel() => _ = BeginAuthAsync();

    /// <summary>Fechar no X pausa o atendimento direto; só pergunta quando a IA está no meio de uma resposta.</summary>
    private void ShowBusyCloseDialog()
    {
        var card = DialogHeader("A IA ainda está trabalhando", "Se sair agora, a resposta e a ação em andamento serão interrompidas. O atendimento fica pausado e continua de onde parou.");
        card.Spacing = 12;
        var go = new Button { Content = "Sair e pausar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var stay = new Button { Content = "Continuar aguardando", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        go.Click += (_, _) => FinishAndClose(false);
        stay.Click += (_, _) => HideOverlay();
        card.Children.Add(go); card.Children.Add(stay);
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
        // Sem sessão (fechou na configuração/desbloqueio): não há atendimento a pausar. Sai direto e limpo.
        if (AppSession.Password == null)
        {
            _cleaned = true;
            KillLogin();
            try { SessionGuard.Release(AppSession.Machine.MachineId, null); } catch { }
            // só fecha o atendimento se ele nasceu agora e nunca chegou a ser usado; um atendimento retomado continua pausado
            try { if (AppSession.Store.Arrival is Arrival.NewPc or Arrival.KnownPc) { AppSession.Store.State.EngagementOpen = false; AppSession.Store.Save(); } } catch { }
            _cleaned = true; _closeConfirmed = true; return;
        }
        if (e.CloseReason == WindowCloseReason.OSShutdown || e.CloseReason == WindowCloseReason.ApplicationShutdown)
        {
            Cleanup(false); return;
        }
        e.Cancel = true;
        if (_engine?.Busy == true || _subs.Any(s => !s.Done)) { ShowBusyCloseDialog(); return; }
        FinishAndClose(false);
        return;

    }

    /// <summary>Salva a sessão renovada, remove a credencial do PC do cliente e fecha o atendimento (opcional).</summary>
    private void Cleanup(bool endEngagement)
    {
        if (_cleaned) return;
        _cleaned = true;
        try { _telemetry?.Dispose(); } catch { }
        try { CancelAllSubs(wait: true); } catch { }
        try { _engine?.DisposeAsync().AsTask().Wait(1500); } catch { }
        KillLogin();
        // salva o token renovado pelo agy no cofre e remove a credencial deste PC (só se foi injetada por nós)
        try { SessionGuard.Release(AppSession.Machine.MachineId, AppSession.Password); } catch (Exception ex) { Paths.Log("release: " + ex.Message); }
        try
        {
            AppSession.Store.Save();
            if (endEngagement)
            {
                UnlockCache.Clear(AppSession.Machine.MachineId);
                AppSession.Store.EndEngagement();
            }
            else AppSession.Store.Log("nota", "Atendimento pausado.");
        }
        catch { }
    }
}

