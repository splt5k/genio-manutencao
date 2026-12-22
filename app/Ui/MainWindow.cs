using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Genio.Services;

namespace Genio.Ui;

public sealed partial class MainWindow : Window
{
    // --- painel ao vivo (coluna esquerda preservada) ---
    private readonly RingGauge _cpuRing = new() { Width = 88, Height = 88 };
    private readonly RingGauge _ramRing = new() { Width = 88, Height = 88 };
    private readonly Sparkline _cpuSpark = new() { Height = 44 };
    private readonly Sparkline _ramSpark = new() { Height = 44 };
    private readonly TextBlock _cpuSub = new() { Classes = { "muted" }, FontSize = 11, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _ramSub = new() { Classes = { "muted" }, FontSize = 11, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _netDown = new() { FontWeight = FontWeight.SemiBold, FontSize = 12.5 };
    private readonly TextBlock _netUp = new() { FontWeight = FontWeight.SemiBold, FontSize = 12.5 };
    private readonly TextBlock _uptime = new() { Classes = { "muted" }, FontSize = 11 };
    private readonly StackPanel _disksPanel = new() { Spacing = 10 };
    private readonly StackPanel _procsPanel = new() { Spacing = 5 };
    private readonly StackPanel _alertsPanel = new() { Spacing = 8 };
    private readonly TextBlock _healthLine = new() { Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _tempsPanel = new() { Spacing = 7 };
    private readonly StackPanel _physPanel = new() { Spacing = 9 };
    private readonly Dictionary<string, TextBlock> _physTemp = new();
    private Telemetry? _telemetry;
    private Snapshot? _lastSnapshot;
    private HealthReport? _lastHealth;

    // --- estrutura / barras ---
    private readonly Grid _bodyGrid = new();
    private Control? _leftPanelHost;
    private Border? _topBarBorder;
    private Border? _statusBarBorder;
    private Border? _modesBorder;
    private Border? _rightCardBorder;
    private readonly Border _perfSep = new() { Height = 1, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Border _disksSep = new() { Height = 1, Margin = new Thickness(0, 2) };
    private readonly Border _readOnlyBanner = new() { IsVisible = false };
    private readonly Border _legacyBanner = new() { IsVisible = false };
    private bool _showLeftPanel = true;

    // --- cabecalho / status ---
    private readonly Border _healthPill = new() { CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly Ellipse _healthDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _healthPillText = new() { FontSize = 11.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _engineDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _engineText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Spinner _statusSpin = new() { Width = 13, Height = 13, Thickness = 2, IsVisible = false };
    private readonly ToggleButton _modeRapido = new() { Content = "Rápido", Classes = { "seg" }, FontSize = 12, Padding = new Thickness(11, 5) };
    private readonly ToggleButton _modeSeguro = new() { Content = "Seguro", Classes = { "seg" }, FontSize = 12, Padding = new Thickness(11, 5) };
    private readonly ToggleButton _modeCompleto = new() { Content = "Completo", Classes = { "seg" }, FontSize = 12, Padding = new Thickness(11, 5) };
    private readonly ToggleButton _tabChat = new() { Content = "Conversa", Classes = { "seg" }, FontSize = 12.5, Padding = new Thickness(13, 6) };
    private readonly ToggleButton _tabHist = new() { Content = "Histórico", Classes = { "seg" }, FontSize = 12.5, Padding = new Thickness(13, 6) };
    private Button? _panelToggleBtn;
    private Button? _themeBtn;
    private readonly Grid _overlay = new() { IsVisible = false };
    private readonly Grid _rootGrid = new();
    private string _engineLabel = "Iniciando…";
    private string _engineTone = "muted";

    public MainWindow()
    {
        ThemeManager.InitFromConfig();
        _showLeftPanel = Paths.LoadConfig().ShowLeftPanel;

        Title = "Gênio da Manutenção";
        Width = 1320; Height = 820; MinWidth = 1040; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://GenioManutencao/Assets/app.ico")));

        var root = _rootGrid;
        root.RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto");
        var top = BuildTopBar();
        var banners = BuildTopBanners();
        var body = BuildBody();
        var status = BuildStatusBar();
        Grid.SetRow(banners, 1);
        Grid.SetRow(body, 2);
        Grid.SetRow(status, 3);
        root.Children.Add(top);
        root.Children.Add(banners);
        root.Children.Add(body);
        root.Children.Add(status);

        var layers = new Grid();
        layers.Children.Add(root);
        layers.Children.Add(_overlay);
        Content = layers;

        SetupGlobalEscHandler();
        SetupVoiceTextSync();
        ApplyThemeVisuals();
        ThemeManager.ThemeChanged += _ => Dispatcher.UIThread.Post(ApplyThemeVisuals);

        Opened += async (_, _) => { SetupAttachments(); await InitAsync(); };
        Closing += OnClosing;
    }

    private void SetupGlobalEscHandler()
    {
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_overlay.IsVisible)
            {
                e.Handled = true;
                HideOverlay();
                return;
            }
            if (_dictation?.IsActive == true)
            {
                e.Handled = true;
                CancelVoiceImmediate();
                return;
            }
            if (_engine?.Busy == true || AppSession.Turn.Phase is TurnPhase.Running or TurnPhase.Draining || _subs.Any(s => !s.Done))
            {
                e.Handled = true;
                _ = StopNowAsync();
            }
        }, RoutingStrategies.Tunnel);
    }

    // ================= barra superior =================
    private Control BuildTopBar()
    {
        var m = AppSession.Machine;
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var logoHost = new Grid { Width = 36, Height = 36 };
        logoHost.Children.Add(new Logo());
        left.Children.Add(logoHost);
        left.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = "Gênio da Manutenção", FontSize = 15, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = $"{m.Hostname} · {m.MachineId}", Classes = { "muted", "mono" }, FontSize = 10.5 }
            }
        });

