using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Genio.Ui;

public static class Pal
{
    private sealed record Slot(string Key, string? ResourceKey, Color Dark, Color Light, SolidColorBrush Brush);

    private static Slot S(string key, string dark, string light, string? resourceKey = null)
    {
        var d = Color.Parse(dark);
        var l = Color.Parse(light);
        return new Slot(key, resourceKey, d, l, new SolidColorBrush(ThemeManager.IsLight ? l : d));
    }

    private static readonly Slot _bg = S(nameof(Bg), "#0D1117", "#F3F6FA", "AppBg");
    private static readonly Slot _surface = S(nameof(Surface), "#151A22", "#FFFFFF", "AppSurface");
    private static readonly Slot _elevated = S(nameof(Elevated), "#1B2230", "#EBF0F6", "AppElevated");
    private static readonly Slot _topBarBg = S(nameof(TopBarBg), "#0F141C", "#FCFDFF", "AppTopBarBg");
    private static readonly Slot _inputBg = S(nameof(InputBg), "#10151D", "#FAFCFF", "AppInputBg");
    private static readonly Slot _border = S(nameof(Border), "#232C3B", "#D6DFEB", "AppBorder");
    private static readonly Slot _hairline = S(nameof(Hairline), "#1C2432", "#E2E8F0", "AppHairline");
    private static readonly Slot _text = S(nameof(Text), "#E6EAF2", "#0F172A", "AppText");
    private static readonly Slot _strongText = S(nameof(StrongText), "#FFFFFF", "#020617", "AppStrongText");
    private static readonly Slot _muted = S(nameof(Muted), "#8B97AB", "#475569", "AppMuted");
    private static readonly Slot _track = S(nameof(Track), "#222B3B", "#DDE5F0", "AppTrack");

    private static readonly Slot _gold = S(nameof(Gold), "#F5B83D", "#B45309", "AppAccent");
    private static readonly Slot _goldHover = S(nameof(GoldHover), "#FFC95C", "#92400E", "AppAccentHover");
    private static readonly Slot _goldPressed = S(nameof(GoldPressed), "#D9A02E", "#78350F", "AppAccentPressed");
    private static readonly Slot _accentText = S(nameof(AccentText), "#1A1305", "#FEFEFE", "AppAccentText");
    private static readonly Slot _accentSoft = S(nameof(AccentSoft), "#241E10", "#FEF3C7", "AppAccentSoft");

    private static readonly Slot _teal = S(nameof(Teal), "#3DD6C6", "#0F766E");
    private static readonly Slot _tealSoft = S(nameof(TealSoft), "#0E2223", "#CCFBF1");
    private static readonly Slot _ok = S(nameof(Ok), "#4ADE80", "#15803D");
    private static readonly Slot _okSoft = S(nameof(OkSoft), "#12281C", "#DCFCE7");
    private static readonly Slot _warn = S(nameof(Warn), "#FBBF24", "#C2410C");
    private static readonly Slot _warnSoft = S(nameof(WarnSoft), "#261F10", "#FFEDD5");

    // Vermelho reservado estritamente para PARAR, risco e erro.
    private static readonly Slot _bad = S(nameof(Bad), "#EF4444", "#DC2626", "AppDanger");
    private static readonly Slot _badHover = S(nameof(BadHover), "#F87171", "#B91C1C", "AppDangerHover");
    private static readonly Slot _badPressed = S(nameof(BadPressed), "#DC2626", "#991B1B", "AppDangerPressed");
    private static readonly Slot _badSoft = S(nameof(BadSoft), "#2D1517", "#FEE2E2");

    private static readonly Slot _userBubbleBg = S(nameof(UserBubbleBg), "#1B2331", "#EFF3F8");
    private static readonly Slot _userBubbleBorder = S(nameof(UserBubbleBorder), "#2E3B52", "#CBD5E1");
    private static readonly Slot _userBubbleText = S(nameof(UserBubbleText), "#E8EDF5", "#111827");
    private static readonly Slot _aiBubbleBg = S(nameof(AiBubbleBg), "#121720", "#FEFFFF");
    private static readonly Slot _aiBubbleBorder = S(nameof(AiBubbleBorder), "#202938", "#E0E7F1");
    private static readonly Slot _codeBg = S(nameof(CodeBg), "#0B0F15", "#F1F5F9");
    private static readonly Slot _codeText = S(nameof(CodeText), "#BFE9E4", "#0D5D56");
    private static readonly Slot _chipBg = S(nameof(ChipBg), "#18202C", "#F8FAFD", "AppChipBg");
    private static readonly Slot _overlayBg = S(nameof(OverlayBg), "#CC070A0F", "#990F172A");

