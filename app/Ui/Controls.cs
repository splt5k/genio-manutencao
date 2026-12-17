using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Genio.Ui;

public static class Pal
{
    public static readonly Color Bg = Color.Parse("#0D1117");
    public static readonly Color Surface = Color.Parse("#151A22");
    public static readonly Color Gold = Color.Parse("#F5B83D");
    public static readonly Color Teal = Color.Parse("#3DD6C6");
    public static readonly Color Ok = Color.Parse("#4ADE80");
    public static readonly Color Warn = Color.Parse("#FBBF24");
    public static readonly Color Bad = Color.Parse("#F87171");
    public static readonly Color Muted = Color.Parse("#8B97AB");
    public static readonly Color Track = Color.Parse("#222B3B");
    public static SolidColorBrush B(Color c) => new(c);
    public static SolidColorBrush B(string hex) => new(Color.Parse(hex));

    public static Color ForPct(double pct) => pct >= 90 ? Bad : pct >= 75 ? Warn : Teal;
}

/// <summary>Mini-gráfico de linha (últimos N pontos, 0-100).</summary>
public sealed class Sparkline : Control
{
    private readonly Queue<double> _v = new();
    private const int Max = 60;
    public Color Stroke { get; set; } = Pal.Teal;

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
        // grade
        var grid = new Pen(Pal.B("#1E2636"), 1);
        for (int i = 1; i < 4; i++) ctx.DrawLine(grid, new Point(0, h * i / 4), new Point(w, h * i / 4));
        if (_v.Count < 2) return;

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
            GradientStops = { new GradientStop(Color.FromArgb(90, Stroke.R, Stroke.G, Stroke.B), 0),
                              new GradientStop(Color.FromArgb(0, Stroke.R, Stroke.G, Stroke.B), 1) }
        }, null, fill);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(pts[0], false);
            foreach (var p in pts.Skip(1)) g.LineTo(p);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Pal.B(Stroke), 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
    }
}

/// <summary>Anel de porcentagem com valor no centro.</summary>
public sealed class RingGauge : Control
{
    private double _value;
    private string _label = "";
    public double Thickness { get; set; } = 9;

    public void Set(double pct, string label)
    {
        _value = Math.Clamp(pct, 0, 100); _label = label; InvalidateVisual();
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
            new Typeface("fonts:Inter#Inter", FontStyle.Normal, FontWeight.SemiBold), size * 0.26, Pal.B("#E6EAF2"));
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
    public double Thickness { get; set; } = 4;
    public Color Color { get; set; } = Pal.Gold;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _t = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            _angle = (_angle + 7) % 360; InvalidateVisual();
        });
        _t.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _t?.Stop(); base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext ctx)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 8) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = size / 2 - Thickness;
        ctx.DrawEllipse(null, new Pen(Pal.B(Pal.Track), Thickness), c, r, r);
        // cometa: arco longo que "respira"
        double sweep = 90 + 120 * (0.5 + 0.5 * Math.Sin(_angle * Math.PI / 180 * 1.5));
        ctx.DrawGeometry(null, new Pen(Pal.B(Color), Thickness, lineCap: PenLineCap.Round),
            RingGauge.Arc(c, r, _angle, sweep));
    }
}