        // semaforo de saude clicavel
        _healthPill.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _healthDot, _healthPillText }
        };
        UpdateHealthPill(null);
        ToolTip.SetTip(_healthPill, "Estado geral de saúde deste PC. Clique para ver os erros e alertas.");
        _healthPill.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_healthPill).Properties.IsLeftButtonPressed) return;
            if (_lastHealth?.ErrorCount24h > 0) OpenErrorsDialog();
            else if (_lastHealth?.Alerts.Count > 0) ShowAlertDialog(_lastHealth.Alerts.OrderByDescending(a => a.Severity).First());
            else SetStatus("Nenhum alerta ou erro recente neste PC.");
        };

        // modos
        _modesBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _modeRapido, _modeSeguro, _modeCompleto } }
        };
        ToolTip.SetTip(_modeRapido, "Rápido: responde direto e usa o mínimo de comandos necessário.");
        ToolTip.SetTip(_modeSeguro, "Seguro: descreve e pede aprovação no botão Aplicar antes de alterar o PC.");
        ToolTip.SetTip(_modeCompleto, "Completo: autoriza investigação ampla (vários comandos de leitura).");
        _modeRapido.IsChecked = true;
        foreach (var b in new[] { _modeRapido, _modeSeguro, _modeCompleto })
            b.Click += (s, _) => OnModeClicked((ToggleButton)s!);

        var center = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _healthPill, _modesBorder }
        };

        // direita: estado do motor + toggle painel + tema + menu
        var engine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _engineDot, _engineText }
        };
        ToolTip.SetTip(engine, "Estado da conexão com o motor de IA.");
        SetEngineState("Iniciando…", Pal.Muted);

        _panelToggleBtn = new Button
        {
            Content = _showLeftPanel ? "Painel PC" : "Mostrar PC",
            Classes = { "ghost" },
            FontSize = 12,
            Padding = new Thickness(10, 5),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(_panelToggleBtn, "Mostrar ou ocultar o painel de telemetria à esquerda (modo foco).");
        _panelToggleBtn.Click += (_, _) => ToggleLeftPanel();

        _themeBtn = new Button
        {
            Content = ThemeManager.IsLight ? "Escuro" : "Claro",
            Classes = { "ghost" },
            FontSize = 12,
            Padding = new Thickness(10, 5),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(_themeBtn, "Alternar entre tema Claro e Escuro.");
        _themeBtn.Click += (_, _) => ThemeManager.Toggle();

        var menuBtn = BuildMainMenuButton();

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { engine, _panelToggleBtn, _themeBtn, menuBtn }
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(16, 10) };
        Grid.SetColumn(center, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(center);
        grid.Children.Add(right);

        _topBarBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        return _topBarBorder;
    }

    private Button BuildMainMenuButton()
    {
        var btn = new Button
        {
            Content = "Menu ☰",
            Classes = { "ghost" },
            FontSize = 12,
            Padding = new Thickness(10, 5),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(btn, "Conta, regras, exportação, limpeza de dados e ejeção segura.");

        var menu = new ContextMenu();
        var itemAcct = new MenuItem { Header = "Conta e segurança" };
        itemAcct.Click += (_, _) => ShowAccountDialog();
        var itemRules = new MenuItem { Header = "Regras do técnico" };
        itemRules.Click += (_, _) => ShowRulesDialog();
        var itemExport = new MenuItem { Header = "Exportar conversa (PDF)" };
        itemExport.Click += async (_, _) => await ExportChatAsync();
        var itemWipe = new MenuItem { Header = "Apagar dados deste PC" };
        itemWipe.Click += (_, _) => ConfirmWipePcData();
        var itemEject = new MenuItem { Header = "Encerrar e ejetar com segurança" };
        itemEject.Click += (_, _) => ConfirmSafeEject();

        menu.Items.Add(itemAcct);
        menu.Items.Add(itemRules);
        menu.Items.Add(itemExport);
        menu.Items.Add(new Separator());
        menu.Items.Add(itemWipe);
        menu.Items.Add(itemEject);

        btn.Click += (_, _) => menu.Open(btn);
        return btn;
    }

    private Control BuildTopBanners()
    {
        var host = new StackPanel { Spacing = 0 };

        // Read-only banner
        if (Paths.IsReadOnly)
        {
            string reason = string.IsNullOrWhiteSpace(Paths.ReadOnlyReason)
                ? "A pasta de dados não permite escrita neste momento. Alterações e gravações ficam bloqueadas."
                : Paths.ReadOnlyReason;
            _readOnlyBanner.Padding = new Thickness(16, 7);
            _readOnlyBanner.BorderThickness = new Thickness(0, 0, 0, 1);
            _readOnlyBanner.Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Somente leitura:", FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Pal.B(Pal.Warn), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = reason, FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            _readOnlyBanner.IsVisible = true;
            host.Children.Add(_readOnlyBanner);
        }

        // Legacy Dados cleanup banner
        if (Paths.LegacyDadosPendingCleanup)
        {
            var deleteBtn = new Button { Content = "Apagar pasta antiga Dados", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 3), MinHeight = 0 };
            deleteBtn.Click += (_, _) => ConfirmDeleteLegacyDados();
            var dismissBtn = new Button { Content = "Dispensar", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(8, 3), MinHeight = 0 };
            dismissBtn.Click += (_, _) => _legacyBanner.IsVisible = false;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(new TextBlock
            {
                Text = "Os dados não secretos foram migrados para a nova pasta data. Você pode apagar a pasta antiga Dados quando quiser.",
                FontSize = 12,
                Classes = { "muted" },
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            deleteBtn.Margin = new Thickness(10, 0, 6, 0);
            Grid.SetColumn(deleteBtn, 1);
            Grid.SetColumn(dismissBtn, 2);
            row.Children.Add(deleteBtn);
            row.Children.Add(dismissBtn);

            _legacyBanner.Padding = new Thickness(16, 6);
            _legacyBanner.BorderThickness = new Thickness(0, 0, 0, 1);
            _legacyBanner.Child = row;
            _legacyBanner.IsVisible = true;
            host.Children.Add(_legacyBanner);
        }

        return host;
    }

    private void ConfirmDeleteLegacyDados()
    {
        var card = DialogHeader("Apagar pasta antiga Dados?",
            "Os registros já foram copiados e verificados na pasta data. Apagar a pasta antiga Dados libera espaço e evita duplicidade.");
        card.Spacing = 12;
        var yes = new Button { Content = "Apagar pasta antiga", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) =>
        {
            HideOverlay();
            var (ok, error) = Paths.DeleteLegacyDados();
            if (ok)
            {
                _legacyBanner.IsVisible = false;
                SetStatus("Pasta antiga Dados removida com segurança.");
            }
            else
            {
                AddNotice("Não consegui apagar a pasta antiga", error ?? "Erro desconhecido.", true);
            }
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private void ConfirmWipePcData()
    {
        var m = AppSession.Machine;
        var card = DialogHeader("Apagar dados deste PC?",
            $"Remove histórico, conversas, anexos, logs e quarentena de {m.Hostname} ({m.MachineId}) desta pasta portátil. Esta ação não pode ser desfeita.");
        card.Spacing = 12;
        var yes = new Button { Content = "Apagar dados deste PC", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += async (_, _) =>
        {
            HideOverlay();
            if (Paths.IsReadOnly) { SetStatus("Modo somente leitura: não é possível apagar dados."); return; }
            try { if (_engine != null) await _engine.DisposeAsync(); } catch { }
            _engine = null;
            Paths.DeletePcData(m.MachineId);
            AppSession.Store = PcStore.Open(m);
            AppSession.Journal = new ActionJournal(m.MachineId);
            AppSession.Conversations = new ConversationStore();
            AppSession.Conversations.LoadOrMigrate(m.MachineId);
            ResetChatView();
            SetStatus("Dados deste PC foram apagados.");
            await StartEngineAsync();
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private void ConfirmSafeEject()
    {
        var card = DialogHeader("Encerrar e ejetar com segurança?",
            "Fecha o atendimento atual, limpa segredos da memória e temporários locais e libera a trava da pasta portátil para remoção segura.");
        card.Spacing = 12;
        var yes = new Button { Content = "Encerrar e preparar ejeção", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) =>
        {
            HideOverlay();
            var (ok, msg) = SafeEject.PrepareForEject(() => Cleanup(endEngagement: true));
            SetStatus(msg);
            if (ok)
            {
                _closeConfirmed = true;
                Close();
            }
            else
            {
                AddNotice("Aviso na ejeção segura", msg, true);
            }
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private void ToggleLeftPanel()
    {
        _showLeftPanel = !_showLeftPanel;
        ApplyLeftPanelState();
        try
        {
            var cfg = Paths.LoadConfig();
            Paths.SaveConfig(cfg with { ShowLeftPanel = _showLeftPanel });
        }
        catch (Exception ex) { Paths.Log("config painel: " + ex.Message); }
    }

    private void ApplyLeftPanelState()
    {
        if (_leftPanelHost != null) _leftPanelHost.IsVisible = _showLeftPanel;
        if (_bodyGrid.ColumnDefinitions.Count >= 2)
            _bodyGrid.ColumnDefinitions[0].Width = _showLeftPanel ? new GridLength(388) : new GridLength(0);
        if (_panelToggleBtn != null)
            _panelToggleBtn.Content = _showLeftPanel ? "Painel PC" : "Mostrar PC";
        if (_rightCardBorder != null)
            _rightCardBorder.Margin = _showLeftPanel ? new Thickness(6, 14, 16, 14) : new Thickness(16, 14, 16, 14);
    }

    private void UpdateHealthPill(HealthReport? h)
    {
        string label;
        Color dotColor;
        Color bgColor;
        Color borderColor;
        if (h == null)
        {
            label = "Verificando…";
            dotColor = Pal.Muted;
            bgColor = Pal.Elevated;
            borderColor = Pal.Border;
        }
        else if (h.Alerts.Any(a => a.Severity == Sev.Bad))
        {
            label = "Crítico";
            dotColor = Pal.Bad;
            bgColor = Pal.BadSoft;
            borderColor = Pal.Bad;
        }
        else if (h.Alerts.Any(a => a.Severity == Sev.Warn) || h.ErrorCount24h > 0)
        {
            label = "Atenção";
            dotColor = Pal.Warn;
            bgColor = Pal.WarnSoft;
            borderColor = Pal.Warn;
        }
        else
        {
            label = "Saudável";
            dotColor = Pal.Ok;
            bgColor = Pal.OkSoft;
            borderColor = Pal.Ok;
        }
        _healthDot.Fill = Pal.B(dotColor);
        _healthPillText.Text = label;
        _healthPillText.Foreground = Pal.B(dotColor);
        _healthPill.Background = Pal.B(bgColor);
        _healthPill.BorderBrush = Pal.B(borderColor);
        _healthPill.BorderThickness = new Thickness(1);
    }

    private void SetEngineState(string text, Color c)
    {
        _engineLabel = text;
        _engineTone = c == Pal.Ok ? "ok" : c == Pal.Gold ? "gold" : c == Pal.Warn ? "warn" : c == Pal.Bad ? "bad" : "muted";
        _engineDot.Fill = Pal.B(c);
        _engineText.Text = text;
        _engineText.Foreground = Pal.B(c == Pal.Muted ? Pal.Muted : c);
    }

    // ================= corpo (duas colunas preservadas: 388,*) =================
    private Control BuildBody()
    {
        _bodyGrid.ColumnDefinitions = new ColumnDefinitions(_showLeftPanel ? "388,*" : "0,*");
        _leftPanelHost = BuildLeftPanel();
        var right = BuildRightPanel();
        Grid.SetColumn(right, 1);
        _bodyGrid.Children.Add(_leftPanelHost);
        _bodyGrid.Children.Add(right);
        ApplyLeftPanelState();
        return _bodyGrid;
    }

    private Control BuildLeftPanel()
    {
        var m = AppSession.Machine;
        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(16, 14, 10, 14) };

        // 1. ESTE COMPUTADOR
        var pcCard = new StackPanel { Spacing = 3 };
        pcCard.Children.Add(Cap("ESTE COMPUTADOR"));
        pcCard.Children.Add(new TextBlock { Text = m.Os, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        pcCard.Children.Add(new TextBlock { Text = m.CpuLine.Length > 0 ? m.CpuLine : m.Cpu, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(new TextBlock { Text = m.RamLine.Length > 0 ? m.RamLine : $"{m.RamGb} RAM", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        if (m.BoardLine.Length > 0) pcCard.Children.Add(new TextBlock { Text = m.BoardLine, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        foreach (var gpu in m.Gpus) pcCard.Children.Add(new TextBlock { Text = gpu, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var adminRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        adminRow.Children.Add(_uptime);
        var adminTag = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1),
            Background = Pal.B(m.IsAdmin ? Pal.OkSoft : Pal.BadSoft),
            Child = new TextBlock { Text = m.IsAdmin ? "ADMIN" : "SEM ADMIN", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(m.IsAdmin ? Pal.Ok : Pal.Bad) }
        };
        adminRow.Children.Add(adminTag);
        pcCard.Children.Add(adminRow);
        stack.Children.Add(Card(pcCard));

        // 2. DESEMPENHO AO VIVO
        var perf = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
        perf.Children.Add(Centered(_cpuRing, 0, 0));
        perf.Children.Add(Centered(_ramRing, 1, 0));
        var cpuLbl = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = "Processador", FontWeight = FontWeight.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center }, _cpuSub } };
        var ramLbl = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = "Memória", FontWeight = FontWeight.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center }, _ramSub } };
        Grid.SetRow(cpuLbl, 1); Grid.SetColumn(cpuLbl, 0);
        Grid.SetRow(ramLbl, 1); Grid.SetColumn(ramLbl, 1);
        Grid.SetRow(_cpuSpark, 2); Grid.SetColumn(_cpuSpark, 0);
        Grid.SetRow(_ramSpark, 2); Grid.SetColumn(_ramSpark, 1);
        _cpuSpark.Margin = new Thickness(0, 8, 6, 0);
        _ramSpark.Margin = new Thickness(6, 8, 0, 0);
        perf.Children.Add(cpuLbl); perf.Children.Add(ramLbl);
        perf.Children.Add(_cpuSpark); perf.Children.Add(_ramSpark);

        var net = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 10, 0, 0) };
        var dn = new StackPanel { Children = { new TextBlock { Text = "↓ Download", Classes = { "muted" }, FontSize = 11 }, _netDown } };
        var up = new StackPanel { Children = { new TextBlock { Text = "↑ Upload", Classes = { "muted" }, FontSize = 11 }, _netUp } };
        Grid.SetColumn(up, 1);
        net.Children.Add(dn); net.Children.Add(up);

        var perfCard = new StackPanel { Spacing = 0, Children = { Cap("DESEMPENHO AO VIVO"), new Border { Height = 8 }, perf, _perfSep, net } };
        stack.Children.Add(Card(perfCard));

        // 3. TEMPERATURAS
        _tempsPanel.Children.Add(new TextBlock { Text = "Lendo sensores…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("TEMPERATURAS"), _tempsPanel } }));

        // 4. ATENCAO
        _alertsPanel.Children.Add(new TextBlock { Text = "Analisando a saúde do PC…", Classes = { "muted" }, FontSize = 12 });
        _healthLine.PointerPressed += (_, e) => { if (_lastHealth?.ErrorCount24h > 0 && e.GetCurrentPoint(_healthLine).Properties.IsLeftButtonPressed) OpenErrorsDialog(); };
        _healthLine.PointerEntered += (_, _) => { if (_lastHealth?.ErrorCount24h > 0) _healthLine.Foreground = Pal.B(Pal.Gold); };
        _healthLine.PointerExited += (_, _) => _healthLine.ClearValue(TextBlock.ForegroundProperty);
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("ATENÇÃO"), _alertsPanel, _healthLine } }));

        // 5. DISCOS
        _disksPanel.Children.Add(new TextBlock { Text = "Lendo discos…", Classes = { "muted" }, FontSize = 12 });
        _physPanel.Children.Add(new TextBlock { Text = "Lendo a saúde dos discos…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 10, Children = { Cap("DISCOS"), _physPanel, _disksSep, _disksPanel } }));

        // 6. MAIORES CONSUMIDORES
        _procsPanel.Children.Add(new TextBlock { Text = "Coletando…", Classes = { "muted" }, FontSize = 12 });
        var procHint = new TextBlock { Text = "Botão direito em um processo para encerrá-lo.", Classes = { "muted" }, FontSize = 10.5 };
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("MAIORES CONSUMIDORES"), _procsPanel, procHint } }));

        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static Control Centered(Control c, int col, int row)
    {
        c.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(c, col); Grid.SetRow(c, row);
        return c;
    }

    private static TextBlock Cap(string t) => new() { Text = t, Classes = { "h2" } };

    private static Border Card(Control child) => new() { Classes = { "card" }, Child = child };

    // ================= barra de status =================
    private Control BuildStatusBar()
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _statusSpin, _statusText } };
        SetStatus("Pronto.");
        var right = new TextBlock
        {
            Text = $"v{AppInfo.Version} · Dados em {Paths.Data}",
            Classes = { "muted", "mono" },
            FontSize = 10.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 520
        };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 6) };
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        _statusBarBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
        return _statusBarBorder;
    }

    private void ApplyThemeVisuals()
    {
        Pal.SyncBrushes();
        Background = Pal.B(Pal.Bg);
        _overlay.Background = Pal.B(Pal.OverlayBg);

        if (_topBarBorder != null) { _topBarBorder.Background = Pal.B(Pal.TopBarBg); _topBarBorder.BorderBrush = Pal.B(Pal.Hairline); }
        if (_statusBarBorder != null) { _statusBarBorder.Background = Pal.B(Pal.TopBarBg); _statusBarBorder.BorderBrush = Pal.B(Pal.Hairline); }
        if (_modesBorder != null) { _modesBorder.Background = Pal.B(Pal.InputBg); _modesBorder.BorderBrush = Pal.B(Pal.Border); }
        _perfSep.Background = Pal.B(Pal.Hairline);
        _disksSep.Background = Pal.B(Pal.Hairline);
        _readOnlyBanner.Background = Pal.B(Pal.WarnSoft);
        _readOnlyBanner.BorderBrush = Pal.B(Pal.Warn);
        _legacyBanner.Background = Pal.B(Pal.Elevated);
        _legacyBanner.BorderBrush = Pal.B(Pal.Border);

        if (_themeBtn != null) _themeBtn.Content = ThemeManager.IsLight ? "Escuro" : "Claro";

        _cpuSpark.Stroke = Pal.Teal;
        _ramSpark.Stroke = Pal.Gold;
        _cpuRing.InvalidateVisual();
        _ramRing.InvalidateVisual();
        _cpuSpark.InvalidateVisual();
        _ramSpark.InvalidateVisual();

        UpdateHealthPill(_lastHealth);
        var engCol = _engineTone switch { "ok" => Pal.Ok, "gold" => Pal.Gold, "warn" => Pal.Warn, "bad" => Pal.Bad, _ => Pal.Muted };
        SetEngineState(_engineLabel, engCol);

        RefreshComposerVisuals();
        RefreshMicVisuals();
        if (_lastSnapshot != null) ApplySnapshot(_lastSnapshot);
        if (_lastHealth != null) ApplyHealth(_lastHealth);
        foreach (var v in this.GetVisualDescendants())
        {
            if (v is Sparkline or RingGauge or Spinner or Logo)
                v.InvalidateVisual();
        }
        InvalidateVisual();
    }

    private void SetStatus(string text, bool busy = false) => Dispatcher.UIThread.Post(() =>
    {
        _statusText.Text = text;
        _statusSpin.IsVisible = busy;
    });

    // ================= telemetria na UI =================
    private void StartTelemetry()
    {
        _telemetry = new Telemetry();
        _telemetry.Sampled += s => Dispatcher.UIThread.Post(() => ApplySnapshot(s));
        _telemetry.HealthUpdated += h => Dispatcher.UIThread.Post(() => ApplyHealth(h));
        _telemetry.Start();
    }

    private void ApplySnapshot(Snapshot s)
    {
        _lastSnapshot = s;
        _cpuRing.Set(s.Cpu, $"{s.Cpu:0}%");
        _ramRing.Set(s.MemPct, $"{s.MemPct:0}%");
        _cpuSpark.Push(s.Cpu);
        _ramSpark.Push(s.MemPct);
        _cpuSpark.Stroke = Pal.Teal;
        _ramSpark.Stroke = Pal.Gold;
        _cpuSub.Text = $"{Environment.ProcessorCount} threads";
        _ramSub.Text = $"{Fmt.Gb(s.MemUsedGb)} / {Fmt.Gb(s.MemTotalGb)}";
        _netDown.Text = Rate(s.NetDownKBs);
        _netUp.Text = Rate(s.NetUpKBs);
        _uptime.Text = "Ligado há " + (s.Uptime.TotalDays >= 1 ? $"{(int)s.Uptime.TotalDays} d {s.Uptime.Hours} h" : $"{s.Uptime.Hours} h {s.Uptime.Minutes} min");

        if (_disksPanel.Children.Count != s.Disks.Count || _disksPanel.Children.OfType<TextBlock>().Any())
            RebuildDisks(s.Disks);
        for (int i = 0; i < s.Disks.Count && i < _disksPanel.Children.Count; i++)
        {
            if (_disksPanel.Children[i] is not StackPanel sp) continue;
            var d = s.Disks[i];
            ((TextBlock)((Grid)sp.Children[0]).Children[1]).Text = $"{Fmt.Gb(d.FreeGb)} livres de {Fmt.Gb(d.TotalGb)}";
            var bar = (ProgressBar)sp.Children[1];
            bar.Value = d.UsedPct;
            bar.Foreground = Pal.B(Pal.ForPct(d.UsedPct));
        }

        ApplyTemps(s);

        if (_procFreeze) return;
        _procsPanel.Children.Clear();
        foreach (var p in s.Procs)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,56,76"), Background = Brushes.Transparent };
            row.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });
            var c = new TextBlock { Text = $"{p.CpuPct:0.#}%", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(p.CpuPct > 25 ? Pal.Warn : Pal.Text) };
            var mm = new TextBlock { Text = Fmt.Mb(p.MemMb), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(Pal.Muted) };
            Grid.SetColumn(c, 1); Grid.SetColumn(mm, 2);
            row.Children.Add(c); row.Children.Add(mm);
            AttachProcMenu(row, p);
            _procsPanel.Children.Add(row);
        }
    }

    private static IBrush TempBrush(double c, double warn, double bad) => Pal.B(c >= bad ? Pal.Bad : c >= warn ? Pal.Warn : Pal.Teal);

    private static Control TempRow(string label, string value, IBrush? color = null, string? tip = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var l = new TextBlock { Text = label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var v = new TextBlock { Text = value, FontSize = 12, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Foreground = color ?? Pal.B(Pal.Muted) };
        Grid.SetColumn(v, 1); g.Children.Add(l); g.Children.Add(v);
        if (tip != null) ToolTip.SetTip(g, tip);
        return g;
    }

    private static Control TempBadgeRow(string label, string badgeText, Color badgeColor, string? tip = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var l = new TextBlock { Text = label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1),
            Background = Pal.B(Pal.Elevated),
            BorderBrush = Pal.B(Pal.Border),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = badgeText, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(badgeColor) }
        };
        Grid.SetColumn(badge, 1);
        g.Children.Add(l); g.Children.Add(badge);
        if (tip != null) ToolTip.SetTip(g, tip);
        return g;
    }

    private void ApplyTemps(Snapshot s)
    {
        _tempsPanel.Children.Clear();
        bool isAdmin = AppSession.Machine.IsAdmin;
        if (!s.SensorsOpened)
        {
            if (!isAdmin)
                _tempsPanel.Children.Add(TempBadgeRow("Sensores de temperatura", "requer permissão", Pal.Warn, "Execute como Administrador para acessar os sensores."));
            else
                _tempsPanel.Children.Add(new TextBlock { Text = "Não consegui abrir o leitor de sensores neste PC.", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            AddSensorInstallButton();
            return;
        }
        const string driverTip = "Ler esta temperatura exige o driver de sensores PawnIO (ou privilégio de Administrador).";

        var cpu = s.Temps.FirstOrDefault(t => t.Group == "CPU");
        if (cpu != null) _tempsPanel.Children.Add(TempRow("Processador", Fmt.Temp(cpu.Value), TempBrush(cpu.Value, 75, 90)));
        else if (_lastHealth?.TempC is double z) _tempsPanel.Children.Add(TempRow("Processador (zona ACPI)", Fmt.Temp(z), TempBrush(z, 75, 90)));
        else if (s.CpuTempUnavailable)
        {
            if (!isAdmin) _tempsPanel.Children.Add(TempBadgeRow("Processador", "requer permissão", Pal.Warn, driverTip));
            else _tempsPanel.Children.Add(TempRow("Processador", "indisponível", null, driverTip));
        }

        foreach (var g in s.Temps.Where(t => t.Group == "GPU"))
        {
            string label = g.Name == "Hot spot" ? "   hot spot" : "Placa de vídeo";
            _tempsPanel.Children.Add(TempRow(label, Fmt.Temp(g.Value), TempBrush(g.Value, 80, 90), g.Name == "Hot spot" ? null : g.Name));
        }

        var board = s.Temps.Where(t => t.Group == "Placa-mãe").ToList();
        foreach (var b in board)
            _tempsPanel.Children.Add(TempRow(b.Name, Fmt.Temp(b.Value), TempBrush(b.Value, 70, 85)));
        if (board.Count == 0 && s.BoardTempUnavailable)
        {
            if (!isAdmin) _tempsPanel.Children.Add(TempBadgeRow("Placa-mãe e VRM", "requer permissão", Pal.Warn, driverTip));
            else _tempsPanel.Children.Add(TempRow("Placa-mãe e VRM", "indisponível", null, driverTip));
        }

        if (_tempsPanel.Children.Count == 0)
            _tempsPanel.Children.Add(new TextBlock { Text = "Nenhum sensor de temperatura legível.", Classes = { "muted" }, FontSize = 12 });
        if (s.CpuTempUnavailable || s.BoardTempUnavailable) AddSensorInstallButton();

        foreach (var d in s.Temps.Where(t => t.Group == "Disco"))
        {
            var key = _physTemp.Keys.FirstOrDefault(k => SameDisk(k, d.Name));
            if (key == null) continue;
            bool hd = key.StartsWith("HD|");
            _physTemp[key].Text = Fmt.Temp(d.Value);
            _physTemp[key].Foreground = TempBrush(d.Value, hd ? 45 : 60, hd ? 55 : 70);
        }
    }

    private static string NormDisk(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    private static bool SameDisk(string physKey, string sensorName)
    {
        string a = NormDisk(physKey[(physKey.IndexOf('|') + 1)..]), b = NormDisk(sensorName);
        return a.Length > 3 && b.Length > 3 && (a.Contains(b) || b.Contains(a));
    }

    private void RebuildDisks(List<DiskVm> disks)
    {
        _disksPanel.Children.Clear();
        foreach (var d in disks)
        {
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            head.Children.Add(new TextBlock { Text = d.Name + (string.IsNullOrWhiteSpace(d.Label) ? "" : $" {d.Label}"), FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
            var free = new TextBlock { Classes = { "muted" }, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(free, 1); head.Children.Add(free);
            _disksPanel.Children.Add(new StackPanel { Spacing = 5, Children = { head, new ProgressBar { Minimum = 0, Maximum = 100 } } });
        }
        if (disks.Count == 0) _disksPanel.Children.Add(new TextBlock { Text = "Nenhum disco fixo encontrado.", Classes = { "muted" }, FontSize = 12 });
    }

    private void ApplyHealth(HealthReport h)
    {
        _lastHealth = h;
        UpdateHealthPill(h);
        _alertsPanel.Children.Clear();
        if (h.Alerts.Count == 0)
            _alertsPanel.Children.Add(AlertRow(Sev.Info, "Nenhum alerta", "Sem pendências críticas detectadas agora.", ok: true));
        foreach (var a in h.Alerts.OrderByDescending(a => a.Severity))
        {
            var alert = a;
            _alertsPanel.Children.Add(AlertRow(a.Severity, a.Title, a.Detail, false, () => ShowAlertDialog(alert)));
        }
        _healthLine.Text = h.ErrorCount24h > 0 ? $"Erros nas últimas 24 h: {h.ErrorCount24h}  ·  ver detalhes ›" : "Nenhum erro nas últimas 24 h.";
        _healthLine.Cursor = h.ErrorCount24h > 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        ToolTip.SetTip(_healthLine, h.ErrorCount24h > 0 ? "Ver os erros e analisar com a IA" : null);
        RebuildPhys(h.PhysDisks);
    }

    private void RebuildPhys(List<PhysDisk> disks)
    {
        _physPanel.Children.Clear();
        _physTemp.Clear();
        if (disks.Count == 0)
        {
            _physPanel.Children.Add(new TextBlock { Text = "Saúde dos discos indisponível.", Classes = { "muted" }, FontSize = 12 });
            return;
        }
        foreach (var d in disks.OrderBy(d => d.Name))
        {
            var color = d.HealthCode switch { 0 => Pal.Ok, 1 => Pal.Warn, 2 => Pal.Bad, _ => Pal.Muted };
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Pal.B(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            var name = new TextBlock { Text = d.Name, FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock { Text = $"{d.Media} · {Fmt.Gb(d.SizeGb)} · {d.Health}", Classes = { "muted" }, FontSize = 11 };
            var texts = new StackPanel { Spacing = 1, Children = { name, sub } };
            var temp = new TextBlock { Text = "", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            _physTemp[$"{d.Media}|{d.Name}"] = temp;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(texts, 1); Grid.SetColumn(temp, 2);
            row.Children.Add(dot); row.Children.Add(texts); row.Children.Add(temp);
            _physPanel.Children.Add(row);
        }
    }

    private static Control AlertRow(Sev sev, string title, string detail, bool ok = false, Action? onClick = null)
    {
        var c = ok ? Pal.Ok : sev switch { Sev.Bad => Pal.Bad, Sev.Warn => Pal.Warn, _ => Pal.Teal };
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = Pal.B(c) };
        var texts = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = detail, Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
            }
        };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        texts.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(texts, 1);
        g.Children.Add(bar); g.Children.Add(texts);
        if (onClick == null || ok) return g;

        var arrow = new TextBlock { Text = "›", FontSize = 18, Foreground = Pal.B(Pal.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        Grid.SetColumn(arrow, 2); g.Children.Add(arrow);
        var box = new Border { Child = g, CornerRadius = new CornerRadius(7), Padding = new Thickness(5, 4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, "Ver detalhes e analisar com a IA");
        box.PointerEntered += (_, _) => box.Background = Pal.B(Pal.Elevated);
        box.PointerExited += (_, _) => box.Background = Brushes.Transparent;
        box.PointerPressed += (_, e) => { if (e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) onClick(); };
        return box;
    }

    private static string Rate(double kbs) => kbs >= 1024 ? $"{kbs / 1024:0.0} MB/s" : $"{kbs:0} KB/s";
}