    private static readonly Slot[] Slots =
    [
        _bg, _surface, _elevated, _topBarBg, _inputBg,
        _border, _hairline, _text, _strongText, _muted, _track,
        _gold, _goldHover, _goldPressed, _accentText, _accentSoft,
        _teal, _tealSoft, _ok, _okSoft, _warn, _warnSoft,
        _bad, _badHover, _badPressed, _badSoft,
        _userBubbleBg, _userBubbleBorder, _userBubbleText,
        _aiBubbleBg, _aiBubbleBorder, _codeBg, _codeText,
        _chipBg, _overlayBg
    ];

    private static readonly Dictionary<Color, SolidColorBrush> DarkMap = BuildMap(dark: true);
    private static readonly Dictionary<Color, SolidColorBrush> LightMap = BuildMap(dark: false);

    private static Dictionary<Color, SolidColorBrush> BuildMap(bool dark)
    {
        var map = new Dictionary<Color, SolidColorBrush>(Slots.Length);
        foreach (var s in Slots)
            map[dark ? s.Dark : s.Light] = s.Brush;
        return map;
    }

    public static Color Bg => ThemeManager.IsLight ? _bg.Light : _bg.Dark;
    public static Color Surface => ThemeManager.IsLight ? _surface.Light : _surface.Dark;
    public static Color Elevated => ThemeManager.IsLight ? _elevated.Light : _elevated.Dark;
    public static Color TopBarBg => ThemeManager.IsLight ? _topBarBg.Light : _topBarBg.Dark;
    public static Color InputBg => ThemeManager.IsLight ? _inputBg.Light : _inputBg.Dark;
    public static Color Border => ThemeManager.IsLight ? _border.Light : _border.Dark;
    public static Color Hairline => ThemeManager.IsLight ? _hairline.Light : _hairline.Dark;
    public static Color Text => ThemeManager.IsLight ? _text.Light : _text.Dark;
    public static Color StrongText => ThemeManager.IsLight ? _strongText.Light : _strongText.Dark;
    public static Color Muted => ThemeManager.IsLight ? _muted.Light : _muted.Dark;
    public static Color Track => ThemeManager.IsLight ? _track.Light : _track.Dark;

    public static Color Gold => ThemeManager.IsLight ? _gold.Light : _gold.Dark;
    public static Color GoldHover => ThemeManager.IsLight ? _goldHover.Light : _goldHover.Dark;
    public static Color GoldPressed => ThemeManager.IsLight ? _goldPressed.Light : _goldPressed.Dark;
    public static Color AccentText => ThemeManager.IsLight ? _accentText.Light : _accentText.Dark;
    public static Color AccentSoft => ThemeManager.IsLight ? _accentSoft.Light : _accentSoft.Dark;

    public static Color Teal => ThemeManager.IsLight ? _teal.Light : _teal.Dark;
    public static Color TealSoft => ThemeManager.IsLight ? _tealSoft.Light : _tealSoft.Dark;
    public static Color Ok => ThemeManager.IsLight ? _ok.Light : _ok.Dark;
    public static Color OkSoft => ThemeManager.IsLight ? _okSoft.Light : _okSoft.Dark;
    public static Color Warn => ThemeManager.IsLight ? _warn.Light : _warn.Dark;
    public static Color WarnSoft => ThemeManager.IsLight ? _warnSoft.Light : _warnSoft.Dark;

    // Vermelho reservado estritamente para PARAR, risco e erro.
    public static Color Bad => ThemeManager.IsLight ? _bad.Light : _bad.Dark;
    public static Color BadHover => ThemeManager.IsLight ? _badHover.Light : _badHover.Dark;
    public static Color BadPressed => ThemeManager.IsLight ? _badPressed.Light : _badPressed.Dark;
    public static Color BadSoft => ThemeManager.IsLight ? _badSoft.Light : _badSoft.Dark;

