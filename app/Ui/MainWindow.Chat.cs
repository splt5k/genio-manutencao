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
    private readonly StackPanel _chatPanel = new() { Spacing = 16, Margin = new Thickness(20, 18, 20, 14), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer _chatScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 40,
        MaxHeight = 140,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Padding = new Thickness(6, 9),
        Watermark = "Descreva o problema deste PC… (Enter envia · Shift+Enter quebra linha)"
    };
    private readonly Button _sendBtn = new() { Content = "Enviar", Classes = { "primary" }, MinWidth = 86, Height = 38, Padding = new Thickness(14, 0), VerticalAlignment = VerticalAlignment.Bottom, VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
    private Border? _composerBorder;
    private readonly WrapPanel _chips = new() { IsVisible = false };
    private readonly Grid _chatView = new() { RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly Grid _histView = new() { IsVisible = false };
    private readonly StackPanel _histList = new() { Spacing = 10, Margin = new Thickness(24, 18), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Border _banner = new() { IsVisible = false };
    private readonly Border _undoBar = new() { IsVisible = false, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1) };
    private Control? _welcome;
    private int _visibleTurnCounter;

    private IEngine? _engine;
    private EngineMode _mode = EngineMode.Rapido;
    private bool _contextSent;
    private string? _modePrefix;
    private string? _resumeText;
    private string _lastSentPayload = "";
    private bool _isTurnRunning;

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
        WireTurnControllerEvents();

        // abas limpas
        _tabChat.IsChecked = true;
        _tabChat.Click += (_, _) => ShowTab(true);
        _tabHist.Click += (_, _) => ShowTab(false);
        _exportBtn = new Button { Content = "Exportar PDF", Classes = { "ghost" }, FontSize = 12, Padding = new Thickness(11, 5), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_exportBtn, "Salva a conversa inteira em PDF na pasta data\\exportar");
        _exportBtn.Click += async (_, _) => await ExportChatAsync();
        var newChatBtn = new Button { Content = "+ Novo chat", Classes = { "ghost" }, FontSize = 12, Padding = new Thickness(11, 5), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(newChatBtn, "Encerra o atendimento atual e inicia um novo chat do zero");
        newChatBtn.Click += (_, _) => ConfirmNewEngagement();
        var tabsLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _tabChat, _tabHist } };
        var tabsRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { newChatBtn, _exportBtn } };
        Grid.SetColumn(tabsRight, 1);
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(20, 12, 20, 8), Children = { tabsLeft, tabsRight } };

        // coluna de leitura centralizada (MaxWidth = 760)
        var chatCenter = new Grid { Children = { _chatPanel }, HorizontalAlignment = HorizontalAlignment.Stretch };
        _chatScroll.Content = chatCenter;
        _chatPanel.Children.Add(_banner);
        _chatPanel.Children.Add(_stopBanner);
        _chatPanel.Children.Add(_undoBar);
        _welcome = BuildWelcome();
        _chatPanel.Children.Add(_welcome);

        // composer limpo: [anexar] [mic] [TextBox sempre editavel] [Enviar / PARAR contextual]
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                _ = SendFromInputAsync(forceSend: true);
            }
            else if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _ = PasteAsync();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        _sendBtn.Click += async (_, _) =>
        {
            if (_isTurnRunning) await StopNowAsync();
            else await SendFromInputAsync(forceSend: true);
        };

        var attachBtn = new Button
        {
            Content = "📎",
            Classes = { "subtle" },
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Bottom,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 15
        };
        ToolTip.SetTip(attachBtn, "Anexar imagem ou arquivo (Ctrl+V ou arrastar para a janela)");
        attachBtn.Click += async (_, _) => await PickFilesAsync();

        var micBtn = BuildMicButton();

        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(micBtn, 1);
        Grid.SetColumn(_input, 2);
        Grid.SetColumn(_sendBtn, 3);
        inputRow.Children.Add(attachBtn);
        inputRow.Children.Add(micBtn);
        inputRow.Children.Add(_input);
        inputRow.Children.Add(_sendBtn);

        _composerBorder = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = inputRow
        };
        RefreshComposerVisuals();

        var bottomInner = new StackPanel
        {
            Spacing = 8,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { _subPanel, _attachBar, _composerBorder, BuildModelBar() }
        };
        var bottom = new Border
        {
            Padding = new Thickness(20, 8, 20, 14),
            Child = bottomInner
        };
        Grid.SetRow(bottom, 1);
        Grid.SetRow(_chatScroll, 0);
        _chatView.Children.Add(_chatScroll);
        _chatView.Children.Add(bottom);

        _histView.Children.Add(new ScrollViewer { Content = _histList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var area = new Grid();
        area.Children.Add(_chatView);
        area.Children.Add(_histView);

        var tabSep = new Border { Height = 1, Background = Pal.B(Pal.Hairline) };
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(tabSep, 1);
        Grid.SetRow(area, 2);
        panel.Children.Add(tabs);
        panel.Children.Add(tabSep);
        panel.Children.Add(area);

        _rightCardBorder = new Border
        {
            Margin = new Thickness(6, 14, 16, 14),
            Classes = { "card" },
            Padding = new Thickness(0),
            Child = panel,
            ClipToBounds = true
        };
        return _rightCardBorder;
    }

    private void RefreshComposerVisuals()
    {
        if (_composerBorder == null) return;
        _composerBorder.Background = Pal.B(Pal.InputBg);
        if (_dictation?.IsActive == true)
            _composerBorder.BorderBrush = Pal.B(_voicePulse ? Pal.Bad : Pal.Gold);
        else
            _composerBorder.BorderBrush = Pal.B(Pal.Border);
    }

    private void ShowTab(bool chat)
    {
        _tabChat.IsChecked = chat;
        _tabHist.IsChecked = !chat;
        _chatView.IsVisible = chat;
        _histView.IsVisible = !chat;
        if (_exportBtn != null) _exportBtn.IsVisible = chat;
        if (!chat) RefreshHistory();
    }

    private Control BuildWelcome()
    {
        var logoHost = new Grid { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
        logoHost.Children.Add(new Logo());

        // 4 cartoes de atalho do PRD em grade 2x2 (LocalRouter primeiro = 0 tokens)
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 10,
            RowSpacing = 10,
            MaxWidth = 640,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var shortcuts = LocalRouter.Shortcuts;
        for (int i = 0; i < shortcuts.Length && i < 4; i++)
        {
            var sc = shortcuts[i];
            var btn = new Button
            {
                Classes = { "shortcut" },
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                new TextBlock { Text = sc.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                                new Border
                                {
                                    CornerRadius = new CornerRadius(5),
                                    Padding = new Thickness(5, 1),
                                    Background = Pal.B(Pal.TealSoft),
                                    Child = new TextBlock { Text = "local", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Teal) }
                                }
                            }
                        },
                        new TextBlock { Text = sc.Subtitle, Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            btn.Click += (_, _) => RunLocalShortcut(sc.Id, sc.Title);
            Grid.SetColumn(btn, i % 2);
            Grid.SetRow(btn, i / 2);
            grid.Children.Add(btn);
        }

        return new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 32, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                logoHost,
                new TextBlock { Text = "Como posso ajudar neste PC?", FontSize = 21, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock
                {
                    Text = "Escolha um atalho local (0 tokens) ou descreva o problema com suas palavras.",
                    Classes = { "muted" },
                    FontSize = 13,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                grid
            }
        };
    }

    private void RunLocalShortcut(string shortcutId, string title)
    {
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        var decision = LocalRouter.Route(title, false, shortcutId, AppSession.Machine, _lastSnapshot, _lastHealth);
        AddUserBubble(title);
        AppSession.Store.Log("usuario", PcStore.Trunc(title, 400));
        AppSession.Store.AppendChat("user", title);
        AppSession.Conversations?.AddTurn(new BranchTurn(Guid.NewGuid().ToString("N")[..12], "user", title, DateTime.UtcNow));
        ShowLocalAnswerCard(title, decision);
    }

    private void ShowLocalAnswerCard(string userPrompt, RouteDecision decision)
    {
        string md = decision.LocalResponseMarkdown ?? "Sem leitura local disponível.";
        RenderLocalAnswerBubble(userPrompt, md, decision.LocalDetails, decision.OfferAnalyzeWithAi);

        AppSession.Store.Log("ia", "[local] " + PcStore.Trunc(md, 400));
        AppSession.Store.AppendChat("ia", md);
        AppSession.Conversations?.AddTurn(new BranchTurn(Guid.NewGuid().ToString("N")[..12], "ia", md, DateTime.UtcNow, ToolSummary: decision.LocalDetails, IsLocalAnswer: true));
        RefreshCostFooter();
        ScrollEnd();
    }

    private void RenderLocalAnswerBubble(string userPrompt, string md, string? localDetails, bool offerAnalyzeWithAi)
    {
        var stack = new StackPanel { Spacing = 8 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2),
            Background = Pal.B(Pal.TealSoft),
            Child = new TextBlock { Text = "Leitura local · 0 tokens", FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Teal) }
        });
        stack.Children.Add(head);
        stack.Children.Add(MarkdownLite.Build(md));

        if (!string.IsNullOrWhiteSpace(localDetails))
        {
            var detailBox = new Border
            {
                IsVisible = false,
                Background = Pal.B(Pal.CodeBg),
                BorderBrush = Pal.B(Pal.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7),
                Child = new SelectableTextBlock { Text = localDetails, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B(Pal.Text) }
            };
            var toggle = new Button { Content = "▸ Ver detalhes da leitura", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(4, 2), MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Left };
            toggle.Click += (_, _) =>
            {
                detailBox.IsVisible = !detailBox.IsVisible;
                toggle.Content = detailBox.IsVisible ? "▾ Ocultar detalhes" : "▸ Ver detalhes da leitura";
            };
            stack.Children.Add(toggle);
            stack.Children.Add(detailBox);
        }

        if (offerAnalyzeWithAi)
        {
            var aiBtn = new Button { Content = "Analisar com IA", Classes = { "primary" }, Padding = new Thickness(14, 7), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Left };
            aiBtn.Click += async (_, _) =>
            {
                aiBtn.IsEnabled = false;
                string enriched = $"Analise este diagnóstico local para \"{userPrompt}\" e recomende a causa e a ação:\n\n{md}\n{(localDetails ?? "")}";
                await SendUserAsync(enriched, $"Analisar com IA: {userPrompt}", false, showBubble: false);
            };
            stack.Children.Add(aiBtn);
        }

        var logoHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top };
        logoHost.Children.Add(new Logo());
        var card = new Border
        {
            Background = Pal.B(Pal.AiBubbleBg),
            BorderBrush = Pal.B(Pal.AiBubbleBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(14, 11),
            Child = stack
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Stretch };
        card.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(card, 1);
        row.Children.Add(logoHost);
        row.Children.Add(card);
        _chatPanel.Children.Add(row);
    }

    // ================= inicializacao =================
    private async Task InitAsync()
    {
        var store = AppSession.Store;
        var m = AppSession.Machine;
        SetStatus("Iniciando atendimento…", true);

        // Inicializa ActionJournal e ConversationStore para o atendimento atual
        AppSession.Journal = new ActionJournal(m.MachineId);
        AppSession.Journal.LoadAndRecover(_ => ReconcileOutcome.Unconfirmed);
        AppSession.Conversations = new ConversationStore();
        var curEng = store.CurrentEngagement();
        var legacyChat = curEng == null ? null : store.ReadEngagementChat(curEng);
        AppSession.Conversations.LoadOrMigrate(m.MachineId, legacyChat);

        switch (store.Arrival)
        {
            case Arrival.NewPc:
                store.Log("inicio", "Primeiro atendimento neste PC.");
                ShowBanner("PC novo", $"Perfil isolado criado para {m.Hostname}. Nada de outros computadores se mistura aqui.", Pal.Teal);
                break;
            case Arrival.KnownPc:
                store.Log("inicio", $"Novo atendimento (#{store.PreviousEngagements + 1}).");
                ShowBanner($"PC conhecido · atendimento #{store.PreviousEngagements + 1}", $"Já passei por aqui em {store.State.FirstSeen:dd/MM/yyyy}. Veja o histórico na aba ao lado.", Pal.Teal, withHistory: true);
                break;
            case Arrival.RebootResume:
                store.Log("reboot", "Reinicialização detectada; atendimento retomado.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Reinicialização detectada - atendimento retomado", "Lembro do que foi feito antes de reiniciar. Podemos conferir se o reparo funcionou.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
            case Arrival.SameBootResume:
                store.Log("nota", "Gênio reaberto sem reinicialização.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Atendimento em andamento retomado", "A conversa anterior continua disponível logo abaixo.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
        }
        if (store.Arrival is Arrival.SameBootResume or Arrival.RebootResume) RestoreChat();
        if (Enum.TryParse<EngineMode>(store.State.Mode, true, out var saved)) { _mode = saved; SyncModeButtons(); }

        RefreshCostFooter();
        StartTelemetry();

        if (AppSession.Demo) { await StartEngineAsync(); return; }
#if DEBUG
        if (Environment.GetEnvironmentVariable("GENIO_NOAUTH") == "1") { await StartEngineAsync(); return; }
#endif
        await BeginAuthAsync();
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
        _mode = target;
        SyncModeButtons();
        AppSession.Store.State.Mode = target.ToString().ToLowerInvariant();
        AppSession.Store.Save();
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
                AddNotice("Motor de IA não encontrado", "Não achei o agy.exe em data\\motor\\.", true);
                SetStatus("Motor de IA ausente.");
                return;
            }
            SetStatus("Conferindo o login do motor de IA…", true);
            if (await AgyAuth.SignedInAsync(AppSession.MotorPath, AppSession.Machine.MachineId) == false) { OnAuthNeeded(); return; }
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
            SetStatus("Pronto. Escolha um atalho ou descreva o problema.");
        }
        catch (Exception ex)
        {
            Paths.Log("Falha ao iniciar motor: " + ex);
            SetEngineState("Falha no motor", Pal.Bad);
            AddNotice("Não consegui iniciar o motor de IA", ex.Message, true);
            SetStatus("Falha ao iniciar o motor.");
        }
    }

    private Control? _authCard, _authNotice;

    private void OnAuthNeeded()
    {
        _engineDead = true;
        SetEngineState("Sem login", Pal.Bad);
        SetStatus("O motor de IA está sem login.");
        if (_authCard != null) _chatPanel.Children.Remove(_authCard);
        if (_authNotice != null) _chatPanel.Children.Remove(_authNotice);
        AddNotice("O motor de IA pediu login", "A sessão não foi aceita pelo motor. Use Menu > Conta e segurança > Sair da conta e entre novamente.", true);
        _authNotice = _chatPanel.Children[^1];
        var retry = new Button { Content = "Tentar de novo", Classes = { "primary" }, Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        retry.Click += async (_, _) =>
        {
            retry.IsEnabled = false;
            AgyAuth.Needed = false;
            _engineDead = false;
            await StartEngineAsync();
            if (_engine != null && !AgyAuth.Needed)
            {
                retry.IsVisible = false;
                if (_authNotice != null) _authNotice.IsVisible = false;
            }
        };
        _authCard = retry;
        _chatPanel.Children.Add(retry);
        ScrollEnd();
    }

    private void OnEngineEvent(EngineEvent e) => Dispatcher.UIThread.Post(() =>
    {
        switch (e.Kind)
        {
            case EngineEventKind.Ready:
                if (!string.IsNullOrEmpty(e.ConversationId) && !e.ConversationId.StartsWith("demo-"))
                {
                    AppSession.Store.State.ConversationId = e.ConversationId;
                    AppSession.Store.Save();
                    AppSession.Store.NoteConversation(e.ConversationId);
                }
                break;
            case EngineEventKind.Delta:
                if (_sb != null && _sb.Length == 0 && !string.IsNullOrEmpty(e.Text))
                    AppSession.Turn.MarkFirstText(_lastTurnEpoch, _lastTurnId);
                _sb?.Append(e.Text);
                _dirty = true;
                break;
            case EngineEventKind.Step:
                if (!Prompts.IsActionStep(e.StepType)) break;
                if (_liveActivity != null)
                {
                    bool done = e.StepState == "DONE";
                    if (done) { _stepsDone++; AppSession.Store.Log("acao", Prompts.FriendlyStep(e.StepType)); }
                    _liveActivity.Text = done ? $"{_stepsDone} etapa(s) concluída(s)" : Prompts.FriendlyStep(e.StepType) + "…";
                    SetStatus(Prompts.FriendlyStep(e.StepType) + "…", true);
                }
                break;
            case EngineEventKind.TurnDone:
                if (!string.IsNullOrEmpty(e.ConversationId) && !e.ConversationId.StartsWith("demo-"))
                {
                    AppSession.Store.State.ConversationId = e.ConversationId;
                    AppSession.Store.Save();
                    AppSession.Store.NoteConversation(e.ConversationId);
                }
                FinishTurn(e.Text, e.Usage);
                if (_queue.Count > 0 && (e.Text != "(interrompido)" || _drainAfterCancel))
                {
                    _drainAfterCancel = false;
                    _ = DrainQueueAsync();
                }
                break;
            case EngineEventKind.Error:
                FinishTurn(null);
                if (e.IsAuth) OnAuthNeeded();
                else if (e.IsQuota) AddNotice("Limite de uso da conta Google atingido", FriendlyQuota(e.Text), true);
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
    private async Task SendFromInputAsync(bool forceSend = false)
    {
        if (_dictation != null) await StopVoiceForSendAsync(fromUserStop: false);
        else while (_voiceBusy) await Task.Delay(60);

        string text = _input.Text?.Trim() ?? "";
        if (text.Length == 0 && _attachments.Count == 0) return;
        if (text.Length == 0) text = "Analise o(s) arquivo(s) anexado(s).";

        bool hasAtt = _attachments.Count > 0;
        _draftText = text;
        _draftAttachments = _attachments.ToList();

        // Roteador local primeiro (0 tokens para consultas diretas e fechadas sem anexos)
        if (!hasAtt && _engine?.Busy != true && _queue.Count == 0)
        {
            var route = LocalRouter.Route(text, false, null, AppSession.Machine, _lastSnapshot, _lastHealth);
            if (route.Target == RouteTarget.LocalAnswer)
            {
                _input.Text = "";
                if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
                AddUserBubble(text);
                AppSession.Store.Log("usuario", PcStore.Trunc(text, 400));
                AppSession.Store.AppendChat("user", text);
                AppSession.Conversations?.AddTurn(new BranchTurn(Guid.NewGuid().ToString("N")[..12], "user", text, DateTime.UtcNow));
                ShowLocalAnswerCard(text, route);
                _draftText = "";
                _draftAttachments.Clear();
                return;
            }
        }

        if (_engine == null && !AppSession.Demo) { SetStatus("A IA ainda não está pronta."); return; }

        _input.Text = "";
        _stopped = false;
        var (ai, show) = TakeAttachments(text);

        if (_engine != null && (_engine.Busy || _queue.Count > 0))
        {
            EnqueueMessage(text + ai, text + show, false);
            if (!_engine.Busy) await DrainQueueAsync();
            return;
        }
        await SendUserAsync(text + ai, text + show, false);
    }

    private async Task SendUserAsync(string prompt, string display, bool broad, bool showBubble = true)
    {
        if (_engine == null && !_engineDead) { if (showBubble) _input.Text = display; SetStatus("A IA ainda não está pronta."); return; }
        if (_engineDead)
        {
            _engineDead = false;
            AgyAuth.Needed = false;
            await StartEngineAsync();
            if (_engine == null || _engineDead) { if (showBubble) _input.Text = display; return; }
        }
        if (_engine == null) return;
        if (_engine.Busy) { EnqueueMessage(prompt, display, broad); return; }
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        _stopped = false;
        _stopBanner.IsVisible = false;

        if (showBubble)
        {
            AddUserBubble(display);
            AppSession.Store.Log("usuario", PcStore.Trunc(display, 400));
            AppSession.Store.AppendChat("user", display);
            AppSession.Conversations?.AddTurn(new BranchTurn(Guid.NewGuid().ToString("N")[..12], "user", display, DateTime.UtcNow));
        }

        _lastPrompt = prompt;
        _lastBroad = broad;
        _turnInFlight = true;

        var (epoch, turnId) = AppSession.Turn.BeginTurn();
        _lastTurnEpoch = epoch;
        _lastTurnId = turnId;
        AppSession.Gate.ResetTurn(epoch, turnId);

        string payload = ComposePayload(prompt, broad);
        _lastSentPayload = PrivacySanitizer.Sanitize(payload, Environment.UserName);

        BeginLiveBubble();
        SetBusyUi(true);
        try { await _engine.SendAsync(_lastSentPayload); }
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
            payload.AppendLine(Prompts.Context(AppSession.Machine, _mode, _resumeText, SubagentsOn));
            _newRules.Clear();
            _contextSent = true;
            _resumeText = null;
            _modePrefix = null;
            _subNote = null;
        }
        else if (_modePrefix != null) { payload.AppendLine($"[{_modePrefix}]"); _modePrefix = null; }
        if (_subNote != null) { payload.AppendLine(_subNote); _subNote = null; }
        if (_interrupted)
        {
            payload.AppendLine("[O técnico interrompeu o seu trabalho anterior" + (_interruptCmd != null ? $" enquanto rodava: {ClipCmd(_interruptCmd)}" : "")
                + ". Isso pode ter ficado incompleto: confira o estado atual antes de continuar.]");
            _interrupted = false;
            _interruptCmd = null;
        }
        if (_newRules.Count > 0)
        {
            foreach (var r in _newRules) payload.AppendLine($"[NOVA REGRA DO TÉCNICO, vale daqui em diante: {r}]");
            _newRules.Clear();
        }
        if (broad && _mode != EngineMode.Completo) payload.AppendLine("[O técnico autorizou investigação ampla neste pedido.]");
        payload.Append(prompt);
        return payload.ToString();
    }

    private async Task RecoverConversationAsync()
    {
        SetStatus("Conversa anterior não encontrada; recomeçando com o resumo do histórico…", true);
        AppSession.Store.State.ConversationId = null;
        AppSession.Store.Save();
        AppSession.Store.Log("nota", "Conversa anterior não encontrada; nova conversa iniciada com o resumo.");
        _contextSent = false;
        _resumeText = AppSession.Store.BuildEngagementSummary(AppSession.Store.CurrentEngagement()?.Number ?? 0);
        bool resend = _turnInFlight;
        await StartEngineAsync();
        if (resend && _engine != null)
        {
            try { await _engine.SendAsync(ComposePayload(_lastPrompt, _lastBroad)); }
            catch (Exception ex) { FinishTurn(null); AddNotice("Falha ao reenviar", ex.Message, true); _engineDead = true; }
        }
    }

    private const long LongConvInput = 100_000;
    private bool _longOffered;

    private Control LongConvCard(TokenUsage u)
    {
        var go = new Button { Content = "Continuar com resumo", Classes = { "primary" }, Padding = new Thickness(12, 5), FontSize = 12 };
        var skip = new Button { Content = "Ignorar", Classes = { "ghost" }, Padding = new Thickness(12, 5), FontSize = 12 };
        var card = new Border
        {
            Background = Pal.B(Pal.AccentSoft),
            BorderBrush = Pal.B(Pal.Gold),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { go, skip } };
        card.Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = "Conversa longa", FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Gold) },
                new TextBlock { Text = $"Cada resposta já reenvia {TokenUsage.K(u.Input)} tokens de histórico. Reiniciar com o resumo reduz o gasto.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 },
                row
            }
        };
        skip.Click += (_, _) => card.IsVisible = false;
        go.Click += async (_, _) =>
        {
            if (_engine == null || _engine.Busy || _queue.Count > 0) { SetStatus("Espere a IA terminar antes de reiniciar a conversa.", true); return; }
            card.IsVisible = false;
            await RestartWithSummaryAsync();
        };
        return card;
    }

    private async Task RestartWithSummaryAsync()
    {
        var store = AppSession.Store;
        store.State.ConversationId = null;
        store.Save();
        store.Log("nota", "Conversa reiniciada com o resumo do atendimento.");
        _contextSent = false;
        _longOffered = false;
        _resumeText = store.BuildEngagementSummary(store.CurrentEngagement()?.Number ?? 0);
        await StartEngineAsync();
        AddNotice("Conversa reiniciada", "A IA recomeçou com o resumo do atendimento. O histórico acima continua visível.", false);
    }

    private void SetBusyUi(bool busy)
    {
        _isTurnRunning = busy;
        _sendBtn.Classes.Clear();
        if (busy)
        {
            _sendBtn.Classes.Add("danger");
            _sendBtn.Content = "PARAR";
            ToolTip.SetTip(_sendBtn, "Interrompe a resposta imediatamente (atalho: Esc)");
            SetEngineState("Pensando…", Pal.Gold);
        }
        else
        {
            _sendBtn.Classes.Add("primary");
            _sendBtn.Content = "Enviar";
            ToolTip.SetTip(_sendBtn, "Enviar mensagem (Enter)");
            if (!_engineDead) SetEngineState("IA pronta", Pal.Ok);
        }
        foreach (var c in _chips.Children.OfType<Button>()) c.IsEnabled = !busy;
    }

    // ================= bolhas =================
    private static SelectableTextBlock UserText(string text)
    {
        var tb = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Pal.B(Pal.UserBubbleText), LineHeight = 20 };
        var inl = new Avalonia.Controls.Documents.InlineCollection();
        Secrets.AddRun(inl, Secrets.Mark(text));
        tb.Inlines = inl;
        return tb;
    }

    private void AddUserBubble(string text)
    {
        int turnIdx = _visibleTurnCounter++;
        var b = new Border
        {
            Background = Pal.B(Pal.UserBubbleBg),
            BorderBrush = Pal.B(Pal.UserBubbleBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 4, 14),
            Padding = new Thickness(14, 10),
            MaxWidth = 600,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = UserText(text)
        };
        _chatPanel.Children.Add(new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, Children = { b, BubbleActions(text, true, turnIdx) } });
        ScrollEnd();
    }

    private void ShowUndoBar()
    {
        var restoreBtn = new Button { Content = "Restaurar conversa", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
        restoreBtn.Click += (_, _) =>
        {
            if (AppSession.Conversations?.RestoreRewind() == true)
            {
                _undoBar.IsVisible = false;
                ReloadActiveBranchView();
                SetStatus("Conversa original restaurada.");
            }
        };
        var closeBtn = new Button { Content = "Fechar", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(8, 4), MinHeight = 0 };
        closeBtn.Click += (_, _) => _undoBar.IsVisible = false;

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        g.Children.Add(new TextBlock { Text = "Conversa restaurada para esta pergunta.", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(restoreBtn, 1);
        Grid.SetColumn(closeBtn, 2);
        g.Children.Add(restoreBtn);
        g.Children.Add(closeBtn);

        _undoBar.Background = Pal.B(Pal.Elevated);
        _undoBar.BorderBrush = Pal.B(Pal.Gold);
        _undoBar.Child = g;
        _undoBar.IsVisible = true;
    }

    private void ReloadActiveBranchView()
    {
        _chatPanel.Children.Clear();
        _chatPanel.Children.Add(_banner);
        _chatPanel.Children.Add(_stopBanner);
        _chatPanel.Children.Add(_undoBar);
        _visibleTurnCounter = 0;

        var turns = AppSession.Conversations?.ActiveBranch.Turns ?? new List<BranchTurn>();
        if (turns.Count == 0)
        {
            _welcome = BuildWelcome();
            _chatPanel.Children.Add(_welcome);
            return;
        }
        _welcome = null;
        string lastUserPrompt = "";
        foreach (var t in turns)
        {
            if (t.Role == "user") { lastUserPrompt = t.Text; AddUserBubble(t.Text); }
            else if (t.IsLocalAnswer) RenderLocalAnswerBubble(lastUserPrompt, t.Text, t.ToolSummary, offerAnalyzeWithAi: true);
            else AddAssistantBubble(t.Text, t.SentPayload);
        }
        ScrollEnd();
    }

    private void BeginLiveBubble()
    {
        _sb = new StringBuilder();
        _stepsDone = 0;
        _liveActivity = new TextBlock { Text = "Pensando…", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _liveSpin = new Spinner { Width = 13, Height = 13, Thickness = 2, VerticalAlignment = VerticalAlignment.Center };
        _liveContent = new ContentControl { Content = null };

        var logoHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top };
        logoHost.Children.Add(new Logo());
        var activity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _liveSpin, _liveActivity } };
        var card = new Border
        {
            Background = Pal.B(Pal.AiBubbleBg),
            BorderBrush = Pal.B(Pal.AiBubbleBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(14, 11),
            Child = _liveCardPanel = new StackPanel { Spacing = 8, Children = { activity, BuildLiveLog(), _liveContent } }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Stretch };
        card.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(card, 1);
        row.Children.Add(logoHost);
        row.Children.Add(card);
        _chatPanel.Children.Add(row);
        ScrollEnd();

        StartLiveLog();
        _renderTimer?.Stop();
        // Throttle de 40 ms para streaming fluido sem sobrecarregar a UI.
        _renderTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Normal, (_, _) =>
        {
            if (!_dirty || _sb == null || _liveContent == null) return;
            _dirty = false;
            _liveContent.Content = MarkdownLite.Build(StripRules(StripActions(_sb.ToString())));
            ScrollEnd();
        });
        _renderTimer.Start();
    }

    private long _tokSession;

    private void FinishTurn(string? finalText, TokenUsage? usage = null)
    {
        if (usage != null) _tokSession += usage.Total;
        bool interrupted = finalText == "(interrompido)";
        string sentPayload = _lastSentPayload;

        _ = RefreshQuotaAsync();
        _renderTimer?.Stop();
        StopLiveLog(true);

        if (_sb != null && _liveContent != null)
        {
            string text = _sb.Length > 0 ? _sb.ToString() : (finalText ?? "");
            var suggested = ExtractRules(ref text);
            var proposedActions = interrupted ? new List<ProposedAction>() : ExtractActions(ref text);
            var tasks = interrupted ? new List<(string name, string instr)>() : ExtractTasks(ref text);

            AppSession.Cost.RecordTurn(
                _lastTurnEpoch,
                _lastTurnId,
                "fast",
                usage != null ? (int)usage.Input : null,
                usage != null ? (int)(usage.Output + usage.Thinking) : null,
                sentPayload,
                text,
                interrupted);
            RefreshCostFooter();

            if (tasks.Count > 0 && text.Trim().Length == 0)
            {
                _liveContent.Content = new TextBlock { Text = "Delegando: " + string.Join(", ", tasks.Select(t => t.name)) + "…", Classes = { "muted" } };
            }
            else if (text.Trim().Length > 0 && !interrupted)
            {
                string clean = text.TrimEnd();
                _liveContent.Content = BuildAssistantBody(clean, sentPayload);
                AppSession.Store.Log("ia", PcStore.Trunc(clean, 500));
                AppSession.Store.AppendChat("ia", clean);
                AppSession.Conversations?.AddTurn(new BranchTurn(Guid.NewGuid().ToString("N")[..12], "ia", clean, DateTime.UtcNow, SentPayload: sentPayload));
                _liveCardPanel?.Children.Add(BubbleActions(clean, false, sentPayload: sentPayload));
                foreach (var act in proposedActions) _liveCardPanel?.Children.Add(BuildApprovalCard(act));
                foreach (var s in suggested) _liveCardPanel?.Children.Add(RuleSuggestion(s));
            }
            else if (interrupted)
            {
                _liveContent.Content = new TextBlock { Text = "Interrompido.", Classes = { "muted" }, FontSize = 12 };
            }
            else if (finalText != null) // null = erro, que já gera o próprio aviso
            {
                _liveContent.Content = new TextBlock { Text = "A IA terminou sem responder. Envie a pergunta de novo.", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                Paths.Log("turno concluído sem texto de resposta");
            }

            if (_liveActivity != null)
                _liveActivity.Text = interrupted ? "Interrompido" : _stepsDone > 0 ? $"{_stepsDone} etapa(s) concluída(s)" : "Concluído";
            if (_liveSpin != null) _liveSpin.IsVisible = false;
            if (tasks.Count > 0) DispatchTasks(tasks);
            if (usage != null && usage.Input >= LongConvInput && !_longOffered && !interrupted)
            {
                _longOffered = true;
                _liveCardPanel?.Children.Add(LongConvCard(usage));
            }
        }

        if (!interrupted) AppSession.Turn.CompleteTurn(_lastTurnEpoch, _lastTurnId);
        _sb = null; _liveContent = null; _liveActivity = null; _liveSpin = null;
        _turnInFlight = false; _runningCmd = null;
        _draftText = ""; _draftAttachments.Clear();
        SetBusyUi(false);
        RefreshQueueUi();
        SetStatus(interrupted ? "Cancelado." : "Pronto.");
        ScrollEnd();
    }

    private void AddNotice(string title, string detail, bool bad)
    {
        var c = bad ? Pal.Warn : Pal.Teal;
        var b = new Border
        {
            Background = Pal.B(bad ? Pal.WarnSoft : Pal.TealSoft),
            BorderBrush = Pal.B(c),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) },
                    new SelectableTextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B(Pal.Text) }
                }
            }
        };
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        _chatPanel.Children.Add(b);
        ScrollEnd();
    }

    private void ShowBanner(string title, string text, Color c, bool withHistory = false, bool resumeButton = false)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) });
        body.Children.Add(new TextBlock { Text = text, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (resumeButton)
        {
            var b = new Button { Content = "Continuar de onde paramos", Classes = { "primary" }, Padding = new Thickness(12, 5), FontSize = 12 };
            b.Click += (_, _) => { _banner.IsVisible = false; _input.Focus(); };
            var chk = new Button { Content = "Conferir o que foi feito", Classes = { "ghost" }, Padding = new Thickness(12, 5), FontSize = 12 };
            chk.Click += (_, _) => { _banner.IsVisible = false; _ = SendUserAsync("Retome o atendimento deste PC: revise o que foi feito antes e liste o que falta testar. Não altere nada ainda.", "Conferir o que foi feito", false); };
            btns.Children.Add(b); btns.Children.Add(chk);
        }
        if (withHistory)
        {
            var h = new Button { Content = "Ver histórico", Classes = { "ghost" }, Padding = new Thickness(12, 5), FontSize = 12 };
            h.Click += (_, _) => ShowTab(false);
            btns.Children.Add(h);
        }
        if (btns.Children.Count > 0) body.Children.Add(btns);
        _banner.Background = Pal.B(Pal.Elevated);
        _banner.BorderBrush = Pal.B(c);
        _banner.BorderThickness = new Thickness(1);
        _banner.CornerRadius = new CornerRadius(12);
        _banner.Padding = new Thickness(14, 10);
        _banner.Child = body;
        _banner.IsVisible = true;
    }

    private void ScrollEnd() => Dispatcher.UIThread.Post(() => _chatScroll.ScrollToEnd(), DispatcherPriority.Background);

    // ================= linha do tempo bruta =================
    private void RefreshRawTimeline()
    {
        _histList.Children.Clear();
        var s = AppSession.Store.State;
        var m = AppSession.Machine;
        _histList.Children.Add(new TextBlock { Text = "Registro técnico completo", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" },
            TextWrapping = TextWrapping.Wrap,
            Text = $"{m.Hostname} ({m.MachineId}) · primeiro atendimento em {s.FirstSeen:dd/MM/yyyy HH:mm} · aberto {s.Runs}x · data\\pcs\\{m.MachineId}"
        });
        var items = AppSession.Store.ReadTimeline();
        items.Reverse();
        if (items.Count == 0) _histList.Children.Add(new TextBlock { Text = "Ainda não há registros.", Classes = { "muted" } });
        foreach (var e in items.Take(300))
        {
            var (label, color) = e.Kind switch
            {
                "inicio" => ("INÍCIO", Pal.Teal),
                "reboot" => ("REINÍCIO", Pal.Gold),
                "usuario" => ("VOCÊ", Pal.Text),
                "acao" => ("AÇÃO", Pal.Teal),
                "ia" => ("IA", Pal.Muted),
                "fim" => ("FIM", Pal.Muted),
                _ => ("NOTA", Pal.Muted)
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("92,76,*") };
            row.Children.Add(new TextBlock { Text = e.Ts.ToString("dd/MM HH:mm"), Classes = { "muted", "mono" }, FontSize = 11 });
            var tag = new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Pal.B(color), VerticalAlignment = VerticalAlignment.Center };
            var shownText = e.Kind == "ia" ? PcStore.Trunc(System.Text.RegularExpressions.Regex.Replace(e.Text, @"\s*\n\s*", " "), 260) : e.Text;
            var txt = new SelectableTextBlock { Text = Secrets.Redact(shownText), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            Grid.SetColumn(tag, 1); Grid.SetColumn(txt, 2);
            row.Children.Add(tag); row.Children.Add(txt);
            _histList.Children.Add(new Border { Padding = new Thickness(0, 6), BorderBrush = Pal.B(Pal.Hairline), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
        }
    }
}
