using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Conversa contínua: o técnico pode escrever enquanto a IA trabalha. A mensagem entra numa fila e segue sozinha quando o turno
/// termina (várias viram uma só, em ordem); ou o técnico escolhe interromper e enviar agora. Nada é interrompido sem ele pedir.
/// </summary>
public sealed partial class MainWindow
{
    private sealed class Queued
    {
        public string Prompt = "", Display = ""; public bool Broad, Hint;
        public Control Root = null!; public TextBlock Head = null!, Warn = null!; public Button Go = null!; public StackPanel Actions = null!;
    }

    private readonly List<Queued> _queue = new();
    private string? _runningCmd, _interruptCmd;
    private bool _interrupted, _drainAfterCancel, _draining;
    private readonly Button _stopBtn = new() { Content = "■ Parar", Classes = { "ghost" }, MinWidth = 88, IsVisible = false };

    private static readonly Regex StopWords = new(@"\b(pare|parar|para de|cancel\w*|esque[cç]\w*|aborte?|na verdade|em vez d[eo]|ao inv[eé]s)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string ClipCmd(string s) { s = s.Replace("\r", "").Replace("\n", " ").Trim(); return s.Length <= 90 ? s : s[..90].TrimEnd() + "…"; }

    /// <summary>Botão ■ Parar: interrompe o turno; o que estiver na fila espera o técnico mandar.</summary>
    private async Task StopNowAsync()
    {
        if (_engine?.Busy != true) return;
        _interrupted = true; _interruptCmd = _runningCmd;
        SetStatus("Interrompendo…", true);
        await _engine.CancelAsync();
    }

    private void EnqueueMessage(string prompt, string display, bool broad)
    {
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        var q = new Queued { Prompt = prompt, Display = display, Broad = broad };
        bool hint = q.Hint = StopWords.IsMatch(display);

        q.Head = new TextBlock
        {
            Text = hint ? "⏳ Na fila. Parece um pedido para parar o que está rodando. Quer interromper agora?" : "⏳ Na fila: envio assim que a IA terminar.",
            Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 620
        };
        q.Warn = new TextBlock { Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 620, IsVisible = false, Foreground = Pal.B(Pal.Warn) };
        q.Go = new Button { Classes = { hint ? "primary" : "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 3), MinHeight = 0 };
        var rm = new Button { Content = "Remover da fila", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 3), MinHeight = 0 };
        q.Go.Click += async (_, _) => await InterruptAndSendAsync();
        rm.Click += (_, _) => { _queue.Remove(q); _chatPanel.Children.Remove(q.Root); };
        q.Actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { q.Go, rm } };

        var bubble = new Border
        {
            Background = Pal.B("#2A2412"), BorderBrush = Pal.B("#5A4616"), BorderThickness = new Thickness(1), Opacity = 0.8,
            CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(14, 10), MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Right, Child = UserText(display)
        };
        q.Root = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { bubble, q.Head, q.Warn, q.Actions } };
        _chatPanel.Children.Add(q.Root); ScrollEnd();
        _queue.Add(q);
        RefreshQueueUi();
    }

    /// <summary>Atualiza o texto dos botões e o aviso do comando em execução nas mensagens que esperam.</summary>
    private void RefreshQueueUi()
    {
        if (_queue.Count == 0) return;
        bool busy = _engine?.Busy == true;
        foreach (var q in _queue)
        {
            q.Go.Content = busy ? "Interromper e enviar agora" : "Enviar agora";
            q.Head.Text = !busy ? "⏸ A IA está parada. Esta mensagem espera você mandar."
                : q.Hint ? "⏳ Na fila. Parece um pedido para parar o que está rodando. Quer interromper agora?"
                : "⏳ Na fila: envio assim que a IA terminar.";
            string w = busy && _runningCmd != null ? $"Rodando agora: {ClipCmd(_runningCmd)}. Interromper pode deixar isso incompleto." : "";
            q.Warn.Text = w; q.Warn.IsVisible = w.Length > 0;
        }
    }

    /// <summary>Interrompe o turno atual (se houver) e manda a fila; a IA é avisada do que foi cortado.</summary>
    private async Task InterruptAndSendAsync()
    {
        if (_engine == null || _queue.Count == 0) return;
        if (_engine.Busy)
        {
            _interrupted = true; _interruptCmd = _runningCmd; _drainAfterCancel = true;
            SetStatus("Interrompendo para enviar a sua mensagem…", true);
            try { await _engine.CancelAsync(); }
            catch (Exception ex) { _drainAfterCancel = false; AddNotice("Não consegui interromper", ex.Message, true); }
        }
        else await DrainQueueAsync();
    }

    /// <summary>Manda tudo o que está na fila como um único turno, na ordem em que foi escrito.</summary>
    private async Task DrainQueueAsync()
    {
        if (_queue.Count == 0 || _draining || _engine == null || _engine.Busy) return;
        _draining = true;
        try
        {
            var items = _queue.ToList(); _queue.Clear();
            foreach (var q in items)
            {
                q.Actions.IsVisible = false; q.Warn.IsVisible = false; q.Head.Text = "✓ Enviada"; q.Root.Opacity = 1;
                AppSession.Store.Log("usuario", PcStore.Trunc(q.Display, 400));
                AppSession.Store.AppendChat("user", q.Display);
            }
            string prompt;
            if (items.Count == 1) prompt = items[0].Prompt;
            else
            {
                var sb = new System.Text.StringBuilder("[O técnico escreveu estas mensagens enquanto você trabalhava, em ordem. Atenda a todas; se alguma desfizer ou substituir uma anterior, vale a mais recente.]\n");
                for (int i = 0; i < items.Count; i++) sb.Append($"\n{i + 1}) {items[i].Prompt}\n");
                prompt = sb.ToString();
            }
            await SendUserAsync(prompt, string.Join("\n\n", items.Select(i => i.Display)), items.Any(i => i.Broad), showBubble: false);
        }
        finally { _draining = false; }
    }
}