/// <summary>Markdown mínimo: **negrito**, `código`, blocos ``` e listas. Suficiente para respostas da IA.</summary>
public static class MarkdownLite
{
    public static Control Build(string md)
    {
        var host = new StackPanel { Spacing = 8 };
        var lines = Secrets.Mark(md.Replace("\r\n", "\n")).Split('\n');   // senhas viram pontos clicáveis (o texto real não muda)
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
                host.Children.Add(Text(h.Groups[2].Value.Trim().Trim('*'), h.Groups[1].Length <= 2 ? 16 : 14, true));
                continue;
            }
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^([-*_])\1{2,}$"))
            {
                FlushPara();
                host.Children.Add(new Border { Height = 1, Background = Pal.B("#1E2636"), Margin = new Thickness(0, 4) });
                continue;
            }
            var li = System.Text.RegularExpressions.Regex.Match(line, @"^(\s*)([-*•]|\d+[.)])\s+(.*)$");
            if (li.Success)
            {
                FlushPara();
                string marker = char.IsDigit(li.Groups[2].Value[0]) ? li.Groups[2].Value : "•";
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(6 + li.Groups[1].Length * 7, 0, 0, 0) };
                var mk = new TextBlock { Text = marker, Foreground = Pal.B(Pal.Muted), Margin = new Thickness(0, 0, 8, 0), LineHeight = 20 };
                var body = Text(li.Groups[3].Value);
                Grid.SetColumn(body, 1);
                row.Children.Add(mk); row.Children.Add(body);
                host.Children.Add(row);
                continue;
            }
            para.Add(t);
        }
        if (inCode) host.Children.Add(CodeBlock(string.Join("\n", code), lang)); // bloco ainda abrindo (streaming)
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
            .Where(c => !c.All(x => x.Length > 0 && x.All(ch => ch is '-' or ':' or ' ')))   // linha separadora |---|---|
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
                    Background = Pal.B(r == 0 ? "#1A2231" : "#10151D"),
                    BorderBrush = Pal.B("#1E2636"), BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, 1)
                };
                Grid.SetRow(box, r); Grid.SetColumn(box, c);
                g.Children.Add(box);
            }
        }
        return new Border { Child = g, CornerRadius = new CornerRadius(8), ClipToBounds = true, BorderBrush = Pal.B("#1E2636"), BorderThickness = new Thickness(1, 1, 1, 0) };
    }

    private static Control CodeBlock(string code, string lang)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        var head = new Border
        {
            Background = Pal.B("#0B0F15"), CornerRadius = new CornerRadius(8, 8, 0, 0),
            Padding = new Thickness(10, 2, 4, 2)
        };
        var title = new TextBlock { Text = lang == "mudancas" ? "Mudanças realizadas neste PC" : string.IsNullOrEmpty(lang) ? "comando" : lang, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Foreground = Pal.B(lang == "mudancas" ? Pal.Teal : Pal.Muted) };
        // Copiar só este bloco (o "Copiar" da bolha leva a mensagem inteira)
        var copyBtn = new Button
        {
            Content = "Copiar", FontSize = 11, Padding = new Thickness(8, 2), MinHeight = 0, Background = Brushes.Transparent,
            Foreground = Pal.B(Pal.Muted), BorderThickness = new Thickness(0), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(copyBtn, "Copiar só este comando");
        copyBtn.Click += async (_, _) =>
        {
            try
            {
                var cb = TopLevel.GetTopLevel(copyBtn)?.Clipboard;
                if (cb == null) return;
                await cb.SetTextAsync(Secrets.Unmark(code));
                copyBtn.Content = "Copiado ✓";
                await Task.Delay(1500);
                copyBtn.Content = "Copiar";
            }
            catch { copyBtn.Content = "Não copiou"; }
        };
        var headRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(copyBtn, 1);
        headRow.Children.Add(title); headRow.Children.Add(copyBtn);
        head.Child = headRow;
        var codeText = new SelectableTextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 12,
            Foreground = Pal.B("#BFE9E4"), TextWrapping = TextWrapping.Wrap
        };
        var codeInl = new InlineCollection(); Secrets.AddRun(codeInl, code); codeText.Inlines = codeInl;
        var body = new Border
        {
            Background = Pal.B("#0B0F15"), CornerRadius = new CornerRadius(0, 0, 8, 8),
            BorderBrush = Pal.B("#1E2636"), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 8),
            Child = codeText
        };
        Grid.SetRow(body, 1);
        grid.Children.Add(head); grid.Children.Add(body);
        return grid;
    }

    private static Control Text(string text, double size = 0, bool bold = false)
    {
        var tb = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = size > 0 ? double.NaN : 20 };
        if (size > 0) tb.FontSize = size;
        if (bold) { tb.FontWeight = FontWeight.SemiBold; tb.Foreground = Pal.B("#FFFFFF"); }
        var inl = new InlineCollection();
        // **negrito** e `código`
        int i = 0;
        while (i < text.Length)
        {
            if (text.AsSpan(i).StartsWith("**"))
            {
                int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > 0) { Secrets.AddRun(inl, text[(i + 2)..end], r => { r.FontWeight = FontWeight.SemiBold; r.Foreground = Pal.B("#FFFFFF"); }); i = end + 2; continue; }
            }
            if (text[i] == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > 0)
                {
                    Secrets.AddRun(inl, text[(i + 1)..end], r =>
                    {
                        r.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
                        r.Foreground = Pal.B(Pal.Teal); r.Background = Pal.B("#10151D");
                    });
                    i = end + 1; continue;
                }
            }
            if (text[i] == '*' && i + 1 < text.Length && text[i + 1] != '*' && text[i + 1] != ' ')
            {
                int end = text.IndexOf('*', i + 1);
                if (end > i + 1 && text[end - 1] != ' ') { Secrets.AddRun(inl, text[(i + 1)..end], r => r.FontStyle = FontStyle.Italic); i = end + 1; continue; }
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

/// <summary>Marca do Gênio: círculo dourado com brilho e uma faísca (✦).</summary>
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
            GradientStops = { new GradientStop(Color.FromArgb(70, 245, 184, 61), 0.55), new GradientStop(Color.FromArgb(0, 245, 184, 61), 1) }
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
