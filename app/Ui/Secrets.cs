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
/// Esconde senhas na tela do chat (alguém passando ao lado não lê). O texto guardado e enviado à IA continua intacto:
/// só a exibição troca o valor por pontos, e um clique mostra por alguns segundos. Detecção por padrões (veja os limites no README).
/// </summary>
public static class Secrets
{
    private const char Open = '', Close = '', Star = '', Tick = '';

    private const string Val = "(?:`(?<v>[^`\\r\\n]+)`|\"(?<v>[^\"\\r\\n]+)\"|'(?<v>[^'\\r\\n]+)'|(?<v>[^\\s`\"']+))";

    private static readonly Regex[] Patterns =
    {
        // "senha: abc", "senha do wifi é abc", "**Senha:** abc", "password=abc", "PIN: 1234"
        new(@"\b(?:senha|password|passwd|pwd|pin|token|segredo|secret)\b(?:[ \t]+(?:d[oae]s?|of|for)[ \t]+[\p{L}\d_\-]+)?[ \t]*\**[ \t]*(?:[:=]|\b(?:é|eh|is)\b)[ \t]*\**[ \t]*" + Val,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        // parâmetros de comando: --password x, -Password x, /pass:x, /pwd=x
        new(@"(?:--?password|--pass|-pass|-pwd|/pass(?:word)?|/pwd)(?:[ \t]*[:=][ \t]*|[ \t]+)" + Val,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        // usuário:senha@servidor em URL
        new(@"(?<=://[^\s/:@]+:)(?<v>[^\s/@]+)(?=@)", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        // marcação manual: ||texto||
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
                while (len > 0 && ".,;".Contains(text[start + len - 1])) len--;   // pontuação final da frase não faz parte da senha
                if (len < 3 || text[start] == Open) continue;
                all.Add((start, len));
            }
        all.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        var merged = new List<(int Start, int Len)>();
        foreach (var (s, l) in all)
        {
            if (merged.Count > 0 && s < merged[^1].Start + merged[^1].Len) continue;   // já coberto
            merged.Add((s, l));
        }
        return merged;
    }

    /// <summary>Texto para a tela: cada senha detectada vira um marcador (o desenho troca por pontos clicáveis).</summary>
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

    /// <summary>Volta ao texto real (para Copiar).</summary>
    public static string Unmark(string text) =>
        text.Replace(Open.ToString(), "").Replace(Close.ToString(), "").Replace(Star, '*').Replace(Tick, '`');

    /// <summary>Para PDF/arquivos que saem do PC: troca as senhas por pontos, sem opção de revelar.</summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var f = Find(text);
        if (f.Count == 0) return text;
        var sb = new StringBuilder(); int pos = 0;
        foreach (var (s, l) in f) { sb.Append(text, pos, s - pos).Append("••••••"); pos = s + l; }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    /// <summary>Adiciona o texto às linhas de um TextBlock, trocando os marcadores de senha por pontos clicáveis.</summary>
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
        var tb = new TextBlock { Text = Dots, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11, Foreground = Pal.B(Pal.Muted), VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border
        {
            Background = Pal.B("#1A2230"), BorderBrush = Pal.B("#2C3850"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 0), Margin = new Thickness(1, 0), Height = 17, Cursor = new Cursor(StandardCursorType.Hand), Child = tb
        };
        ToolTip.SetTip(chip, "Senha oculta. Clique para mostrar (volta a esconder sozinha em 15 s).");
        int token = 0;
        chip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            bool show = tb.Text == Dots;
            token++;
            tb.Text = show ? secret : Dots;
            tb.Foreground = show ? Pal.B("#FFE9B8") : Pal.B(Pal.Muted);
            if (!show) return;
            int mine = token;
            DispatcherTimer.RunOnce(() => { if (mine == token) { tb.Text = Dots; tb.Foreground = Pal.B(Pal.Muted); } }, TimeSpan.FromSeconds(15));
        };
        return chip;
    }
}