    public static Color UserBubbleBg => ThemeManager.IsLight ? _userBubbleBg.Light : _userBubbleBg.Dark;
    public static Color UserBubbleBorder => ThemeManager.IsLight ? _userBubbleBorder.Light : _userBubbleBorder.Dark;
    public static Color UserBubbleText => ThemeManager.IsLight ? _userBubbleText.Light : _userBubbleText.Dark;
    public static Color AiBubbleBg => ThemeManager.IsLight ? _aiBubbleBg.Light : _aiBubbleBg.Dark;
    public static Color AiBubbleBorder => ThemeManager.IsLight ? _aiBubbleBorder.Light : _aiBubbleBorder.Dark;
    public static Color CodeBg => ThemeManager.IsLight ? _codeBg.Light : _codeBg.Dark;
    public static Color CodeText => ThemeManager.IsLight ? _codeText.Light : _codeText.Dark;
    public static Color ChipBg => ThemeManager.IsLight ? _chipBg.Light : _chipBg.Dark;
    public static Color OverlayBg => ThemeManager.IsLight ? _overlayBg.Light : _overlayBg.Dark;

    public static int SemanticSlotCount => Slots.Length;

    public static bool AllThemeColorsUnique() =>
        DarkMap.Count == Slots.Length && LightMap.Count == Slots.Length;

    public static void SyncBrushes()
    {
        bool light = ThemeManager.IsLight;
        foreach (var s in Slots)
        {
            var target = light ? s.Light : s.Dark;
            if (s.Brush.Color != target)
                s.Brush.Color = target;
        }
    }

    public static void ApplyToResources(IResourceDictionary r)
    {
        SyncBrushes();
        foreach (var s in Slots)
        {
            if (s.ResourceKey != null)
                r[s.ResourceKey] = s.Brush;
        }
        r["AppGhostHover"] = _elevated.Brush;
        r["AppChipBorder"] = _border.Brush;
    }

    public static SolidColorBrush B(Color c)
    {
        var primary = ThemeManager.IsLight ? LightMap : DarkMap;
        if (primary.TryGetValue(c, out var brush)) return brush;
        var secondary = ThemeManager.IsLight ? DarkMap : LightMap;
        if (secondary.TryGetValue(c, out brush)) return brush;
        return new SolidColorBrush(c);
    }

    public static SolidColorBrush B(string hex) => B(Color.Parse(hex));
    public static Color ForPct(double pct) => pct >= 90 ? Bad : pct >= 75 ? Warn : Teal;
}

/// <summary>Mini-grafico de linha (ultimos N pontos, 0-100).</summary>
public sealed class Sparkline : Control
{
    private readonly Queue<double> _v = new();
    private const int Max = 60;
    public Color? StrokeOverride { get; set; }
    public Color Stroke
    {
        get => StrokeOverride ?? Pal.Teal;
        set { StrokeOverride = value; InvalidateVisual(); }
    }

    public void Push(double v)
    {
        _v.Enqueue(Math.Clamp(v, 0, 100));
        while (_v.Count > Max) _v.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 2 || h < 2) return;
        var grid = new Pen(Pal.B(Pal.Hairline), 1);
        for (int i = 1; i < 4; i++) ctx.DrawLine(grid, new Point(0, h * i / 4), new Point(w, h * i / 4));
        if (_v.Count < 2) return;

        var stroke = Stroke;
        var pts = new List<Point>();
        int n = _v.Count, k = 0;
        double step = w / (Max - 1);
        double x0 = w - (n - 1) * step;
        foreach (var v in _v) pts.Add(new Point(x0 + k++ * step, h - 2 - v / 100.0 * (h - 4)));

