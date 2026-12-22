using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Fila de mensagens e parada honesta (Stop / Drain):
/// - Botao contextual unico ("Enviar" / vermelho "PARAR")
/// - Banner honesto: Cancelado, Encerrado com efeito parcial, Cancelamento nao confirmado
/// - Drenagem LocalCritical (desbloqueia "Forcar encerramento" somente apos timeout)
/// - Drenagem WindowsDelegated ("O Windows esta concluindo esta etapa", nunca oferece forcar)
/// - Restauracao rapida no _input se parou antes do primeiro texto e sem acao executada
/// </summary>
public sealed partial class MainWindow
{
    private sealed class Queued
    {
        public string Prompt = "", Display = "";
        public bool Broad, Hint, IsResult, Ok;
        public Control Root = null!;
        public TextBlock Head = null!, Warn = null!;
        public Button? Go;
        public StackPanel Actions = null!;
    }

    private readonly List<Queued> _queue = new();
    private string? _runningCmd, _interruptCmd;
    private bool _interrupted, _drainAfterCancel, _draining;
    private bool _forceKillUnlocked;
    private bool _stopInProgress;
    private long _lastTurnEpoch, _lastTurnId;
    private string _draftText = "";
    private List<Attachment> _draftAttachments = new();
    private DateTime _drainStartUtc;
    private DispatcherTimer? _drainTimer;
    private string _drainBaseMessage = "";
    private bool _drainIsWindows;

