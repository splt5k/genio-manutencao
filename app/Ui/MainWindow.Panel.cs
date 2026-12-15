using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Painel lateral: detalhes dos alertas (com análise pela IA) e encerrar processo pelo botão direito.</summary>
public sealed partial class MainWindow
{
    // ================= alerta → detalhes + analisar com a IA =================
    private void ShowAlertDialog(Alert a)
    {
        var h = _lastHealth;
        var card = DialogHeader(a.Title, a.Detail);
        card.Spacing = 10;

        var lines = new List<string>();   // vira o contexto do prompt
        var list = new StackPanel { Spacing = 9 };

        if (a.Kind == "errors" && h != null)
        {
            foreach (var g in h.ErrorGroups)
            {
                lines.Add($"{g.Provider} (ID {g.Id}) x{g.Count}, última às {g.Last:HH:mm}" + (g.Message.Length > 0 ? $": {g.Message}" : ""));
                var item = new StackPanel { Spacing = 1 };
                item.Children.Add(new TextBlock { Text = $"{g.Provider} · ID {g.Id}", FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
                item.Children.Add(new TextBlock { Text = $"{g.Count}× · última às {g.Last:HH:mm}", Classes = { "muted" }, FontSize = 11 });
                if (g.Message.Length > 0)
                    item.Children.Add(new TextBlock { Text = g.Message, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#B8C2D4") });
                list.Children.Add(item);
            }
        }
        else if (a.Kind == "services" && h != null)
        {
            foreach (var s in h.FailedServices)
            {
                lines.Add("Serviço automático parado: " + s);
                list.Children.Add(new TextBlock { Text = s, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            }
        }
        else if (a.Kind == "disk" && h != null)
        {
            foreach (var d in h.PhysDisks.Where(d => d.HealthCode != 0))
            {
                lines.Add($"{d.Name} ({d.Media}, {Fmt.Gb(d.SizeGb)}): {d.Health}");
                list.Children.Add(new TextBlock { Text = $"{d.Name} · {d.Media} · {Fmt.Gb(d.SizeGb)} · {d.Health}", FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            }
        }
        if (lines.Count == 0) lines.Add(a.Detail);

        if (list.Children.Count > 0)
            card.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

        bool ready = _engine != null && !_engine.Busy;
        var go = new Button { Content = ready ? "Analisar com a IA e propor solução" : "IA indisponível agora", Classes = { "primary" }, IsEnabled = ready, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        go.Click += (_, _) =>
        {
            HideOverlay();
            ShowTab(true); _tabChat.IsChecked = true; _tabHist.IsChecked = false;
            string prompt = "Analise este alerta do painel e proponha a solução. NÃO altere nada agora: explique a causa provável, o risco e o plano de correção passo a passo, e espere o meu \"pode\" antes de executar qualquer coisa.\n\n"
                + $"Alerta: {a.Title}. {a.Detail}\nDetalhes coletados pelo painel:\n- " + string.Join("\n- ", lines);
            _ = SendUserAsync(prompt, $"Analisar alerta: {a.Title}", false);
        };
        close.Click += (_, _) => HideOverlay();
        card.Children.Add(go); card.Children.Add(close);
        ShowOverlay(card);
    }

    /// <summary>Abre a tela de erros mesmo quando eles não chegam a virar alerta (ex.: 3 erros nas últimas 24 h).</summary>
    private void OpenErrorsDialog()
    {
        var h = _lastHealth;
        if (h == null || h.ErrorCount24h == 0) return;
        ShowAlertDialog(new Alert(Sev.Info, $"{h.ErrorCount24h} erro(s) nas últimas 24 h", "Erros e críticos do log System do Windows, agrupados por origem.", "errors"));
    }

    // ================= encerrar processo (botão direito) =================
    // Nunca oferecer para processos que derrubam o Windows, a segurança ou o próprio Gênio/motor.
    private static readonly HashSet<string> ProtectedProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsm",
        "svchost", "dwm", "fontdrvhost", "MsMpEng", "NisSrv", "SecurityHealthService", "GenioManutencao", "agy",
    };

    private bool _procFreeze, _confirmOpen;

    private static bool IsProtected(string name) =>
        ProtectedProcs.Contains(name) || string.Equals(name, SelfName, StringComparison.OrdinalIgnoreCase);

    private static readonly string SelfName = Environment.ProcessPath is { } pp ? Path.GetFileNameWithoutExtension(pp) : "GenioManutencao";

    private void AttachProcMenu(Control row, ProcVm p)
    {
        bool prot = IsProtected(p.Name);
        var item = new MenuItem
        {
            Header = prot ? $"“{p.Name}” é do sistema e não pode ser encerrado" : $"Encerrar “{p.Name}”",
            IsEnabled = !prot,
        };
        item.Click += (_, _) => ConfirmKill(p.Name);
        var menu = new ContextMenu();
        menu.Items.Add(item);
        menu.Opened += (_, _) => _procFreeze = true;                       // a lista é recriada a cada amostra: congela enquanto o menu está aberto
        menu.Closed += (_, _) => { if (!_confirmOpen) _procFreeze = false; };
        row.ContextMenu = menu;
    }

    private void ConfirmKill(string name)
    {
        if (IsProtected(name)) return;
        int n = 0; double mem = 0;
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { n++; mem += p.WorkingSet64 / 1048576.0; } catch { }
            finally { p.Dispose(); }
        }
        if (n == 0) { SetStatus($"“{name}” já não está em execução."); _procFreeze = false; return; }

        _confirmOpen = true; _procFreeze = true;
        var card = DialogHeader($"Encerrar “{name}”?",
            $"{n} processo(s) com esse nome, usando {Fmt.Mb(mem)}. Todos serão finalizados à força (como o taskkill /f); o que não foi salvo nesse programa será perdido.");
        card.Spacing = 12;
        var yes = new Button { Content = "Encerrar à força", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => { CloseKillDialog(); _ = KillAsync(name); };
        no.Click += (_, _) => CloseKillDialog();
        card.Children.Add(yes); card.Children.Add(no);
        ShowOverlay(card);
    }

    private void CloseKillDialog() { _confirmOpen = false; _procFreeze = false; HideOverlay(); }

    private async Task KillAsync(string name)
    {
        if (IsProtected(name) || string.IsNullOrWhiteSpace(name)) return;
        SetStatus($"Encerrando “{name}”…", true);
        var (total, killed, denied) = await Task.Run(() =>
        {
            int t = 0, k = 0, d = 0;
            foreach (var p in Process.GetProcessesByName(name))
            {
                t++;
                try { p.Kill(); if (p.WaitForExit(2000)) k++; else d++; }
                catch { d++; }
                finally { p.Dispose(); }
            }
            return (t, k, d);
        });

        try { AppSession.Store.Log("acao", $"Processo “{name}” encerrado pelo técnico: {killed} de {total} instância(s)."); } catch { }
        Dispatcher.UIThread.Post(() =>
        {
            if (denied == 0) SetStatus($"“{name}” encerrado ({killed} instância(s)).");
            else
            {
                SetStatus($"“{name}”: {killed} encerrado(s), {denied} não puderam ser encerrados.");
                AddNotice("Não consegui encerrar tudo", $"{denied} de {total} processo(s) “{name}” recusaram o encerramento (acesso negado ou protegido pelo Windows).", true);
            }
        });
    }
}

public sealed partial class MainWindow
{
    private bool _sensorInstalling;

    private Button? _sensorBtn;   // instÃ¢ncia Ãºnica: o cartÃ£o Ã© reconstruÃ­do a cada amostra e um botÃ£o novo perderia o clique

    private void AddSensorInstallButton()
    {
        if (_sensorBtn == null)
        {
            _sensorBtn = new Button { Classes = { "ghost" }, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            ToolTip.SetTip(_sensorBtn, "Instala o driver PawnIO (oficial, via winget) para ler a temperatura do processador e da placa-mÃ£e.");
            _sensorBtn.Click += (_, _) => ConfirmSensorInstall();
        }
        _sensorBtn.Content = _sensorInstalling ? "Instalandoâ€¦" : "Instalar leitor de sensores";
        _sensorBtn.IsEnabled = !_sensorInstalling;
        _tempsPanel.Children.Add(_sensorBtn);
    }

    private void ConfirmSensorInstall()
    {
        var card = DialogHeader("Instalar leitor de sensores?",
            "Instala o PawnIO (namazso.PawnIO) pelo winget, o driver que o Windows precisa para o Gênio ler a temperatura do processador e da placa-mãe. É um driver assinado, sem reinício. Antivírus ou o isolamento de núcleo podem bloqueá-lo; se acontecer, o Gênio avisa. Pode ser removido depois em Aplicativos instalados.");
        card.Spacing = 12;
        var yes = new Button { Content = "Instalar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => { HideOverlay(); _ = InstallSensorDriverAsync(); };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes); card.Children.Add(no);
        ShowOverlay(card);
    }

    private async Task InstallSensorDriverAsync()
    {
        if (_sensorInstalling) return;
        _sensorInstalling = true;
        SetStatus("Instalando o leitor de sensores (PawnIO)…", true);
        int code = -1; string tail = "";
        try
        {
            code = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo("winget", "install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi)!;
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(180000)) { try { p.Kill(true); } catch { } return -2; }
                tail = o.Trim().Split('\n').LastOrDefault()?.Trim() ?? "";
                return p.ExitCode;
            });
        }
        catch (Exception ex) { tail = ex.Message; }
        _sensorInstalling = false;
        // 0 = instalou; 0x8A150061 = já instalado
        bool ok = code == 0 || code == unchecked((int)0x8A150061);
        try { AppSession.Store.Log("acao", ok ? "Driver de sensores PawnIO instalado pelo técnico (winget)." : $"Falha ao instalar o PawnIO (código {code}): {tail}"); } catch { }
        if (ok) { SetStatus("Leitor de sensores instalado. Atualizando…"); await Task.Delay(1500); _telemetry?.RestartSensors(); }
        else SetStatus(code == -2 ? "A instalação demorou demais e foi cancelada." : $"Não consegui instalar o leitor de sensores ({tail}). Sem internet ou sem winget? Peça para a IA instalar.");
    }
}