        var fill = new StreamGeometry();
        using (var g = fill.Open())
        {
            g.BeginFigure(new Point(pts[0].X, h), true);
            foreach (var p in pts) g.LineTo(p);
            g.LineTo(new Point(pts[^1].X, h));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(ThemeManager.IsLight ? (byte)55 : (byte)85, stroke.R, stroke.G, stroke.B), 0),
                              new GradientStop(Color.FromArgb(0, stroke.R, stroke.G, stroke.B), 1) }
        }, null, fill);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(pts[0], false);
            foreach (var p in pts.Skip(1)) g.LineTo(p);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Pal.B(stroke), 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
    }
}

/// <summary>Anel de porcentagem com valor no centro.</summary>
public sealed class RingGauge : Control
{
    private double _value;
    private string _label = "";
    public double Thickness { get; set; } = 8;

    public void Set(double pct, string label)
    {
        _value = Math.Clamp(pct, 0, 100);
        _label = label;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 20) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = size / 2 - Thickness / 2 - 1;
        ctx.DrawEllipse(null, new Pen(Pal.B(Pal.Track), Thickness), c, r, r);
        if (_value > 0.4)
        {
            var color = Pal.ForPct(_value);
            ctx.DrawGeometry(null, new Pen(Pal.B(color), Thickness, lineCap: PenLineCap.Round),
                Arc(c, r, -90, Math.Min(359.9, _value / 100 * 360)));
        }
        var ft = new FormattedText(_label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("fonts:Inter#Inter", FontStyle.Normal, FontWeight.SemiBold), size * 0.25, Pal.B(Pal.Text));
        ctx.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
    }

    public static StreamGeometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var g = new StreamGeometry();
        using var ctx = g.Open();
        ctx.BeginFigure(p0, false);
        ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
        ctx.EndFigure(false);
        return g;
    }
}

/// <summary>Indicador de carregamento animado (arco girando + trilho).</summary>
public sealed class Spinner : Control
{
    private double _angle;
    private DispatcherTimer? _t;
    public double Thickness { get; set; } = 3;
    public Color? ColorOverride { get; set; }
    public Color Color
    {
        get => ColorOverride ?? Pal.Gold;
        set { ColorOverride = value; InvalidateVisual(); }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _t = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            _angle = (_angle + 7) % 360;
            InvalidateVisual();
        });
        _t.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _t?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext ctx)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 8) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = size / 2 - Thickness;
        ctx.DrawEllipse(null, new Pen(Pal.B(Pal.Track), Thickness), c, r, r);
        double sweep = 90 + 120 * (0.5 + 0.5 * Math.Sin(_angle * Math.PI / 180 * 1.5));
        ctx.DrawGeometry(null, new Pen(Pal.B(Color), Thickness, lineCap: PenLineCap.Round),
            RingGauge.Arc(c, r, _angle, sweep));
    }
}

