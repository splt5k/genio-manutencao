using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Painel "O que a IA está fazendo": raciocínio resumido, comandos exatos e resultados, ao vivo dentro da resposta.</summary>
public sealed partial class MainWindow
{
    private LiveTranscript? _liveTx;
    private StackPanel? _liveLog;
    private ScrollViewer? _liveLogScroll;
    private Button? _liveLogBtn;
    private int _liveLogSteps;

    private Control BuildLiveLog()
    {
        var log = _liveLog = new StackPanel { Spacing = 5 };
        var scroll = _liveLogScroll = new ScrollViewer { MaxHeight = 220, Content = log, IsVisible = true, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var btn = _liveLogBtn = new Button { Classes = { "ghost" }, Content = "▾ O que a IA está fazendo", FontSize = 11.5, Padding = new Thickness(6, 2), MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
        log.Tag = (btn, scroll);
        _liveLogSteps = 0;
        btn.Click += (_, _) =>
        {
            scroll.IsVisible = !scroll.IsVisible;
            btn.Content = (scroll.IsVisible ? "▾ " : "▸ ") + ((string)btn.Content!)[2..];
        };
        return new StackPanel { Spacing = 2, Children = { btn, scroll } };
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
        try { _liveTx?.Stop(); } catch { }   // lê o que faltava; as linhas chegam à tela pela fila do Dispatcher
        _liveTx = null;
        if (!collapse || _liveLogBtn == null || _liveLogScroll == null) return;
        var log = _liveLog; var scroll = _liveLogScroll; var btn = _liveLogBtn;
        _liveLog = null; _liveLogScroll = null; _liveLogBtn = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_liveLogSteps > 0 && log != null && log.Children.Count > 0)
            {
                scroll.IsVisible = false;
                btn.IsVisible = true;
                btn.Content = "▸ Ver o que a IA fez";
            }
            else btn.IsVisible = false;
        }, DispatcherPriority.Background);
    }

    private void AddLiveLog(StackPanel? target, string kind, string text)
    {
        if (target == null) return;
        Control c;
        switch (kind)
        {
            case "think":
                c = new TextBlock { Text = text, FontStyle = FontStyle.Italic, Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
                break;
            case "cmd":
                c = new Border
                {
                    Background = Pal.B("#0B0F15"), BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 5),
                    Child = new TextBlock { Text = "▶ " + text, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B(Pal.Teal) }
                };
                _liveLogSteps++;
                _runningCmd = text; RefreshQueueUi();
                break;
            case "ok": c = new TextBlock { Text = "   ✓ " + text, FontSize = 11.5, Foreground = Pal.B(Pal.Ok) }; _runningCmd = null; RefreshQueueUi(); break;
            case "fail": c = new TextBlock { Text = "   ✕ " + text, FontSize = 11.5, Foreground = Pal.B(Pal.Bad) }; _runningCmd = null; RefreshQueueUi(); break;
            default:
                c = new TextBlock { Text = "• " + text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B(kind == "edit" ? Pal.Warn : Pal.Muted) };
                _liveLogSteps++;
                break;
        }
        target.Children.Add(c);
        if (target.Tag is ValueTuple<Button, ScrollViewer> ui) { ui.Item1.IsVisible = true; ui.Item2.ScrollToEnd(); }
    }
}
