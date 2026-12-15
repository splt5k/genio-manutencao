using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

public sealed partial class MainWindow : Window
{
    // --- painel ao vivo ---
    private readonly RingGauge _cpuRing = new() { Width = 92, Height = 92 };
    private readonly RingGauge _ramRing = new() { Width = 92, Height = 92 };
    private readonly Sparkline _cpuSpark = new() { Height = 46, Stroke = Pal.Teal };
    private readonly Sparkline _ramSpark = new() { Height = 46, Stroke = Pal.Gold };
    private readonly TextBlock _cpuSub = new() { Classes = { "muted" }, FontSize = 11, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _ramSub = new() { Classes = { "muted" }, FontSize = 11, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _netDown = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _netUp = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _uptime = new() { Classes = { "muted" }, FontSize = 11 };
    private readonly StackPanel _disksPanel = new() { Spacing = 10 };
    private readonly StackPanel _procsPanel = new() { Spacing = 5 };
    private readonly StackPanel _alertsPanel = new() { Spacing = 8 };
    private readonly TextBlock _healthLine = new() { Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _tempsPanel = new() { Spacing = 7 };
    private readonly StackPanel _physPanel = new() { Spacing = 9 };
    private readonly Dictionary<string, TextBlock> _physTemp = new();
    private Telemetry? _telemetry;

    // --- cabeçalho / status ---
    private readonly Border _adminBadge = new();
    private readonly Ellipse _engineDot = new() { Width = 9, Height = 9 };
    private readonly TextBlock _engineText = new() { FontSize = 12 };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Spinner _statusSpin = new() { Width = 14, Height = 14, Thickness = 2, IsVisible = false };
    private readonly ToggleButton _modeRapido = new() { Content = "Rápido", Classes = { "seg" } };
    private readonly ToggleButton _modeSeguro = new() { Content = "Seguro", Classes = { "seg" } };
    private readonly ToggleButton _modeCompleto = new() { Content = "Completo", Classes = { "seg" } };
    private readonly ToggleButton _tabChat = new() { Content = "Conversa", Classes = { "seg" } };
    private readonly ToggleButton _tabHist = new() { Content = "Histórico deste PC", Classes = { "seg" } };
    private readonly Grid _overlay = new() { IsVisible = false, Background = Pal.B("#CC070A0F") };
    private readonly Grid _rootGrid = new();

    public MainWindow()
    {
        Title = "Gênio da Manutenção";
        Width = 1260; Height = 800; MinWidth = 1040; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Pal.B(Pal.Bg);
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://GenioManutencao/Assets/app.ico")));

        var root = _rootGrid;
        root.RowDefinitions = new RowDefinitions("Auto,*,Auto");
        var top = BuildTopBar();
        var body = BuildBody();
        var status = BuildStatusBar();
        Grid.SetRow(body, 1); Grid.SetRow(status, 2);
        root.Children.Add(top); root.Children.Add(body); root.Children.Add(status);

        var layers = new Grid();
        layers.Children.Add(root);
        layers.Children.Add(_overlay);
        Content = layers;

        Opened += async (_, _) => { SetupAttachments(); await InitAsync(); };
        Closing += OnClosing;
    }

    // ================= barra superior =================
    private Control BuildTopBar()
    {
        var m = AppSession.Machine;
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var logoHost = new Grid { Width = 40, Height = 40 }; logoHost.Children.Add(new Logo());
        left.Children.Add(logoHost);
        left.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Gênio da Manutenção", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = $"{m.Hostname} · {m.MachineId}", Classes = { "muted", "mono" }, FontSize = 11 }
            }
        });

        // modos
        var modes = new Border
        {
            Background = Pal.B("#10151D"), BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(3),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _modeRapido, _modeSeguro, _modeCompleto } }
        };
        ToolTip.SetTip(_modeRapido, "Rápido: responde direto e usa o mínimo de comandos. Executa o que você pedir sem pedir confirmação extra.");
        ToolTip.SetTip(_modeSeguro, "Seguro: a IA descreve e espera o seu \"pode\" no chat antes de qualquer alteração (confirmação pela conversa; leituras seguem livres).");
        ToolTip.SetTip(_modeCompleto, "Completo: autoriza investigação ampla (vários comandos de leitura) quando você pedir um diagnóstico.");
        _modeRapido.IsChecked = true;
        foreach (var b in new[] { _modeRapido, _modeSeguro, _modeCompleto })
            b.Click += (s, _) => OnModeClicked((ToggleButton)s!);

        _adminBadge.CornerRadius = new CornerRadius(7); _adminBadge.VerticalAlignment = VerticalAlignment.Center;
        _adminBadge.Padding = new Thickness(9, 3);
        var adminText = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _adminBadge.Child = adminText;
        if (m.IsAdmin) { adminText.Text = "ADMIN"; adminText.Foreground = Pal.B(Pal.Ok); _adminBadge.Background = Pal.B("#12281C"); ToolTip.SetTip(_adminBadge, "Executando como Administrador: o Gênio e a IA podem reparar o sistema (serviços, drivers, registro, instalação de programas)."); }
        else { adminText.Text = "SEM ADMIN"; adminText.Foreground = Pal.B(Pal.Bad); _adminBadge.Background = Pal.B("#2D1517"); ToolTip.SetTip(_adminBadge, "Abra o Gênio como Administrador para reparar o sistema."); }

        var engine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { _engineDot, _engineText } };
        ToolTip.SetTip(engine, "Estado da IA: \"IA pronta\" = motor conectado e esperando o seu pedido.");
        SetEngineState("Iniciando…", Pal.Muted);

        var acct = new Button { Content = "Conta", Classes = { "ghost" } };
        acct.Click += (_, _) => ShowAccountDialog();
        var rulesBtn = new Button { Content = "Regras", Classes = { "ghost" } };
        ToolTip.SetTip(rulesBtn, "Regras do técnico: o que a IA aprendeu e deve sempre seguir");
        rulesBtn.Click += (_, _) => ShowRulesDialog();
        var newAtt = new Button { Content = "Encerrar atendimento", Classes = { "ghost" } };
        ToolTip.SetTip(newAtt, "Conclui este atendimento (fica no histórico, pode ser reaberto) e abre um novo do zero");
        newAtt.Click += (_, _) => ConfirmNewEngagement();

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { engine, _adminBadge, acct, rulesBtn, newAtt } };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(18, 12) };
        Grid.SetColumn(modes, 1); Grid.SetColumn(right, 2);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(left); grid.Children.Add(modes); grid.Children.Add(right);
        return new Border { Background = Pal.B("#0F141C"), BorderBrush = Pal.B("#1C2432"), BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }

    private void SetEngineState(string text, Color c)
    {
        _engineDot.Fill = Pal.B(c);
        _engineText.Text = text;
        _engineText.Foreground = Pal.B(c == Pal.Muted ? Color.Parse("#B8C2D4") : c);
    }

    // ================= corpo =================
    private Control BuildBody()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("388,*"), Margin = new Thickness(0) };
        var left = BuildLeftPanel();
        var right = BuildRightPanel();
        Grid.SetColumn(right, 1);
        grid.Children.Add(left); grid.Children.Add(right);
        return grid;
    }

    private Control BuildLeftPanel()
    {
        var m = AppSession.Machine;
        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(16, 16, 10, 16) };

        // PC
        var pcCard = new StackPanel { Spacing = 3 };
        pcCard.Children.Add(Cap("ESTE COMPUTADOR"));
        pcCard.Children.Add(new TextBlock { Text = m.Os, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(new TextBlock { Text = m.CpuLine.Length > 0 ? m.CpuLine : m.Cpu, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(new TextBlock { Text = m.RamLine.Length > 0 ? m.RamLine : $"{m.RamGb} RAM", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        if (m.BoardLine.Length > 0) pcCard.Children.Add(new TextBlock { Text = m.BoardLine, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        foreach (var gpu in m.Gpus) pcCard.Children.Add(new TextBlock { Text = gpu, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(_uptime);
        stack.Children.Add(Card(pcCard));

        // Desempenho
        var perf = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
        perf.Children.Add(Centered(_cpuRing, 0, 0));
        perf.Children.Add(Centered(_ramRing, 1, 0));
        var cpuLbl = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = "Processador", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, _cpuSub } };
        var ramLbl = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = "Memória", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, _ramSub } };
        Grid.SetRow(cpuLbl, 1); Grid.SetColumn(cpuLbl, 0); Grid.SetRow(ramLbl, 1); Grid.SetColumn(ramLbl, 1);
        Grid.SetRow(_cpuSpark, 2); Grid.SetColumn(_cpuSpark, 0); Grid.SetRow(_ramSpark, 2); Grid.SetColumn(_ramSpark, 1);
        _cpuSpark.Margin = new Thickness(0, 8, 6, 0); _ramSpark.Margin = new Thickness(6, 8, 0, 0);
        perf.Children.Add(cpuLbl); perf.Children.Add(ramLbl); perf.Children.Add(_cpuSpark); perf.Children.Add(_ramSpark);

        var net = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 12, 0, 0) };
        var dn = new StackPanel { Children = { new TextBlock { Text = "↓ Download", Classes = { "muted" }, FontSize = 11 }, _netDown } };
        var up = new StackPanel { Children = { new TextBlock { Text = "↑ Upload", Classes = { "muted" }, FontSize = 11 }, _netUp } };
        Grid.SetColumn(up, 1); net.Children.Add(dn); net.Children.Add(up);

        var perfCard = new StackPanel { Spacing = 0, Children = { Cap("DESEMPENHO AO VIVO"), new Border { Height = 8 }, perf, new Border { Height = 1, Background = Pal.B("#1E2636"), Margin = new Thickness(0, 12, 0, 0) }, net } };
        stack.Children.Add(Card(perfCard));

        // Temperaturas
        _tempsPanel.Children.Add(new TextBlock { Text = "Lendo sensores…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("TEMPERATURAS"), _tempsPanel } }));

        // Atenção
        _alertsPanel.Children.Add(new TextBlock { Text = "Analisando a saúde do PC…", Classes = { "muted" }, FontSize = 12 });
        _healthLine.PointerPressed += (_, e) => { if (_lastHealth?.ErrorCount24h > 0 && e.GetCurrentPoint(_healthLine).Properties.IsLeftButtonPressed) OpenErrorsDialog(); };
        _healthLine.PointerEntered += (_, _) => { if (_lastHealth?.ErrorCount24h > 0) _healthLine.Foreground = Pal.B(Pal.Gold); };
        _healthLine.PointerExited += (_, _) => _healthLine.ClearValue(TextBlock.ForegroundProperty);
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("ATENÇÃO"), _alertsPanel, _healthLine } }));

        // Discos
        _disksPanel.Children.Add(new TextBlock { Text = "Lendo discos…", Classes = { "muted" }, FontSize = 12 });
        _physPanel.Children.Add(new TextBlock { Text = "Lendo a saúde dos discos…", Classes = { "muted" }, FontSize = 12 });
        var sepDisks = new Border { Height = 1, Background = Pal.B("#1E2636"), Margin = new Thickness(0, 2) };
        stack.Children.Add(Card(new StackPanel { Spacing = 10, Children = { Cap("DISCOS"), _physPanel, sepDisks, _disksPanel } }));

        // Processos
        _procsPanel.Children.Add(new TextBlock { Text = "Coletando…", Classes = { "muted" }, FontSize = 12 });
        var procHint = new TextBlock { Text = "Botão direito em um processo para encerrá-lo.", Classes = { "muted" }, FontSize = 10.5 };
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("MAIORES CONSUMIDORES"), _procsPanel, procHint } }));

        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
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
        var right = new TextBlock { Text = $"v2.0 · Dados em {Paths.Dados}", Classes = { "muted", "mono" }, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(18, 6) };
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        return new Border { Background = Pal.B("#0F141C"), BorderBrush = Pal.B("#1C2432"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
    }

    /// <summary>Feedback para toda ação: sempre diz o que está acontecendo.</summary>
    private void SetStatus(string text, bool busy = false) => Dispatcher.UIThread.Post(() =>
    {
        _statusText.Text = text; _statusSpin.IsVisible = busy;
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
        _cpuRing.Set(s.Cpu, $"{s.Cpu:0}%");
        _ramRing.Set(s.MemPct, $"{s.MemPct:0}%");
        _cpuSpark.Push(s.Cpu); _ramSpark.Push(s.MemPct);
        _ramSpark.Stroke = Pal.Gold;
        _cpuSub.Text = $"{Environment.ProcessorCount} threads";
        _ramSub.Text = $"{Fmt.Gb(s.MemUsedGb)} / {Fmt.Gb(s.MemTotalGb)}";
        _netDown.Text = Rate(s.NetDownKBs); _netUp.Text = Rate(s.NetUpKBs);
        _uptime.Text = "Ligado há " + (s.Uptime.TotalDays >= 1 ? $"{(int)s.Uptime.TotalDays} d {s.Uptime.Hours} h" : $"{s.Uptime.Hours} h {s.Uptime.Minutes} min");

        // discos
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

        // processos (a lista é recriada a cada amostra; congela enquanto o menu ou a confirmação estão abertos)
        if (_procFreeze) return;
        _procsPanel.Children.Clear();
        foreach (var p in s.Procs)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,56,76"), Background = Brushes.Transparent };
            row.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });
            var c = new TextBlock { Text = $"{p.CpuPct:0.#}%", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(p.CpuPct > 25 ? Pal.Warn : Color.Parse("#B8C2D4")) };
            var mm = new TextBlock { Text = Fmt.Mb(p.MemMb), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(Pal.Muted) };
            Grid.SetColumn(c, 1); Grid.SetColumn(mm, 2);
            row.Children.Add(c); row.Children.Add(mm);
            AttachProcMenu(row, p);
            _procsPanel.Children.Add(row);
        }
    }

    // ---------- temperaturas ----------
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

    private void ApplyTemps(Snapshot s)
    {
        _tempsPanel.Children.Clear();
        if (!s.SensorsOpened)
        {
            _tempsPanel.Children.Add(new TextBlock { Text = "Não consegui abrir o leitor de sensores neste PC.", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            AddSensorInstallButton();
            return;
        }
        const string driverTip = "Ler esta temperatura exige o driver de sensores PawnIO, que ainda não está instalado neste PC. Use o botão “Instalar leitor de sensores” logo abaixo.";

        var cpu = s.Temps.FirstOrDefault(t => t.Group == "CPU");
        if (cpu != null) _tempsPanel.Children.Add(TempRow("Processador", Fmt.Temp(cpu.Value), TempBrush(cpu.Value, 75, 90)));
        else if (_lastHealth?.TempC is double z) _tempsPanel.Children.Add(TempRow("Processador (zona ACPI)", Fmt.Temp(z), TempBrush(z, 75, 90)));
        else if (s.CpuTempUnavailable) _tempsPanel.Children.Add(TempRow("Processador", "indisponível", null, driverTip));

        foreach (var g in s.Temps.Where(t => t.Group == "GPU"))
        {
            string label = g.Name == "Hot spot" ? "   hot spot" : "Placa de vídeo";
            _tempsPanel.Children.Add(TempRow(label, Fmt.Temp(g.Value), TempBrush(g.Value, 80, 90), g.Name == "Hot spot" ? null : g.Name));
        }

        var board = s.Temps.Where(t => t.Group == "Placa-mãe").ToList();
        foreach (var b in board)
            _tempsPanel.Children.Add(TempRow(b.Name, Fmt.Temp(b.Value), TempBrush(b.Value, 70, 85)));
        if (board.Count == 0 && s.BoardTempUnavailable)
            _tempsPanel.Children.Add(TempRow("Placa-mãe e VRM", "indisponível", null, driverTip));

        if (_tempsPanel.Children.Count == 0)
            _tempsPanel.Children.Add(new TextBlock { Text = "Nenhum sensor de temperatura legível.", Classes = { "muted" }, FontSize = 12 });
        if (s.CpuTempUnavailable || s.BoardTempUnavailable) AddSensorInstallButton();

        // temperatura de cada disco, na linha do disco físico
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
            head.Children.Add(new TextBlock { Text = d.Name + (string.IsNullOrWhiteSpace(d.Label) ? "" : $" {d.Label}"), FontWeight = FontWeight.SemiBold });
            var free = new TextBlock { Classes = { "muted" }, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(free, 1); head.Children.Add(free);
            _disksPanel.Children.Add(new StackPanel { Spacing = 5, Children = { head, new ProgressBar { Minimum = 0, Maximum = 100 } } });
        }
        if (disks.Count == 0) _disksPanel.Children.Add(new TextBlock { Text = "Nenhum disco fixo encontrado.", Classes = { "muted" } });
    }

    private void ApplyHealth(HealthReport h)
    {
        _alertsPanel.Children.Clear();
        if (h.Alerts.Count == 0)
            _alertsPanel.Children.Add(AlertRow(Sev.Info, "Nenhum alerta", "Sem pendências críticas detectadas agora.", ok: true));
        foreach (var a in h.Alerts.OrderByDescending(a => a.Severity))
        {
            var alert = a;
            _alertsPanel.Children.Add(AlertRow(a.Severity, a.Title, a.Detail, false, () => ShowAlertDialog(alert)));
        }
        _healthLine.Text = h.ErrorCount24h > 0 ? $"Erros nas últimas 24 h: {h.ErrorCount24h}  ·  ver detalhes ›" : "Nenhum erro nas últimas 24 h.";
        _healthLine.Cursor = h.ErrorCount24h > 0 ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
        ToolTip.SetTip(_healthLine, h.ErrorCount24h > 0 ? "Ver os erros e analisar com a IA" : null);
        _lastHealth = h;
        RebuildPhys(h.PhysDisks);
    }

    /// <summary>Um disco físico por linha: saúde, modelo, tipo, tamanho e (quando lida) a temperatura.</summary>
    private void RebuildPhys(List<PhysDisk> disks)
    {
        _physPanel.Children.Clear(); _physTemp.Clear();
        if (disks.Count == 0)
        {
            _physPanel.Children.Add(new TextBlock { Text = "Saúde dos discos indisponível.", Classes = { "muted" }, FontSize = 12 });
            return;
        }
        foreach (var d in disks.OrderBy(d => d.Name))
        {
            var color = d.HealthCode switch { 0 => Pal.Ok, 1 => Pal.Warn, 2 => Pal.Bad, _ => Pal.Muted };
            var dot = new Ellipse { Width = 9, Height = 9, Fill = Pal.B(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            var name = new TextBlock { Text = d.Name, FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock { Text = $"{d.Media} · {Fmt.Gb(d.SizeGb)} · {d.Health}", Classes = { "muted" }, FontSize = 11 };
            var texts = new StackPanel { Spacing = 1, Children = { name, sub } };
            var temp = new TextBlock { Text = "", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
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
        var texts = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = detail, Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap } } };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        texts.Margin = new Thickness(10, 0, 0, 0); Grid.SetColumn(texts, 1);
        g.Children.Add(bar); g.Children.Add(texts);
        if (onClick == null || ok) return g;

        var arrow = new TextBlock { Text = "›", FontSize = 18, Foreground = Pal.B(Pal.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        Grid.SetColumn(arrow, 2); g.Children.Add(arrow);
        var box = new Border { Child = g, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 3), Background = Brushes.Transparent, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        ToolTip.SetTip(box, "Ver detalhes e analisar com a IA");
        box.PointerEntered += (_, _) => box.Background = Pal.B("#1A2231");
        box.PointerExited += (_, _) => box.Background = Brushes.Transparent;
        box.PointerPressed += (_, e) => { if (e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) onClick(); };
        return box;
    }

    private HealthReport? _lastHealth;

    private static string Rate(double kbs) => kbs >= 1024 ? $"{kbs / 1024:0.0} MB/s" : $"{kbs:0} KB/s";
}
