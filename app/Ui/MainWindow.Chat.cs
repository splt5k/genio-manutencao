using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

public sealed partial class MainWindow
{
    private readonly StackPanel _chatPanel = new() { Spacing = 14, Margin = new Thickness(24, 18, 24, 8) };
    private readonly ScrollViewer _chatScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 46, MaxHeight = 150, Watermark = "Descreva o problema deste PC…  (Enter envia · Shift+Enter quebra linha)" };
    private readonly Button _sendBtn = new() { Content = "Enviar", Classes = { "primary" }, MinWidth = 96 };
    private readonly WrapPanel _chips = new();
    private readonly Grid _chatView = new() { RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly Grid _histView = new() { IsVisible = false };
    private readonly StackPanel _histList = new() { Spacing = 8, Margin = new Thickness(24, 18) };
    private readonly Border _banner = new() { IsVisible = false };
    private Control? _welcome;

    private IEngine? _engine;
    private EngineMode _mode = EngineMode.Rapido;
    private bool _contextSent;
    private string? _modePrefix;
    private string? _resumeText;

    // bolha em streaming
    private StringBuilder? _sb;
    private ContentControl? _liveContent;
    private TextBlock? _liveActivity;
    private Spinner? _liveSpin;
    private DispatcherTimer? _renderTimer;
    private bool _dirty;
    private int _stepsDone;

    private Control BuildRightPanel()
    {
        // abas
        _tabChat.IsChecked = true;
        _tabChat.Click += (_, _) => ShowTab(true);
        _tabHist.Click += (_, _) => ShowTab(false);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(24, 14, 24, 0), Children = { _tabChat, _tabHist } };

        // chat
        _chatScroll.Content = _chatPanel;
        _chatPanel.Children.Add(_banner);
        _welcome = BuildWelcome();
        _chatPanel.Children.Add(_welcome);

        foreach (var q in Prompts.Quick)
        {
            var b = new Button { Content = q.Label, Classes = { "chip" } };
            b.Click += (_, _) => _ = SendUserAsync(q.Prompt, q.Label, q.Broad);
            _chips.Children.Add(b);
        }

        // Túnel: roda antes do TextBox (que com AcceptsReturn trataria o Enter como quebra de linha).
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; _ = SendFromInputAsync(); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _sendBtn.Click += async (_, _) =>
        {
            if (_engine?.Busy == true) { SetStatus("Interrompendo…", true); await _engine.CancelAsync(); }
            else await SendFromInputAsync();
        };

        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _sendBtn.Margin = new Thickness(10, 0, 0, 0); _sendBtn.VerticalAlignment = VerticalAlignment.Stretch; _sendBtn.VerticalContentAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_sendBtn, 1);
        inputRow.Children.Add(_input); inputRow.Children.Add(_sendBtn);

        var bottom = new StackPanel { Spacing = 10, Margin = new Thickness(24, 6, 24, 18), Children = { _chips, inputRow, BuildModelBar() } };
        Grid.SetRow(bottom, 1);
        Grid.SetRow(_chatScroll, 0);
        _chatView.Children.Add(_chatScroll); _chatView.Children.Add(bottom);

        _histView.Children.Add(new ScrollViewer { Content = _histList });

        var area = new Grid();
        area.Children.Add(_chatView); area.Children.Add(_histView);
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(area, 1);
        panel.Children.Add(tabs); panel.Children.Add(area);
        return new Border { Margin = new Thickness(6, 16, 16, 16), Classes = { "card" }, Padding = new Thickness(0), Child = panel, ClipToBounds = true };
    }

    private void ShowTab(bool chat)
    {
        _tabChat.IsChecked = chat; _tabHist.IsChecked = !chat;
        _chatView.IsVisible = chat; _histView.IsVisible = !chat;
        if (!chat) RefreshHistory();
    }

    private Control BuildWelcome()
    {
        var logoHost = new Grid { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
        logoHost.Children.Add(new Logo());
        return new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 40, 0, 0),
            Children =
            {
                logoHost,
                new TextBlock { Text = "Como posso ajudar neste PC?", FontSize = 22, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Descreva o problema com suas palavras ou use um atalho abaixo.\nEu só investigo o que você pedir — nada roda sozinho.", Classes = { "muted" }, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
    }

    // ================= inicialização =================
    private async Task InitAsync()
    {
        var store = AppSession.Store;
        var m = AppSession.Machine;
        SetStatus("Iniciando atendimento…", true);

        // histórico e faixa de contexto
        switch (store.Arrival)
        {
            case Arrival.NewPc:
                store.Log("inicio", "Primeiro atendimento neste PC.");
                ShowBanner("PC novo", $"Criei um perfil isolado para {m.Hostname}. Nada de outros computadores se mistura aqui.", Pal.Teal);
                break;
            case Arrival.KnownPc:
                store.Log("inicio", $"Novo atendimento (#{store.PreviousEngagements + 1}).");
                ShowBanner($"PC conhecido · atendimento #{store.PreviousEngagements + 1}", $"Já passei por aqui em {store.State.FirstSeen:dd/MM/yyyy}. O histórico deste PC está na aba ao lado.", Pal.Teal, withHistory: true);
                break;
            case Arrival.RebootResume:
                store.Log("reboot", "Reinicialização detectada; atendimento retomado.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Reinicialização detectada — atendimento retomado", "Lembro do que foi feito antes de reiniciar. Posso continuar de onde paramos e conferir se o reparo funcionou.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
            case Arrival.SameBootResume:
                store.Log("nota", "Gênio reaberto sem reinicialização.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Atendimento em andamento retomado", "O Gênio foi reaberto neste mesmo boot. A conversa anterior continua disponível.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
        }
        if (Enum.TryParse<EngineMode>(store.State.Mode, true, out var saved)) { _mode = saved; SyncModeButtons(); }

        StartTelemetry();

        if (AppSession.Demo) { await StartEngineAsync(); await DemoHooksAsync(); return; }
#if DEBUG
        // Somente em desenvolvimento: usa a sessão que já existe neste PC, sem passar pelo cofre.
        if (Environment.GetEnvironmentVariable("GENIO_NOAUTH") == "1") { await StartEngineAsync(); await DemoHooksAsync(); return; }
#endif
        await BeginAuthAsync();
    }

    /// <summary>Só no modo demo (GENIO_DEMO=1): permite fotografar telas/estados para QA visual.</summary>
    private async Task DemoHooksAsync()
    {
        string show = Environment.GetEnvironmentVariable("GENIO_DEMO_SHOW") ?? "";
        string msg = Environment.GetEnvironmentVariable("GENIO_DEMO_MSG") ?? "";
        if (msg.Length > 0) { await SendUserAsync(msg, msg, false); await Task.Delay(4500); }
        if (int.TryParse(Environment.GetEnvironmentVariable("GENIO_DEMO_PICK"), out int pick))
        {
            await Task.Delay(6000);
            _cbModel.SelectedIndex = pick;       // dispara a troca real de modelo (salva e reinicia o motor)
            await Task.Delay(6000);
        }
        switch (show)
        {
            case "hist": ShowTab(false); break;
            case "close": ShowCloseDialog(); break;
            case "unlock": ShowUnlock(); break;
            case "onboard": ShowOnboarding(); break;
            case "password": ShowCreatePassword("{}"); break;
        }
    }

    private void SyncModeButtons()
    {
        _modeRapido.IsChecked = _mode == EngineMode.Rapido;
        _modeSeguro.IsChecked = _mode == EngineMode.Seguro;
        _modeCompleto.IsChecked = _mode == EngineMode.Completo;
    }

    private async void OnModeClicked(ToggleButton clicked)
    {
        var target = clicked == _modeSeguro ? EngineMode.Seguro : clicked == _modeCompleto ? EngineMode.Completo : EngineMode.Rapido;
        if (_engine?.Busy == true) { SyncModeButtons(); SetStatus("Aguarde a resposta atual terminar para trocar de modo."); return; }
        _mode = target; SyncModeButtons();
        AppSession.Store.State.Mode = target.ToString().ToLowerInvariant(); AppSession.Store.Save();
        AppSession.Store.Log("nota", $"Modo alterado para {target}.");
        _modePrefix = Prompts.ModeNote(target);
        SetStatus($"Modo {target} ativo.");
        if (_engine != null) { await _engine.DisposeAsync(); await StartEngineAsync(); }
    }

    // ================= motor =================
    private async Task StartEngineAsync()
    {
        if (_engine != null) { try { await _engine.DisposeAsync(); } catch { } _engine = null; }
        var store = AppSession.Store;

        if (AppSession.Demo) _engine = new DemoEngine();
        else
        {
            if (AppSession.MotorPath == null || !File.Exists(AppSession.MotorPath))
            {
                SetEngineState("Motor ausente", Pal.Bad);
                AddNotice("Motor de IA não encontrado", "Não achei o agy.exe. Use a versão do Gênio com o motor embutido (build.ps1) ou coloque o agy.exe em Dados\\motor\\.", true);
                SetStatus("Motor de IA ausente.");
                return;
            }
            _engine = new AgyEngine(AppSession.MotorPath, AppSession.Machine.MachineId, _mode, store.State.ConversationId, store.State.Model);
        }
        _engine.Event += OnEngineEvent;
        try
        {
            SetStatus("Conectando ao motor de IA…", true);
            _quotaHit = false;
            await _engine.StartAsync();
            SetEngineState("IA pronta", Pal.Ok);
            StartInfoLoops();
            SetStatus("Pronto. Descreva o problema ou escolha um atalho.");
        }
        catch (Exception ex)
        {
            Paths.Log("Falha ao iniciar motor: " + ex);
            SetEngineState("Falha no motor", Pal.Bad);
            AddNotice("Não consegui iniciar o motor de IA", ex.Message, true);
            SetStatus("Falha ao iniciar o motor.");
        }
    }

    private void OnEngineEvent(EngineEvent e) => Dispatcher.UIThread.Post(() =>
    {
        switch (e.Kind)
        {
            case EngineEventKind.Ready:
                if (!string.IsNullOrEmpty(e.ConversationId) && !e.ConversationId.StartsWith("demo-")) { AppSession.Store.State.ConversationId = e.ConversationId; AppSession.Store.Save(); }
                break;
            case EngineEventKind.Delta:
                _sb?.Append(e.Text); _dirty = true;
                break;
            case EngineEventKind.Step:
                if (!Prompts.IsActionStep(e.StepType)) break;
                if (_liveActivity != null)
                {
                    bool done = e.StepState == "DONE";
                    if (done) { _stepsDone++; AppSession.Store.Log("acao", Prompts.FriendlyStep(e.StepType)); }
                    _liveActivity.Text = done ? $"{_stepsDone} ação(ões) concluída(s)" : Prompts.FriendlyStep(e.StepType) + "…";
                    SetStatus(Prompts.FriendlyStep(e.StepType) + "…", true);
                }
                break;
            case EngineEventKind.TurnDone:
                FinishTurn(e.Text);
                break;
            case EngineEventKind.Error:
                FinishTurn(null);
                if (e.IsQuota) AddNotice("Limite de uso da conta Google atingido", FriendlyQuota(e.Text), true);
                else AddNotice("A IA retornou um erro", e.Text, true);
                _quotaHit = e.IsQuota;
                SetEngineState(e.IsQuota ? "Sem cota" : "Erro", Pal.Warn);
                break;
            case EngineEventKind.ConversationLost:
                _ = RecoverConversationAsync();
                break;
            case EngineEventKind.Exited:
                if (!_quotaHit) SetEngineState("Motor parou", Pal.Bad);
                SetStatus(_quotaHit ? "Sem cota na conta Google. Tente novamente quando renovar." : "O motor de IA parou. Envie uma mensagem para reiniciá-lo.");
                _engineDead = true;
                FinishTurn(null);
                break;
        }
    });

    private bool _engineDead, _quotaHit;

    private static string FriendlyQuota(string raw)
    {
        int i = raw.IndexOf("Resets in", StringComparison.OrdinalIgnoreCase);
        string reset = i >= 0 ? raw[i..].Replace("Resets in", "Renova em").TrimEnd('.') : "";
        return $"A cota individual desta conta acabou. {reset}. Você pode esperar a renovação ou trocar a sessão por outra conta.".Replace(" .", ".");
    }

    // ================= enviar =================
    private async Task SendFromInputAsync()
    {
        string text = _input.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        _input.Text = "";
        await SendUserAsync(text, text, false);
    }

    private async Task SendUserAsync(string prompt, string display, bool broad)
    {
        if (_engine == null) { SetStatus("A IA ainda não está pronta."); return; }
        if (_engineDead) { _engineDead = false; await StartEngineAsync(); if (_engine == null) return; }
        if (_engine.Busy) { SetStatus("Aguarde a resposta atual (ou clique em Parar)."); return; }
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }

        AddUserBubble(display);
        AppSession.Store.Log("usuario", PcStore.Trunc(display, 400));

        _lastPrompt = prompt; _lastBroad = broad; _turnInFlight = true;
        string payload = ComposePayload(prompt, broad);

        BeginLiveBubble();
        SetBusyUi(true);
        try { await _engine.SendAsync(payload); }
        catch (Exception ex)
        {
            FinishTurn(null);
            AddNotice("Falha ao enviar", ex.Message, true);
            _engineDead = true;
        }
    }

    private string _lastPrompt = "";
    private bool _lastBroad, _turnInFlight;

    private string ComposePayload(string prompt, bool broad)
    {
        var payload = new StringBuilder();
        if (!_contextSent)
        {
            payload.AppendLine(Prompts.Context(AppSession.Machine, _mode, _resumeText));
            _contextSent = true; _resumeText = null; _modePrefix = null;
        }
        else if (_modePrefix != null) { payload.AppendLine($"[{_modePrefix}]"); _modePrefix = null; }
        if (broad && _mode != EngineMode.Completo) payload.AppendLine("[O técnico autorizou investigação ampla neste pedido.]");
        payload.Append(prompt);
        return payload.ToString();
    }

    /// <summary>A conversa guardada não existe mais (ex.: pasta do motor apagada): recomeça com o resumo do histórico.</summary>
    private async Task RecoverConversationAsync()
    {
        SetStatus("Conversa anterior não encontrada; recomeçando com o resumo do histórico…", true);
        AppSession.Store.State.ConversationId = null; AppSession.Store.Save();
        AppSession.Store.Log("nota", "Conversa anterior não encontrada; nova conversa iniciada com o resumo.");
        _contextSent = false;
        _resumeText = AppSession.Store.BuildResumeSummary();
        bool resend = _turnInFlight;
        await StartEngineAsync();
        if (resend && _engine != null)
        {
            try { await _engine.SendAsync(ComposePayload(_lastPrompt, _lastBroad)); }
            catch (Exception ex) { FinishTurn(null); AddNotice("Falha ao reenviar", ex.Message, true); _engineDead = true; }
        }
    }

    private void SetBusyUi(bool busy)
    {
        _sendBtn.Content = busy ? "Parar" : "Enviar";
        _sendBtn.Classes.Set("primary", !busy);
        _sendBtn.Classes.Set("ghost", busy);
        foreach (var c in _chips.Children.OfType<Button>()) c.IsEnabled = !busy;
        if (busy) SetEngineState("Pensando…", Pal.Gold);
        else if (!_engineDead) SetEngineState("IA pronta", Pal.Ok);
    }

    // ================= bolhas =================
    private void AddUserBubble(string text)
    {
        var b = new Border
        {
            Background = Pal.B("#2A2412"), BorderBrush = Pal.B("#5A4616"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(14, 10), MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#FFE9B8") }
        };
        _chatPanel.Children.Add(b); ScrollEnd();
    }

    private void BeginLiveBubble()
    {
        _sb = new StringBuilder(); _stepsDone = 0;
        _liveActivity = new TextBlock { Text = "Pensando…", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _liveSpin = new Spinner { Width = 14, Height = 14, Thickness = 2, VerticalAlignment = VerticalAlignment.Center };
        _liveContent = new ContentControl { Content = null };

        var logoHost = new Grid { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top }; logoHost.Children.Add(new Logo());
        var activity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _liveSpin, _liveActivity } };
        var card = new Border
        {
            Background = Pal.B("#10151D"), BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4), Padding = new Thickness(14, 10), MaxWidth = 760,
            Child = new StackPanel { Spacing = 8, Children = { activity, _liveContent } }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Left };
        card.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(card, 1);
        row.Children.Add(logoHost); row.Children.Add(card);
        _chatPanel.Children.Add(row); ScrollEnd();

        _renderTimer?.Stop();
        _renderTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Normal, (_, _) =>
        {
            if (!_dirty || _sb == null || _liveContent == null) return;
            _dirty = false;
            _liveContent.Content = MarkdownLite.Build(_sb.ToString());
            ScrollEnd();
        });
        _renderTimer.Start();
    }

    private void FinishTurn(string? finalText)
    {
        _ = RefreshQuotaAsync();
        _renderTimer?.Stop();
        if (_sb != null && _liveContent != null)
        {
            string text = _sb.Length > 0 ? _sb.ToString() : (finalText ?? "");
            if (text.Trim().Length > 0 && text != "(interrompido)")
            {
                _liveContent.Content = MarkdownLite.Build(text.TrimEnd());
                AppSession.Store.Log("ia", PcStore.Trunc(text.Trim(), 500));
            }
            else if (finalText == "(interrompido)") _liveContent.Content = new TextBlock { Text = "Interrompido.", Classes = { "muted" } };
            if (_liveActivity != null) _liveActivity.Text = _stepsDone > 0 ? $"{_stepsDone} ação(ões) executada(s)" : "Concluído";
            if (_liveSpin != null) _liveSpin.IsVisible = false;
        }
        _sb = null; _liveContent = null; _liveActivity = null; _liveSpin = null; _turnInFlight = false;
        SetBusyUi(false);
        SetStatus("Pronto.");
        ScrollEnd();
    }

    private void AddNotice(string title, string detail, bool bad)
    {
        var c = bad ? Pal.Warn : Pal.Teal;
        var b = new Border
        {
            Background = Pal.B("#1F1A0E"), BorderBrush = Pal.B(c), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) },
                    new SelectableTextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#D9C9A0") }
                }
            }
        };
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        _chatPanel.Children.Add(b); ScrollEnd();
    }

    private void ShowBanner(string title, string text, Color c, bool withHistory = false, bool resumeButton = false)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) });
        body.Children.Add(new TextBlock { Text = text, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (resumeButton)
        {
            var b = new Button { Content = "Continuar de onde paramos", Classes = { "primary" }, Padding = new Thickness(12, 6) };
            b.Click += (_, _) => _ = SendUserAsync("Retome o atendimento deste PC: revise o que foi feito antes, confira se o reparo funcionou e liste o que ainda falta testar. Não altere nada ainda; me diga o que verificou.", "Continuar de onde paramos", false);
            btns.Children.Add(b);
        }
        if (withHistory)
        {
            var h = new Button { Content = "Ver histórico deste PC", Classes = { "ghost" }, Padding = new Thickness(12, 6) };
            h.Click += (_, _) => ShowTab(false);
            btns.Children.Add(h);
        }
        if (btns.Children.Count > 0) body.Children.Add(btns);
        _banner.Background = Pal.B("#12171F"); _banner.BorderBrush = Pal.B(c); _banner.BorderThickness = new Thickness(1);
        _banner.CornerRadius = new CornerRadius(12); _banner.Padding = new Thickness(14, 10); _banner.Child = body; _banner.IsVisible = true;
    }

    private void ScrollEnd() => Dispatcher.UIThread.Post(() => _chatScroll.ScrollToEnd(), DispatcherPriority.Background);

    // ================= histórico =================
    private void RefreshHistory()
    {
        _histList.Children.Clear();
        var s = AppSession.Store.State; var m = AppSession.Machine;
        _histList.Children.Add(new TextBlock { Text = "Histórico deste PC", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
            Text = $"{m.Hostname} ({m.MachineId}) · primeiro atendimento em {s.FirstSeen:dd/MM/yyyy HH:mm} · aberto {s.Runs}x · guardado no pendrive em Dados\\pcs\\{m.MachineId}"
        });
        var items = AppSession.Store.ReadTimeline();
        items.Reverse();
        if (items.Count == 0) _histList.Children.Add(new TextBlock { Text = "Ainda não há registros.", Classes = { "muted" } });
        foreach (var e in items.Take(300))
        {
            var (label, color) = e.Kind switch
            {
                "inicio" => ("INÍCIO", Pal.Teal), "reboot" => ("REINÍCIO", Pal.Gold), "usuario" => ("VOCÊ", Color.Parse("#FFE9B8")),
                "acao" => ("AÇÃO", Pal.Teal), "ia" => ("IA", Color.Parse("#B8C2D4")), "fim" => ("FIM", Pal.Muted), _ => ("NOTA", Pal.Muted)
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("92,76,*") };
            row.Children.Add(new TextBlock { Text = e.Ts.ToString("dd/MM HH:mm"), Classes = { "muted", "mono" }, FontSize = 11.5 });
            var tag = new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Pal.B(color), VerticalAlignment = VerticalAlignment.Center };
            var shownText = e.Kind == "ia" ? PcStore.Trunc(System.Text.RegularExpressions.Regex.Replace(e.Text, @"\s*\n\s*", " "), 260) : e.Text;
            var txt = new SelectableTextBlock { Text = shownText, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            Grid.SetColumn(tag, 1); Grid.SetColumn(txt, 2);
            row.Children.Add(tag); row.Children.Add(txt);
            _histList.Children.Add(new Border { Padding = new Thickness(0, 6), BorderBrush = Pal.B("#1C2432"), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
        }
    }
}
