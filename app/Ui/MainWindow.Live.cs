using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Painel de passos e ferramentas recolhiveis de linha unica dentro de cada turno da IA.
/// Cada passo aparece como uma linha compacta ("▸ Leitura de disco concluida") e expande o comando/log exato.
/// </summary>
public sealed partial class MainWindow
{
    private LiveTranscript? _liveTx;
    private StackPanel? _liveLog;
    private ScrollViewer? _liveLogScroll;
    private Button? _liveLogBtn;
    private int _liveLogSteps;

    private Control BuildLiveLog()
    {
        var log = _liveLog = new StackPanel { Spacing = 4 };
        var scroll = _liveLogScroll = new ScrollViewer
        {
            MaxHeight = 220,
            Content = log,
            IsVisible = false,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var btn = _liveLogBtn = new Button
        {
            Classes = { "subtle" },
            Content = "▸ O que a IA está fazendo",
            FontSize = 11.5,
            Padding = new Thickness(6, 2),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false
        };
        log.Tag = (btn, scroll);
        _liveLogSteps = 0;
        btn.Click += (_, _) =>
        {
            scroll.IsVisible = !scroll.IsVisible;
            string current = (btn.Content as string) ?? "▸ Passos";
            if (current.Length > 2)
                btn.Content = (scroll.IsVisible ? "▾ " : "▸ ") + current[2..];
        };
        return new StackPanel { Spacing = 3, Children = { btn, scroll } };
    }

    private void StartLiveLog()
    {
        StopLiveLog(false);
        string? id = AppSession.Store.State.ConversationId;
        if (AppSession.Demo || string.IsNullOrEmpty(id) || id.StartsWith("demo-")) return;
        string file = System.IO.Path.Combine(Paths.AgyHome(AppSession.Machine.MachineId), ".gemini", "antigravity-cli", "brain", id, ".system_generated", "logs", "transcript_full.jsonl");
        var tx = _liveTx = new LiveTranscript(file);
        var log = _liveLog;
        tx.Entry += (k, t) => Dispatcher.UIThread.Post(() => AddLiveLog(log, k, t));
        tx.Start();
    }

    private void StopLiveLog(bool collapse)
    {
        try { _liveTx?.Stop(); } catch { }
        _liveTx = null;
        if (!collapse || _liveLogBtn == null || _liveLogScroll == null) return;
        var log = _liveLog;
        var scroll = _liveLogScroll;
        var btn = _liveLogBtn;
        int steps = _liveLogSteps;
        _liveLog = null; _liveLogScroll = null; _liveLogBtn = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (steps > 0 && log != null && log.Children.Count > 0)
            {
                scroll.IsVisible = false;
                btn.IsVisible = true;
                btn.Content = steps == 1 ? "▸ 1 etapa concluída" : $"▸ {steps} etapas concluídas";
            }
            else if (log != null && log.Children.Count > 0)
            {
                scroll.IsVisible = false;
                btn.IsVisible = true;
                btn.Content = "▸ Detalhes internos";
            }
            else btn.IsVisible = false;
        }, DispatcherPriority.Background);
    }

    private static Control MakeToolChip(string summary, string detail, Color accent)
    {
        var expanded = new Border
        {
            IsVisible = false,
            Margin = new Thickness(14, 2, 0, 2),
            Background = Pal.B(Pal.CodeBg),
            BorderBrush = Pal.B(Pal.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 6),
            Child = new SelectableTextBlock
            {
                Text = detail,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Pal.B(Pal.CodeText)
            }
        };

        var header = new Button
        {
            Classes = { "subtle" },
            Padding = new Thickness(6, 2),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "▸", FontSize = 11, Foreground = Pal.B(accent), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = summary, FontSize = 11.5, Foreground = Pal.B(Pal.Muted), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 580, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };

        header.Click += (_, _) =>
        {
            bool open = !expanded.IsVisible;
            expanded.IsVisible = open;
            if (header.Content is StackPanel sp && sp.Children[0] is TextBlock arrow)
                arrow.Text = open ? "▾" : "▸";
        };

        return new StackPanel { Spacing = 0, Children = { header, expanded } };
    }

    private void AddLiveLog(StackPanel? target, string kind, string text)
    {
        if (target == null) return;
        Control c;
        switch (kind)
        {
            case "think":
                c = MakeToolChip("Raciocínio", text, Pal.Muted);
                break;
            case "cmd":
                c = MakeToolChip(ClipCmd(text), text, Pal.Teal);
                _liveLogSteps++;
                _runningCmd = text;
                RefreshQueueUi();
                break;
            case "ok":
                c = new TextBlock { Text = "  ✓ " + text, FontSize = 11, Foreground = Pal.B(Pal.Ok), Margin = new Thickness(8, 0, 0, 0) };
                _runningCmd = null;
                RefreshQueueUi();
                break;
            case "fail":
                c = new TextBlock { Text = "  ✕ " + text, FontSize = 11, Foreground = Pal.B(Pal.Bad), Margin = new Thickness(8, 0, 0, 0) };
                _runningCmd = null;
                RefreshQueueUi();
                break;
            default:
                string label = kind == "edit" ? "Alteração" : "Leitura";
                c = MakeToolChip($"{label}: {ClipCmd(text)}", text, kind == "edit" ? Pal.Warn : Pal.Teal);
                _liveLogSteps++;
                break;
        }
        target.Children.Add(c);
        if (target.Tag is ValueTuple<Button, ScrollViewer> ui)
        {
            ui.Item1.IsVisible = true;
            ui.Item1.Content = _liveLogSteps > 0 ? $"▸ {_liveLogSteps} etapa(s) em andamento" : "▸ Raciocinando…";
            ui.Item2.ScrollToEnd();
        }
    }
}
