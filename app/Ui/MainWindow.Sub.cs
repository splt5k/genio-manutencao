using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Subagentes de coleta: o gerente (modelo principal) delega levantamentos com blocos ```tarefa e continua conversando com o técnico.
/// Cada tarefa roda num segundo agy (modelo escolhido, só leitura) e o resultado volta ao gerente pela fila de mensagens, como dado.
/// </summary>
public sealed partial class MainWindow
{
    private const int MaxSubs = 3, SubTimeoutMin = 8;

    private sealed class SubTask
    {
        public string Name = "", Instruction = "";
        public IEngine Engine = null!;
        public readonly System.Text.StringBuilder Out = new();
        public DateTime Started = DateTime.Now;
        public bool Done;
        public Border Card = null!; public TextBlock Status = null!, Last = null!; public Button Cancel = null!;
        public LiveTranscript? Tx;
        public readonly CancellationTokenSource Timeout = new();
    }

    private readonly List<SubTask> _subs = new();
    private readonly StackPanel _subPanel = new() { Spacing = 6, IsVisible = false };
    private DispatcherTimer? _subTimer;
    private bool _stopped;          // o técnico apertou ■ Parar: nada chega à IA sozinho até ele mandar algo
    private string? _subNote;       // aviso ao gerente quando o técnico liga/desliga os subagentes no meio da conversa

    private bool SubagentsOn => AppSession.Store.State.SubModel.Length > 0;

    private static readonly Regex TaskBlock =
        new(@"```tarefa[ \t]+(?:nome=)?([\w\-]{1,24})[ \t]*\r?\n(.*?)(```|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Tira os blocos ```tarefa do texto exibido e devolve só os que chegaram completos (fechados).</summary>
    internal static List<(string name, string instr)> ExtractTasks(ref string text)
    {
        var found = new List<(string, string)>();
        var seen = new HashSet<string>();
        foreach (Match m in TaskBlock.Matches(text))
        {
            string n = m.Groups[1].Value.ToLowerInvariant(), ins = m.Groups[2].Value.Trim();
            if (m.Groups[3].Value == "```" && ins.Length >= 5 && seen.Add(n)) found.Add((n, ins));
        }
        text = TaskBlock.Replace(text, "").TrimEnd();
        return found;
    }

    private void DispatchTasks(List<(string name, string instr)> tasks)
    {
        if (!SubagentsOn)
        {
            AddNotice("Subagentes desligados", "A IA tentou delegar " + string.Join(", ", tasks.Select(t => t.name)) + ", mas os subagentes estão desligados (campo \"Subagentes\" abaixo da conversa). Nada foi iniciado.", true);
            return;
        }
        foreach (var (n, i) in tasks) _ = StartSubAsync(n, i);
    }

    private async Task StartSubAsync(string name, string instr)
    {
        if (AgyAuth.Needed) { EnqueueSubResult(name, "Não iniciada: o motor de IA está sem login.", false); return; }
        if (_subs.Count(s => !s.Done) >= MaxSubs)
        {
            EnqueueSubResult(name, $"Não iniciada: já há {MaxSubs} subagentes trabalhando. Peça de novo quando algum terminar.", false);
            return;
        }
        if (!AppSession.Demo && string.IsNullOrEmpty(AppSession.MotorPath)) { EnqueueSubResult(name, "Não iniciada: o motor de IA ainda não está pronto.", false); return; }
        string unique = name; int k = 2;
        while (_subs.Any(s => !s.Done && s.Name == unique)) unique = name + k++;
        var t = new SubTask { Name = unique, Instruction = instr };
        t.Engine = AppSession.Demo
            ? new DemoEngine()
            : new AgyEngine(AppSession.MotorPath!, AppSession.Machine.MachineId, EngineMode.Rapido, null, AppSession.Store.State.SubModel, readOnly: true);
        BuildSubCard(t);
        _subs.Add(t); _subPanel.Children.Add(t.Card); _subPanel.IsVisible = true;
        _subTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickSubs());
        _subTimer.Start();
        AppSession.Store.Log("acao", $"Subagente '{t.Name}' iniciado");
        t.Engine.Event += e => Dispatcher.UIThread.Post(() => OnSubEvent(t, e));
        try
        {
            await t.Engine.StartAsync();
            await t.Engine.SendAsync(Prompts.SubagentTask(AppSession.Machine, t.Name, instr));
        }
        catch (Exception ex) { FinishSub(t, false, "Falha ao iniciar: " + ex.Message); return; }
        t.Timeout.Token.Register(() => Dispatcher.UIThread.Post(() => { if (!t.Done) FinishSub(t, false, $"Tempo esgotado ({SubTimeoutMin} min) sem terminar."); }));
        t.Timeout.CancelAfter(TimeSpan.FromMinutes(SubTimeoutMin));
    }

    private void OnSubEvent(SubTask t, EngineEvent e)
    {
        if (t.Done) return;
        switch (e.Kind)
        {
            case EngineEventKind.Ready:
                if (!AppSession.Demo && !string.IsNullOrEmpty(e.ConversationId)) StartSubTx(t, e.ConversationId);
                break;
            case EngineEventKind.Delta: t.Out.Append(e.Text); break;
            case EngineEventKind.TurnDone: FinishSub(t, true, string.IsNullOrWhiteSpace(e.Text) ? t.Out.ToString() : e.Text, e.Usage); break;
            case EngineEventKind.Error: FinishSub(t, false, (e.IsQuota ? "Sem cota na conta Google: " : "Erro do motor: ") + e.Text); break;
            case EngineEventKind.Exited: FinishSub(t, false, "O motor do subagente parou antes de terminar."); break;
        }
    }

    /// <summary>Mostra no cartão o comando que o subagente está rodando (lê o transcript da conversa dele).</summary>
    private void StartSubTx(SubTask t, string conversationId)
    {
        try
        {
            string file = System.IO.Path.Combine(Paths.AgyHome(AppSession.Machine.MachineId), ".gemini", "antigravity-cli", "brain", conversationId, ".system_generated", "logs", "transcript_full.jsonl");
            var tx = t.Tx = new LiveTranscript(file);
            tx.Entry += (k, text) => Dispatcher.UIThread.Post(() =>
            {
                if (t.Done) return;
                if (k == "cmd") t.Last.Text = "▶ " + ClipCmd(text);
                else if (k is "tool" or "read" or "edit") t.Last.Text = "• " + ClipCmd(text);
            });
            tx.Start();
        }
        catch (Exception ex) { Paths.Log("sub transcript: " + ex.Message); }
    }

    private void FinishSub(SubTask t, bool ok, string text, TokenUsage? usage = null)
    {
        if (t.Done) return;
        t.Done = true;
        if (usage != null) _tokSession += usage.Total;
        text = text.Trim();
        double secs = (DateTime.Now - t.Started).TotalSeconds;
        try { t.Tx?.Stop(); } catch { }
        try { t.Timeout.Cancel(); } catch { }
        var eng = t.Engine; _ = Task.Run(async () => { try { await eng.DisposeAsync(); } catch { } });
        t.Cancel.IsVisible = false;
        t.Status.Text = ok ? $"✓ {secs:F0} s" : "✕ " + (secs < 1 ? "falhou" : $"{secs:F0} s");
        t.Status.Foreground = Pal.B(ok ? Pal.Ok : Pal.Warn);
        t.Last.Text = ok ? "concluído, entregando à IA" : ClipCmd(text);
        if (t.Card.Child is Grid g && g.Children.OfType<Spinner>().FirstOrDefault() is { } sp) sp.IsVisible = false;
        AppSession.Store.Log("acao", $"Subagente '{t.Name}' {(ok ? "concluído" : "não concluído")} em {secs:F0} s");
        DispatcherTimer.RunOnce(() =>
        {
            _subPanel.Children.Remove(t.Card); _subs.Remove(t);
            if (_subs.Count == 0) { _subPanel.IsVisible = false; _subTimer?.Stop(); }
        }, TimeSpan.FromSeconds(8));
        EnqueueSubResult(t.Name, text.Length == 0 ? "(o subagente terminou sem texto de resposta)" : text, ok, usage);
    }

    private void CancelSub(SubTask t) { if (!t.Done) FinishSub(t, false, "Cancelada pelo técnico antes de terminar."); }

    /// <summary>Encerra todos sem entregar nada (■ Parar, novo atendimento, fechar o app).</summary>
    private void CancelAllSubs(bool wait = false)
    {
        var pending = new List<Task>();
        foreach (var t in _subs.ToList())
        {
            if (!t.Done)
            {
                t.Done = true;
                try { t.Tx?.Stop(); } catch { }
                try { t.Timeout.Cancel(); } catch { }
                var e = t.Engine;
                pending.Add(Task.Run(async () => { try { await e.DisposeAsync(); } catch { } }));
            }
            _subPanel.Children.Remove(t.Card);
        }
        _subs.Clear(); _subPanel.IsVisible = false; _subTimer?.Stop();
        if (wait && pending.Count > 0) { try { Task.WaitAll(pending.ToArray(), 2000); } catch { } }
    }

    private void TickSubs()
    {
        foreach (var t in _subs.Where(s => !s.Done))
            t.Status.Text = $"{(DateTime.Now - t.Started).TotalSeconds:F0} s";
    }

    private void BuildSubCard(SubTask t)
    {
        var spin = new Spinner { Width = 13, Height = 13, Thickness = 2, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = "🔎 " + t.Name, FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Pal.B(Pal.Teal), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        t.Last = new TextBlock { Text = "iniciando…", Classes = { "muted" }, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.Status = new TextBlock { Text = "0 s", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        t.Cancel = new Button { Content = "Cancelar", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(8, 2), MinHeight = 0 };
        t.Cancel.Click += (_, _) => CancelSub(t);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto") };
        Grid.SetColumn(name, 1); Grid.SetColumn(t.Last, 2); Grid.SetColumn(t.Status, 3); Grid.SetColumn(t.Cancel, 4);
        g.Children.Add(spin); g.Children.Add(name); g.Children.Add(t.Last); g.Children.Add(t.Status); g.Children.Add(t.Cancel);
        ToolTip.SetTip(t.Card = new Border
        {
            Background = Pal.B("#10151D"), BorderBrush = Pal.B("#1F3B3A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6), Child = g
        }, "Subagente de coleta (só leitura): " + PcStore.Trunc(t.Instruction, 300));
    }

    /// <summary>O resultado entra na fila: segue para a IA quando ela estiver livre (junto de mensagens suas que estejam esperando).</summary>
    private void EnqueueSubResult(string name, string text, bool ok, TokenUsage? usage = null)
    {
        var body = MarkdownLite.Build(text.Length > 2500 ? text[..2500] + "\n\n…(resultado completo segue para a IA)" : text);
        var q = new Queued { Prompt = text, Display = name, IsResult = true, Ok = ok };
        q.Head = new TextBlock { Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        q.Warn = new TextBlock { IsVisible = false };
        q.Actions = new StackPanel { IsVisible = false };
        var card = new Border
        {
            Background = Pal.B("#0E161A"), BorderBrush = Pal.B(ok ? "#1F5A54" : "#5A4616"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { new TextBlock { Text = $"🔎 Subagente {name} · {(ok ? "concluído" : "não concluído")}" + (usage != null ? $"  ·  ⚡ {usage.Label()}" : ""), FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Pal.B(ok ? Pal.Teal : Pal.Warn) }, body }
            }
        };
        q.Root = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Left, Children = { card, q.Head } };
        _chatPanel.Children.Add(q.Root); ScrollEnd();
        _queue.Add(q);
        RefreshQueueUi();
        if (!_stopped && _engine != null && !_engine.Busy) _ = DrainQueueAsync();
    }
}