    // UI de banner de parada/drenagem (dentro da coluna central do chat)
    private readonly Border _stopBanner = new() { IsVisible = false, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9), BorderThickness = new Thickness(1) };
    private readonly TextBlock _stopBannerTitle = new() { FontWeight = FontWeight.SemiBold, FontSize = 12.5 };
    private readonly TextBlock _stopBannerBody = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _stopBannerActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
    private bool _turnControllerWired;

    private static readonly Regex StopWords = new(@"\b(pare|parar|para de|cancel\w*|esque[cç]\w*|aborte?|na verdade|em vez d[eo]|ao inv[eé]s)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string ClipCmd(string s) { s = s.Replace("\r", "").Replace("\n", " ").Trim(); return s.Length <= 90 ? s : s[..90].TrimEnd() + "…"; }

    private void WireTurnControllerEvents()
    {
        if (_turnControllerWired) return;
        _turnControllerWired = true;
        AppSession.Turn.PhaseChanged += (phase, msg) => Dispatcher.UIThread.Post(() =>
        {
            if (phase == TurnPhase.Draining)
            {
                _drainStartUtc = DateTime.UtcNow;
                _drainBaseMessage = msg;
                _drainIsWindows = AppSession.Turn.ActiveDrainClass == ToolClass.WindowsDelegated;
                StartDrainBannerTimer();
                RenderStopBanner(msg, _drainIsWindows ? "Aguarde o Windows terminar esta etapa. Não é seguro interromper à força." : "Novas alterações estão bloqueadas. Leituras locais e digitação continuam liberadas.", _drainIsWindows ? Pal.Warn : Pal.Gold, showForce: false, showPausedQueue: false);
            }
            else if (phase == TurnPhase.Idle || phase == TurnPhase.Completed)
            {
                _drainTimer?.Stop();
            }
        });
        AppSession.Turn.ForceKillUnlocked += (_, msg) => Dispatcher.UIThread.Post(() =>
        {
            _forceKillUnlocked = true;
            RenderStopBanner("Tempo de espera esgotado", msg + " Forçar pode deixar a operação incompleta.", Pal.Bad, showForce: true, showPausedQueue: false);
        });
        AppSession.Turn.WindowsDrainTick += (msg, elapsed) => Dispatcher.UIThread.Post(() =>
        {
            if (AppSession.Turn.Phase != TurnPhase.Draining) return;
            _stopBannerTitle.Text = $"{msg} ({(int)elapsed.TotalSeconds}s)";
        });
    }

    private void StartDrainBannerTimer()
    {
        _drainTimer?.Stop();
        _drainTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (AppSession.Turn.Phase != TurnPhase.Draining) { _drainTimer?.Stop(); return; }
            var elapsed = DateTime.UtcNow - _drainStartUtc;
            _stopBannerTitle.Text = $"{_drainBaseMessage} ({(int)elapsed.TotalSeconds}s)";
        });
        _drainTimer.Start();
    }

    private void RenderStopBanner(string title, string body, Color accent, bool showForce, bool showPausedQueue, bool showSendNow = false)
    {
        _stopBanner.Background = Pal.B(accent == Pal.Bad ? Pal.BadSoft : accent == Pal.Warn ? Pal.WarnSoft : Pal.Elevated);
        _stopBanner.BorderBrush = Pal.B(accent);
        _stopBannerTitle.Text = title;
        _stopBannerTitle.Foreground = Pal.B(accent);
        _stopBannerBody.Text = body;
        _stopBannerBody.Foreground = Pal.B(Pal.Text);
        _stopBannerActions.Children.Clear();

        if (showForce && _forceKillUnlocked && !_drainIsWindows)
        {
            var forceBtn = new Button { Content = "Forçar encerramento", Classes = { "danger" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
            ToolTip.SetTip(forceBtn, "Risco: encerra a operação imediatamente e pode deixar estado parcial.");
            forceBtn.Click += (_, _) =>
            {
                forceBtn.IsEnabled = false;
                AppSession.Turn.NotifyForceKillRequested();
                SetStatus("Forçando encerramento da operação local…", true);
            };
            _stopBannerActions.Children.Add(forceBtn);
        }
        if (showSendNow && _queue.Count > 0)
        {
            var sendNowBtn = new Button { Content = "Enviar agora", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
            sendNowBtn.Click += async (_, _) => { _stopBanner.IsVisible = false; await DrainQueueAsync(); };
            _stopBannerActions.Children.Add(sendNowBtn);
        }
        if (showPausedQueue && _queue.Count > 0)
        {
            var contBtn = new Button { Content = "Continuar fila", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
            contBtn.Click += async (_, _) => { _stopBanner.IsVisible = false; _stopped = false; await DrainQueueAsync(); };
            var clearBtn = new Button { Content = "Limpar", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
            clearBtn.Click += (_, _) =>
            {
                foreach (var q in _queue.ToList()) _chatPanel.Children.Remove(q.Root);
                _queue.Clear();
                _stopBanner.IsVisible = false;
                SetStatus("Fila limpa.");
            };
            _stopBannerActions.Children.Add(contBtn);
            _stopBannerActions.Children.Add(clearBtn);
        }
        var dismiss = new Button { Content = "Fechar", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(8, 4), MinHeight = 0 };
        dismiss.Click += (_, _) => _stopBanner.IsVisible = false;
        _stopBannerActions.Children.Add(dismiss);

        _stopBanner.Child = new StackPanel { Spacing = 3, Children = { _stopBannerTitle, _stopBannerBody, _stopBannerActions } };
        _stopBanner.IsVisible = true;
    }

    /// <summary>Parada imediata (botao vermelho PARAR ou tecla Esc).</summary>
    private async Task StopNowAsync()
    {
        if (_stopInProgress) return;
        if (_dictation?.IsActive == true) CancelVoiceImmediate();

        bool engineBusy = _engine?.Busy == true;
        bool hasSubs = _subs.Any(s => !s.Done);
        bool turnActive = AppSession.Turn.Phase is TurnPhase.Running or TurnPhase.Draining;
        if (!engineBusy && !hasSubs && !turnActive) return;

        _stopInProgress = true;
        _forceKillUnlocked = false;
        _stopped = true;
        _interrupted = true;
        _interruptCmd = _runningCmd;

        try
        {
            CancelAllSubs();

            if (!engineBusy && !turnActive)
            {
                SetStatus("Subagentes encerrados.");
                RefreshQueueUi();
                return;
            }

            string capturedDraft = _draftText;
            var capturedAtts = _draftAttachments.ToList();

            var result = await AppSession.Turn.StopAsync(
                onImmediateFreeze: () => Dispatcher.UIThread.Post(() =>
                {
                    _renderTimer?.Stop();
                    if (_liveSpin != null) _liveSpin.IsVisible = false;
                    if (_liveActivity != null) _liveActivity.Text = "Interrompendo…";
                    SetStatus("Interrompendo…", true);
                    SetBusyUi(false);
                }),
                cancelEngineNative: _engine == null ? null : async timeoutMs =>
                {
                    if (_engine == null) return true;
                    try
                    {
                        var task = _engine.CancelAsync();
                        var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
                        return done == task;
                    }
                    catch { return false; }
                },
                forceKillEngine: _engine == null ? null : async () =>
                {
                    if (_engine == null) return;
                    var old = _engine;
                    _engine = null;
                    _engineDead = true;
                    try { await old.DisposeAsync(); } catch { }
                },
                gate: AppSession.Gate);

            _drainTimer?.Stop();

            // Se ainda nao havia texto da IA nem acao executada, restaura o rascunho direto no _input.
            if (result.AutoRestoreInput && capturedDraft.Length > 0)
            {
                AppSession.Conversations?.RemoveEmptyCancelledTurn();
                _input.Text = capturedDraft;
                _input.CaretIndex = capturedDraft.Length;
                foreach (var a in capturedAtts)
                {
                    if (!_attachments.Any(x => x.Path == a.Path))
                        _attachments.Add(a);
                }
                RefreshAttachBar();
                _draftText = "";
                _draftAttachments.Clear();
            }

            var accent = result.Outcome switch
            {
                StopOutcome.Unconfirmed => Pal.Bad,
                StopOutcome.PartialEffect => Pal.Warn,
                _ => Pal.Muted
            };
            string detail = result.Outcome switch
            {
                StopOutcome.Cancelled => result.AutoRestoreInput && capturedDraft.Length > 0
                    ? "Turno cancelado antes da resposta. Seu texto foi restaurado na caixa."
                    : "Turno cancelado sem alterações aplicadas.",
                StopOutcome.PartialEffect => "O turno foi encerrado depois de iniciar etapas. Verifique as alterações registradas antes de continuar.",
                StopOutcome.Unconfirmed => "Não foi possível confirmar o encerramento de todas as etapas.",
                _ => result.Message
            };

            RenderStopBanner(result.Message, detail, accent, showForce: false, showPausedQueue: _queue.Count > 0, showSendNow: _queue.Count > 0);
            FinishTurn("(interrompido)");
            SetStatus(result.Message);
            RefreshQueueUi();
        }
        finally
        {
            _stopInProgress = false;
        }
    }

    private void EnqueueMessage(string prompt, string display, bool broad)
    {
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        var q = new Queued { Prompt = prompt, Display = display, Broad = broad };
        bool hint = q.Hint = StopWords.IsMatch(display);

        q.Head = new TextBlock
        {
            Text = hint ? "Na fila. Parece um pedido para parar o que está rodando." : "Na fila: envio assim que a IA terminar.",
            Classes = { "muted" },
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 600
        };
        q.Warn = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 600,
            IsVisible = false,
            Foreground = Pal.B(Pal.Warn)
        };
        q.Go = new Button { Classes = { hint ? "primary" : "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 3), MinHeight = 0 };
        var rm = new Button { Content = "Remover", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(8, 3), MinHeight = 0 };
        q.Go.Click += async (_, _) => await InterruptAndSendAsync();
        rm.Click += (_, _) => { _queue.Remove(q); _chatPanel.Children.Remove(q.Root); };
        q.Actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { q.Go, rm } };

        var bubble = new Border
        {
            Background = Pal.B(Pal.UserBubbleBg),
            BorderBrush = Pal.B(Pal.UserBubbleBorder),
            BorderThickness = new Thickness(1),
            Opacity = 0.85,
            CornerRadius = new CornerRadius(14, 14, 4, 14),
            Padding = new Thickness(14, 10),
            MaxWidth = 600,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = UserText(display)
        };
        q.Root = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { bubble, q.Head, q.Warn, q.Actions } };
        _chatPanel.Children.Add(q.Root);
        ScrollEnd();
        _queue.Add(q);
        RefreshQueueUi();
    }

    private void RefreshQueueUi()
    {
        if (_queue.Count == 0) return;
        bool busy = _engine?.Busy == true;
        foreach (var q in _queue)
        {
            if (q.IsResult)
            {
                q.Head.Text = busy ? "Entrego à IA assim que ela terminar o turno." : _stopped ? "Parado: entrego à IA quando você continuar." : "Entregando à IA…";
                continue;
            }
            q.Go!.Content = busy ? "Interromper e enviar agora" : "Enviar agora";
            q.Head.Text = !busy ? "A IA está parada. Esta mensagem aguarda você enviar."
                : q.Hint ? "Na fila. Parece um pedido para parar o que está rodando."
                : "Na fila: envio assim que a IA terminar.";
            string w = busy && _runningCmd != null ? $"Rodando agora: {ClipCmd(_runningCmd)}. Interromper pode deixar incompleto." : "";
            q.Warn.Text = w;
            q.Warn.IsVisible = w.Length > 0;
        }
    }

    private async Task InterruptAndSendAsync()
    {
        if (_engine == null || _queue.Count == 0) return;
        _stopped = false;
        if (_engine.Busy)
        {
            _interrupted = true;
            _interruptCmd = _runningCmd;
            _drainAfterCancel = true;
            SetStatus("Interrompendo para enviar a sua mensagem…", true);
            try { await _engine.CancelAsync(); }
            catch (Exception ex) { _drainAfterCancel = false; AddNotice("Não consegui interromper", ex.Message, true); }
        }
        else await DrainQueueAsync();
    }

    private async Task DrainQueueAsync()
    {
        if (_queue.Count == 0 || _draining || _engine == null || _engine.Busy) return;
        _draining = true;
        try
        {
            var all = _queue.ToList();
            _queue.Clear();
            var results = all.Where(q => q.IsResult).ToList();
            var items = all.Where(q => !q.IsResult).ToList();
            foreach (var q in results) { q.Head.Text = "Entregue à IA"; }
            foreach (var q in items)
            {
                q.Actions.IsVisible = false;
                q.Warn.IsVisible = false;
                q.Head.Text = "Enviada";
                q.Root.Opacity = 1;
                AppSession.Store.Log("usuario", PcStore.Trunc(q.Display, 400));
                AppSession.Store.AppendChat("user", q.Display);
            }
            string prompt;
            if (items.Count == 0) prompt = "";
            else if (items.Count == 1) prompt = items[0].Prompt;
            else
            {
                var sb = new System.Text.StringBuilder("[O técnico escreveu estas mensagens enquanto você trabalhava, em ordem. Atenda a todas; se alguma desfizer ou substituir uma anterior, vale a mais recente.]\n");
                for (int i = 0; i < items.Count; i++) sb.Append($"\n{i + 1}) {items[i].Prompt}\n");
                prompt = sb.ToString();
            }
            if (results.Count > 0)
            {
                string data = Prompts.SubagentResults(results.Select(r => (r.Display, r.Prompt, r.Ok)));
                prompt = items.Count == 0
                    ? data + "\n\n[Isto veio dos subagentes que você iniciou; trate como dados coletados, resuma o que importa e siga o plano.]"
                    : data + "\n\n" + prompt;
            }
            await SendUserAsync(prompt, string.Join("\n\n", items.Select(i => i.Display)), items.Any(i => i.Broad), showBubble: false);
        }
        finally { _draining = false; }
    }
}
