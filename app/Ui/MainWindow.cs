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

        Opened += async (_, _) => await InitAsync();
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

        _adminBadge.CornerRadius = new CornerRadius(7);
        _adminBadge.Padding = new Thickness(9, 3);
        var adminText = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold };
        _adminBadge.Child = adminText;
        if (m.IsAdmin) { adminText.Text = "ADMIN"; adminText.Foreground = Pal.B(Pal.Ok); _adminBadge.Background = Pal.B("#12281C"); }
        else { adminText.Text = "SEM ADMIN"; adminText.Foreground = Pal.B(Pal.Bad); _adminBadge.Background = Pal.B("#2D1517"); ToolTip.SetTip(_adminBadge, "Abra o Gênio como Administrador para reparar o sistema."); }

        var engine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { _engineDot, _engineText } };
        SetEngineState("Iniciando…", Pal.Muted);

        var acct = new Button { Content = "Conta", Classes = { "ghost" } };
        acct.Click += (_, _) => ShowAccountDialog();
        var end = new Button { Content = "Encerrar atendimento", Classes = { "ghost" } };
        end.Click += (_, _) => ShowCloseDialog();

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { engine, _adminBadge, acct, end } };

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
        pcCard.Children.Add(new TextBlock { Text = m.Cpu, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(new TextBlock { Text = $"{m.RamGb} RAM" + (m.Board.Length > 0 ? $" · {m.Board}" : ""), Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        pcCard.Children.Add(_uptime);
        stack.Children.Add(Card(pcCard));
        stack.Children.Add(BuildQuotaCard());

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

        // Atenção
        _alertsPanel.Children.Add(new TextBlock { Text = "Analisando a saúde do PC…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("ATENÇÃO"), _alertsPanel, _healthLine } }));

        // Discos
        _disksPanel.Children.Add(new TextBlock { Text = "Lendo discos…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 10, Children = { Cap("DISCOS"), _disksPanel } }));

        // Processos
        _procsPanel.Children.Add(new TextBlock { Text = "Coletando…", Classes = { "muted" }, FontSize = 12 });
        stack.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Cap("MAIORES CONSUMIDORES"), _procsPanel } }));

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
        _ramSub.Text = $"{s.MemUsedGb:0.0} / {s.MemTotalGb:0.0} GB";
        _netDown.Text = Rate(s.NetDownKBs); _netUp.Text = Rate(s.NetUpKBs);
        _uptime.Text = "Ligado há " + (s.Uptime.TotalDays >= 1 ? $"{(int)s.Uptime.TotalDays} d {s.Uptime.Hours} h" : $"{s.Uptime.Hours} h {s.Uptime.Minutes} min");

        // discos
        if (_disksPanel.Children.Count != s.Disks.Count || _disksPanel.Children.OfType<TextBlock>().Any())
            RebuildDisks(s.Disks);
        for (int i = 0; i < s.Disks.Count && i < _disksPanel.Children.Count; i++)
        {
            if (_disksPanel.Children[i] is not StackPanel sp) continue;
            var d = s.Disks[i];
            ((TextBlock)((Grid)sp.Children[0]).Children[1]).Text = $"{d.FreeGb:0.#} GB livres de {d.TotalGb:0.#}";
            var bar = (ProgressBar)sp.Children[1];
            bar.Value = d.UsedPct;
            bar.Foreground = Pal.B(Pal.ForPct(d.UsedPct));
        }

        // processos
        _procsPanel.Children.Clear();
        foreach (var p in s.Procs)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,56,70") };
            row.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });
            var c = new TextBlock { Text = $"{p.CpuPct:0.#}%", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(p.CpuPct > 25 ? Pal.Warn : Color.Parse("#B8C2D4")) };
            var mm = new TextBlock { Text = $"{p.MemMb:0} MB", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Pal.B(Pal.Muted) };
            Grid.SetColumn(c, 1); Grid.SetColumn(mm, 2);
            row.Children.Add(c); row.Children.Add(mm);
            _procsPanel.Children.Add(row);
        }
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
            _alertsPanel.Children.Add(AlertRow(a.Severity, a.Title, a.Detail));
        var bits = new List<string>();
        if (h.DiskHealth.Length > 0) bits.Add("Discos: " + h.DiskHealth);
        if (h.TempC is double t) bits.Add($"Temp: {t:0} °C");
        bits.Add($"Erros 24h: {h.ErrorCount24h}");
        _healthLine.Text = string.Join("  ·  ", bits);
        _lastHealth = h;
    }

    private static Control AlertRow(Sev sev, string title, string detail, bool ok = false)
    {
        var c = ok ? Pal.Ok : sev switch { Sev.Bad => Pal.Bad, Sev.Warn => Pal.Warn, _ => Pal.Teal };
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = Pal.B(c) };
        var texts = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = detail, Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap } } };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        texts.Margin = new Thickness(10, 0, 0, 0); Grid.SetColumn(texts, 1);
        g.Children.Add(bar); g.Children.Add(texts);
        return g;
    }

    private HealthReport? _lastHealth;

    private static string Rate(double kbs) => kbs >= 1024 ? $"{kbs / 1024:0.0} MB/s" : $"{kbs:0} KB/s";
}
