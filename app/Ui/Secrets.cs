using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Genio.Ui;

/// <summary>
/// Esconde senhas na tela do chat (alguem passando ao lado nao le). O texto guardado e enviado a IA continua intacto:
/// so a exibicao troca o valor por pontos, e um clique mostra por alguns segundos.
/// </summary>
public static class Secrets
{
    private const char Open = '\uE000', Close = '\uE001', Star = '\uE002', Tick = '\uE003';

    private const string Val = "(?:`(?<v>[^`\\r\\n]+)`|\"(?<v>[^\"\\r\\n]+)\"|'(?<v>[^'\\r\\n]+)'|(?<v>[^\\s`\"']+))";

    private static readonly Regex[] Patterns =
    {
        new(@"\b(?:senha|password|passwd|pwd|pin|token|segredo|secret)\b(?:[ \t]+(?:d[oae]s?|of|for)[ \t]+[\p{L}\d_\-]+)?[ \t]*\**[ \t]*(?:[:=]|\b(?:é|eh|is)\b)[ \t]*\**[ \t]*" + Val,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?:--?password|--pass|-pass|-pwd|/pass(?:word)?|/pwd)(?:[ \t]*[:=][ \t]*|[ \t]+)" + Val,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<=://[^\s/:@]+:)(?<v>[^\s/@]+)(?=@)", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"\|\|(?<v>[^|\r\n]+)\|\|", RegexOptions.CultureInvariant | RegexOptions.Compiled),
    };

    private static List<(int Start, int Len)> Find(string text)
    {
        var all = new List<(int, int)>();
        foreach (var rx in Patterns)
            foreach (Match m in rx.Matches(text))
            {
                var g = m.Groups["v"];
                if (!g.Success) continue;
                int start = g.Index, len = g.Length;
                while (len > 0 && ".,;".Contains(text[start + len - 1])) len--;
                if (len < 3 || text[start] == Open) continue;
                all.Add((start, len));
            }
        all.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        var merged = new List<(int Start, int Len)>();
        foreach (var (s, l) in all)
        {
            if (merged.Count > 0 && s < merged[^1].Start + merged[^1].Len) continue;
            merged.Add((s, l));
        }
        return merged;
    }

    public static string Mark(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Contains(Open)) return text;
        var f = Find(text);
        if (f.Count == 0) return text;
        var sb = new StringBuilder(); int pos = 0;
        foreach (var (s, l) in f)
        {
            sb.Append(text, pos, s - pos);
            sb.Append(Open).Append(text.Substring(s, l).Replace('*', Star).Replace('`', Tick)).Append(Close);
            pos = s + l;
        }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    public static string Unmark(string text) =>
        text.Replace(Open.ToString(), "").Replace(Close.ToString(), "").Replace(Star, '*').Replace(Tick, '`');

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var f = Find(text);
        if (f.Count == 0) return text;
        var sb = new StringBuilder(); int pos = 0;
        foreach (var (s, l) in f) { sb.Append(text, pos, s - pos).Append("••••••"); pos = s + l; }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    public static void AddRun(InlineCollection inl, string s, Action<Run>? style = null)
    {
        void Plain(string t) { if (t.Length == 0) return; var r = new Run(t); style?.Invoke(r); inl.Add(r); }
        int i = 0;
        while (i < s.Length)
        {
            int a = s.IndexOf(Open, i);
            if (a < 0) { Plain(s[i..]); return; }
            int b = s.IndexOf(Close, a + 1);
            if (b < 0) { Plain(s[i..a] + s[(a + 1)..]); return; }
            Plain(s[i..a]);
            inl.Add(new InlineUIContainer(Chip(s[(a + 1)..b].Replace(Star, '*').Replace(Tick, '`'))));
            i = b + 1;
        }
    }

    private const string Dots = "••••••••";

    private static Control Chip(string secret)
    {
        var tb = new TextBlock
        {
            Text = Dots, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 11, Foreground = Pal.B(Pal.Muted), VerticalAlignment = VerticalAlignment.Center
        };
        var chip = new Border
        {
            Background = Pal.B(Pal.Elevated), BorderBrush = Pal.B(Pal.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0), Margin = new Thickness(1, 0),
            Height = 17, Cursor = new Cursor(StandardCursorType.Hand), Child = tb
        };
        ToolTip.SetTip(chip, "Senha oculta. Clique para mostrar (volta a esconder sozinha em 15 s).");
        int token = 0;
        chip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            bool show = tb.Text == Dots;
            token++;
            tb.Text = show ? secret : Dots;
            tb.Foreground = Pal.B(show ? Pal.Gold : Pal.Muted);
            if (!show) return;
            int mine = token;
            DispatcherTimer.RunOnce(() =>
            {
                if (mine == token) { tb.Text = Dots; tb.Foreground = Pal.B(Pal.Muted); }
            }, TimeSpan.FromSeconds(15));
        };
        return chip;
    }
}