/// <summary>Markdown minimo: **negrito**, `codigo`, blocos ```, tabelas e listas.</summary>
public static class MarkdownLite
{
    public static int CountWords(string md)
    {
        if (string.IsNullOrWhiteSpace(md)) return 0;
        return md.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public static Control Build(string md)
    {
        var host = new StackPanel { Spacing = 8 };
        var lines = Secrets.Mark(md.Replace("\r\n", "\n")).Split('\n');
        var para = new List<string>();
        var table = new List<string>();
        bool inCode = false;
        var code = new List<string>();
        string lang = "";

        void FlushPara()
        {
            if (para.Count == 0) return;
            host.Children.Add(Text(string.Join("\n", para)));
            para.Clear();
        }
        void FlushTable()
        {
            if (table.Count == 0) return;
            host.Children.Add(Table(table));
            table.Clear();
        }

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```"))
            {
                if (inCode) { host.Children.Add(CodeBlock(string.Join("\n", code), lang)); code.Clear(); inCode = false; }
                else { FlushPara(); FlushTable(); inCode = true; lang = line.TrimStart()[3..].Trim(); }
                continue;
            }
            if (inCode) { code.Add(line); continue; }
            string t = line.Trim();
            if (t.StartsWith('|')) { FlushPara(); table.Add(t); continue; }
            FlushTable();
            if (t.Length == 0) { FlushPara(); continue; }

            var h = System.Text.RegularExpressions.Regex.Match(t, @"^(#{1,6})\s+(.*)$");
            if (h.Success)
            {
                FlushPara();
                host.Children.Add(Text(h.Groups[2].Value.Trim().Trim('*'), h.Groups[1].Length <= 2 ? 15 : 13.5, true));
                continue;
            }
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^([-*_])\1{2,}$"))
            {
                FlushPara();
                host.Children.Add(new Border { Height = 1, Background = Pal.B(Pal.Hairline), Margin = new Thickness(0, 4) });
                continue;
            }
            var li = System.Text.RegularExpressions.Regex.Match(line, @"^(\s*)([-*•]|\d+[.)])\s+(.*)$");
            if (li.Success)
            {
                FlushPara();
                string marker = char.IsDigit(li.Groups[2].Value[0]) ? li.Groups[2].Value : "•";
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(4 + li.Groups[1].Length * 7, 0, 0, 0) };
                var mk = new TextBlock { Text = marker, Foreground = Pal.B(Pal.Muted), Margin = new Thickness(0, 0, 8, 0), LineHeight = 20 };
                var body = Text(li.Groups[3].Value);
                Grid.SetColumn(body, 1);
                row.Children.Add(mk); row.Children.Add(body);
                host.Children.Add(row);
                continue;
            }
            para.Add(t);
        }
        if (inCode) host.Children.Add(CodeBlock(string.Join("\n", code), lang));
        FlushTable();
        FlushPara();
        return host;
    }

    private static Control Table(List<string> rows)
    {
        static List<string> Cells(string r)
        {
            r = r.Trim();
            if (r.StartsWith('|')) r = r[1..];
            if (r.EndsWith('|')) r = r[..^1];
            return r.Split('|').Select(c => c.Trim()).ToList();
        }
        var data = rows.Select(Cells)
            .Where(c => !c.All(x => x.Length > 0 && x.All(ch => ch is '-' or ':' or ' ')))
            .ToList();
        if (data.Count == 0) return new Border();
        int cols = data.Max(r => r.Count);
        var g = new Grid();
        for (int c = 0; c < cols; c++) g.ColumnDefinitions.Add(new ColumnDefinition(c == 0 ? GridLength.Auto : GridLength.Star));
        for (int r = 0; r < data.Count; r++)
        {
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < cols; c++)
            {
                var cell = Text(c < data[r].Count ? data[r][c] : "", 12.5, r == 0);
                var box = new Border
                {
                    Child = cell, Padding = new Thickness(10, 6),
                    Background = Pal.B(r == 0 ? Pal.Elevated : Pal.InputBg),
                    BorderBrush = Pal.B(Pal.Hairline), BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, 1)
                };
                Grid.SetRow(box, r); Grid.SetColumn(box, c);
                g.Children.Add(box);
            }
        }
        return new Border { Child = g, CornerRadius = new CornerRadius(8), ClipToBounds = true, BorderBrush = Pal.B(Pal.Border), BorderThickness = new Thickness(1, 1, 1, 0) };
    }

    private static Control CodeBlock(string code, string lang)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        var head = new Border
        {
            Background = Pal.B(Pal.CodeBg), CornerRadius = new CornerRadius(8, 8, 0, 0),
            BorderBrush = Pal.B(Pal.Border), BorderThickness = new Thickness(1, 1, 1, 0),
            Padding = new Thickness(10, 3, 4, 3)
        };
        var title = new TextBlock
        {
            Text = lang == "mudancas" ? "Mudanças realizadas neste PC" : string.IsNullOrEmpty(lang) ? "comando" : lang,
            FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Pal.B(lang == "mudancas" ? Pal.Teal : Pal.Muted)
        };
        var copyBtn = new Button
        {
            Content = "Copiar", FontSize = 11, Padding = new Thickness(8, 2), MinHeight = 0, Background = Brushes.Transparent,
            Foreground = Pal.B(Pal.Muted), BorderThickness = new Thickness(0), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(copyBtn, "Copiar só este bloco");
        copyBtn.Click += async (_, _) =>
        {
            try
            {
                var cb = TopLevel.GetTopLevel(copyBtn)?.Clipboard;
                if (cb == null) return;
                await cb.SetTextAsync(Secrets.Unmark(code));
                copyBtn.Content = "Copiado";
                await Task.Delay(1500);
                copyBtn.Content = "Copiar";
            }
            catch { copyBtn.Content = "Erro"; }
        };
        var headRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(copyBtn, 1);
        headRow.Children.Add(title); headRow.Children.Add(copyBtn);
        head.Child = headRow;
        var codeText = new SelectableTextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 12,
            Foreground = Pal.B(Pal.CodeText), TextWrapping = TextWrapping.Wrap
        };
        var codeInl = new InlineCollection(); Secrets.AddRun(codeInl, code); codeText.Inlines = codeInl;
        var body = new Border
        {
            Background = Pal.B(Pal.CodeBg), CornerRadius = new CornerRadius(0, 0, 8, 8),
            BorderBrush = Pal.B(Pal.Border), BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = codeText
        };
        Grid.SetRow(body, 1);
        grid.Children.Add(head); grid.Children.Add(body);
        return grid;
    }

    private static Control Text(string text, double size = 0, bool bold = false)
    {
        var tb = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            LineHeight = size > 0 ? double.NaN : 21,
            Foreground = Pal.B(bold ? Pal.StrongText : Pal.Text)
        };
        if (size > 0) tb.FontSize = size;
        if (bold) tb.FontWeight = FontWeight.SemiBold;
        var inl = new InlineCollection();
        int i = 0;
        while (i < text.Length)
        {
            if (text.AsSpan(i).StartsWith("**"))
            {
                int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > 0)
                {
                    Secrets.AddRun(inl, text[(i + 2)..end], r =>
                    {
                        r.FontWeight = FontWeight.SemiBold;
                        r.Foreground = Pal.B(Pal.StrongText);
                    });
                    i = end + 2;
                    continue;
                }
            }
            if (text[i] == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > 0)
                {
                    Secrets.AddRun(inl, text[(i + 1)..end], r =>
                    {
                        r.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
                        r.Foreground = Pal.B(Pal.Teal);
                        r.Background = Pal.B(Pal.CodeBg);
                    });
                    i = end + 1;
                    continue;
                }
            }
            if (text[i] == '*' && i + 1 < text.Length && text[i + 1] != '*' && text[i + 1] != ' ')
            {
                int end = text.IndexOf('*', i + 1);
                if (end > i + 1 && text[end - 1] != ' ')
                {
                    Secrets.AddRun(inl, text[(i + 1)..end], r => r.FontStyle = FontStyle.Italic);
                    i = end + 1;
                    continue;
                }
            }
            int next = text.Length;
            int a = text.IndexOf("**", i + 1, StringComparison.Ordinal), b = text.IndexOf('`', i + 1);
            int s1 = text.IndexOf('*', i + 1); if (s1 >= 0) next = Math.Min(next, s1);
            if (a >= 0) next = Math.Min(next, a);
            if (b >= 0) next = Math.Min(next, b);
            Secrets.AddRun(inl, text[i..next]);
            i = next;
        }
        tb.Inlines = inl;
        return tb;
    }
}

/// <summary>Marca do Genio: circulo dourado com brilho e uma faisca.</summary>
public sealed class Logo : Control
{
    private static readonly Geometry Spark =
        Geometry.Parse("M12,0 C12.9,6.6 17.4,11.1 24,12 C17.4,12.9 12.9,17.4 12,24 C11.1,17.4 6.6,12.9 0,12 C6.6,11.1 11.1,6.6 12,0 Z");

    public override void Render(DrawingContext ctx)
    {
        double s = Math.Min(Bounds.Width, Bounds.Height);
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        ctx.DrawEllipse(new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(ThemeManager.IsLight ? (byte)45 : (byte)70, 245, 184, 61), 0.55), new GradientStop(Color.FromArgb(0, 245, 184, 61), 1) }
        }, null, c, s / 2, s / 2);
        double r = s * 0.36;
        ctx.DrawEllipse(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#FFD36E"), 0), new GradientStop(Color.Parse("#E39A1B"), 1) }
        }, null, c, r, r);
        double k = r * 1.15 / 24.0;
        using (ctx.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(c.X - 12 * k, c.Y - 12 * k)))
            ctx.DrawGeometry(Pal.B("#2B1D03"), null, Spark);
    }
}
