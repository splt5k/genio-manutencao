using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Historico por atendimento e ramos arquivados ("Versao anterior"), mascarando senhas via UserText.</summary>
public sealed partial class MainWindow
{
    private sealed record ChangeItem(DateTime Ts, string What, string Undo, string Source);

    private void RefreshHistory()
    {
        _histList.Children.Clear();
        var store = AppSession.Store;
        var m = AppSession.Machine;
        _histList.Children.Add(new TextBlock { Text = "Histórico deste PC", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" },
            TextWrapping = TextWrapping.Wrap,
            Text = $"{m.Hostname} ({m.MachineId}) · guardado em data\\pcs\\{m.MachineId}."
        });

        var list = store.ReadEngagements();
        if (list.Count == 0) _histList.Children.Add(new TextBlock { Text = "Ainda não há atendimentos.", Classes = { "muted" } });
        foreach (var g in Enumerable.Reverse(list))
        {
            var chat = store.ReadEngagementChat(g);
            int msgs = chat.Count(c => c.Role == "user");
            int changes = ChangesOf(g, chat).Count;
            var title = new TextBlock { Text = $"Atendimento #{g.Number}", FontWeight = FontWeight.SemiBold, FontSize = 14 };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Pal.B(g.Current ? Pal.OkSoft : Pal.Elevated),
                Child = new TextBlock { Text = g.Status, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(g.Current ? Pal.Ok : Pal.Muted) }
            };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, chip } };
            var sub = new TextBlock
            {
                Classes = { "muted" },
                FontSize = 12,
                Text = $"{g.Start:dd/MM/yyyy HH:mm} · {msgs} pergunta(s) · {(changes == 0 ? "nenhuma mudança registrada" : changes + " mudança(s) no PC")}"
            };
            var card = new Border
            {
                Padding = new Thickness(14, 10),
                CornerRadius = new CornerRadius(10),
                Background = Pal.B(Pal.AiBubbleBg),
                BorderBrush = Pal.B(Pal.Border),
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel { Spacing = 3, Children = { head, sub } }
            };
            card.PointerEntered += (_, _) => card.Background = Pal.B(Pal.Elevated);
            card.PointerExited += (_, _) => card.Background = Pal.B(Pal.AiBubbleBg);
            var gg = g;
            card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) ShowEngagement(gg, false); };
            _histList.Children.Add(card);
        }

        // Ramos arquivados ("Versao anterior") para nada ser perdido ao editar/voltar
        var archived = AppSession.Conversations?.ArchivedBranches;
        if (archived != null && archived.Count > 0)
        {
            _histList.Children.Add(new TextBlock { Text = "VERSÕES ANTERIORES", Classes = { "h2" }, Margin = new Thickness(0, 12, 0, 2) });
            foreach (var br in archived)
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2),
                    Background = Pal.B(Pal.AccentSoft),
                    Child = new TextBlock { Text = "Versão anterior", FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Gold) }
                };
                var brHead = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = $"{br.CreatedUtc.ToLocalTime():dd/MM HH:mm}", FontWeight = FontWeight.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                        badge
                    }
                };
                var brSub = new TextBlock
                {
                    Classes = { "muted" },
                    FontSize = 12,
                    Text = $"{br.Turns.Count} mensagem(ns)"
                };
                var brCard = new Border
                {
                    Padding = new Thickness(12, 9),
                    CornerRadius = new CornerRadius(10),
                    Background = Pal.B(Pal.AiBubbleBg),
                    BorderBrush = Pal.B(Pal.Border),
                    BorderThickness = new Thickness(1),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new StackPanel { Spacing = 3, Children = { brHead, brSub } }
                };
                var bCopy = br;
                brCard.PointerEntered += (_, _) => brCard.Background = Pal.B(Pal.Elevated);
                brCard.PointerExited += (_, _) => brCard.Background = Pal.B(Pal.AiBubbleBg);
                brCard.PointerPressed += (_, e) => { if (e.GetCurrentPoint(brCard).Properties.IsLeftButtonPressed) ShowArchivedBranch(bCopy); };
                _histList.Children.Add(brCard);
            }
        }

        var raw = new Button { Content = "Ver registro técnico completo (linha do tempo)", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        raw.Click += (_, _) =>
        {
            RefreshRawTimeline();
            var back = new Button { Content = "← Voltar à lista", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Left };
            back.Click += (_, _) => RefreshHistory();
            _histList.Children.Insert(0, back);
        };
        _histList.Children.Add(raw);
    }

    private void ShowArchivedBranch(ConversationBranch branch)
    {
        _histList.Children.Clear();
        var back = new Button { Content = "← Voltar ao Histórico", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Left };
        back.Click += (_, _) => RefreshHistory();
        _histList.Children.Add(back);

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2),
            Background = Pal.B(Pal.AccentSoft),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = "Versão anterior", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Gold) }
        };
        _histList.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = $"Ramo de {branch.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm}", FontSize = 17, FontWeight = FontWeight.SemiBold }, badge } });

        foreach (var c in branch.Turns)
        {
            if (c.Role == "user")
                _histList.Children.Add(new Border
                {
                    Background = Pal.B(Pal.UserBubbleBg),
                    BorderBrush = Pal.B(Pal.UserBubbleBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14, 14, 4, 14),
                    Padding = new Thickness(14, 10),
                    MaxWidth = 600,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Child = UserText(c.Text)
                });
            else _histList.Children.Add(BuildAssistantBubble(c.Text, c.SentPayload));
        }
    }

    private void ShowEngagement(PcStore.Engagement g, bool showChanges)
    {
        var store = AppSession.Store;
        var chat = store.ReadEngagementChat(g);
        var changes = ChangesOf(g, chat);

        _histList.Children.Clear();
        var back = new Button { Content = "← Atendimentos", Classes = { "ghost" } };
        back.Click += (_, _) => RefreshHistory();
        var pdf = new Button { Content = "Exportar PDF", Classes = { "ghost" } };
        pdf.Click += async (_, _) =>
        {
            if (chat.Count == 0) { SetStatus("Este atendimento não tem conversa para exportar."); return; }
            pdf.IsEnabled = false;
            SetStatus("Gerando o PDF…", true);
            try
            {
                var r = await ChatExport.ExportAsync(chat, $"{AppSession.Machine.Hostname}_atendimento{g.Number}", AppSession.Machine.MachineId);
                string file = r.Pdf ?? r.Html;
                SetStatus(r.Pdf != null ? "PDF salvo em data\\exportar." : (r.Note ?? "Exportado em HTML."));
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); } catch { }
            }
            catch (Exception ex) { SetStatus("Falha ao exportar: " + ex.Message); }
            finally { pdf.IsEnabled = true; }
        };
        var reopen = new Button { Content = "Reabrir e continuar", Classes = { "primary" }, Margin = new Thickness(0, 0, 8, 0), IsVisible = !g.Current };
        reopen.Click += (_, _) => ConfirmReopen(g);
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Children = { reopen, pdf } };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(rightBtns, 2);
        bar.Children.Add(back); bar.Children.Add(rightBtns);
        _histList.Children.Add(bar);
        _histList.Children.Add(new TextBlock { Text = $"Atendimento #{g.Number} · {g.Status}", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock { Text = $"Início em {g.Start:dd/MM/yyyy HH:mm}", Classes = { "muted" } });

        var tabChat = new Avalonia.Controls.Primitives.ToggleButton { Content = $"Conversa ({chat.Count})", Classes = { "seg" }, IsChecked = !showChanges };
        var tabChg = new Avalonia.Controls.Primitives.ToggleButton { Content = $"Mudanças no PC ({changes.Count})", Classes = { "seg" }, IsChecked = showChanges };
        tabChat.Click += (_, _) => ShowEngagement(g, false);
        tabChg.Click += (_, _) => ShowEngagement(g, true);
        _histList.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 4), Children = { tabChat, tabChg } });

        if (!showChanges)
        {
            if (chat.Count == 0) _histList.Children.Add(new TextBlock { Text = "Sem mensagens neste atendimento.", Classes = { "muted" } });
            foreach (var c in chat)
            {
                if (c.Role == "user")
                    _histList.Children.Add(new Border
                    {
                        Background = Pal.B(Pal.UserBubbleBg),
                        BorderBrush = Pal.B(Pal.UserBubbleBorder),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(14, 14, 4, 14),
                        Padding = new Thickness(14, 10),
                        MaxWidth = 600,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Child = UserText(c.Text) // Mascara senhas no historico
                    });
                else _histList.Children.Add(BuildAssistantBubble(c.Text));
            }
            return;
        }

        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" },
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = "Alterações registradas pela IA e ações executadas pelo Gênio."
        });
        if (changes.Count == 0) _histList.Children.Add(new TextBlock { Text = "Nenhuma mudança registrada neste atendimento.", Margin = new Thickness(0, 6, 0, 0) });
        foreach (var c in changes)
        {
            var body = new StackPanel { Spacing = 2 };
            body.Children.Add(new TextBlock { Text = c.What, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, FontSize = 13 });
            if (c.Undo.Length > 0) body.Children.Add(new TextBlock { Text = "Como desfazer: " + c.Undo, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            body.Children.Add(new TextBlock { Text = $"{c.Ts:dd/MM HH:mm} · {c.Source}", Classes = { "muted" }, FontSize = 11 });
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var bar2 = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = Pal.B(Pal.Teal) };
            body.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(body, 1);
            row.Children.Add(bar2); row.Children.Add(body);
            _histList.Children.Add(new Border { Padding = new Thickness(0, 6), BorderBrush = Pal.B(Pal.Hairline), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
        }
    }

    private static readonly Regex ChangesBlock = new(@"```mudancas[ \t]*\r?\n(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private List<ChangeItem> ChangesOf(PcStore.Engagement g, List<ChatEntry> chat)
    {
        var res = new List<ChangeItem>();
        foreach (var c in chat.Where(c => c.Role == "ia"))
            foreach (Match m in ChangesBlock.Matches(c.Text))
                foreach (var raw in m.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string line = raw.TrimStart('-', '*', '•', ' ').Trim();
                    if (line.Length == 0) continue;
                    int bar = line.IndexOf('|');
                    res.Add(bar < 0 ? new ChangeItem(c.Ts, line, "", "relatado pela IA")
                                    : new ChangeItem(c.Ts, line[..bar].Trim(), line[(bar + 1)..].Trim(), "relatado pela IA"));
                }
        foreach (var t in AppSession.Store.ReadTimeline().Where(t => t.Kind == "acao" && t.Ts >= g.Start && t.Ts <= g.End && t.Text.StartsWith("Processo ")))
            res.Add(new ChangeItem(t.Ts, t.Text, "reabra o programa, se necessário", "feito pelo Gênio"));
        return res.OrderBy(c => c.Ts).ToList();
    }

    private void ConfirmNewEngagement()
    {
        if (_engine?.Busy == true) { SetStatus("Aguarde a resposta atual (ou clique em PARAR) antes de encerrar o atendimento."); return; }
        var cur = AppSession.Store.CurrentEngagement();
        var card = DialogHeader("Encerrar este atendimento?",
            $"O Atendimento #{cur?.Number} é dado como concluído e fica salvo no histórico. Um atendimento novo, do zero, começa agora.");
        card.Spacing = 12;
        var yes = new Button { Content = "Encerrar e abrir um novo", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) =>
        {
            HideOverlay();
            _ = StartNewEngagementAsync();
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private async Task StartNewEngagementAsync()
    {
        SetStatus("Preparando um novo atendimento…", true);
        try { if (_engine != null) await _engine.DisposeAsync(); } catch { }
        _engine = null;
        int n = AppSession.Store.StartNewEngagement();
        AppSession.Conversations?.ClearForNewEngagement();
        AppSession.Cost.ResetProblem();
        RefreshCostFooter();
        ResetChatView();
        ShowBanner($"Novo atendimento · #{n}", "Conversa nova. O atendimento anterior está no histórico deste PC.", Pal.Teal, withHistory: true);
        await StartEngineAsync();
        SetStatus($"Atendimento #{n} iniciado.");
    }

    private void ResetChatView()
    {
        CancelAllSubs();
        _queue.Clear();
        _stopped = false;
        _longOffered = false;
        _visibleTurnCounter = 0;
        _stopBanner.IsVisible = false;
        _undoBar.IsVisible = false;
        _chatPanel.Children.Clear();
        _chatPanel.Children.Add(_banner);
        _chatPanel.Children.Add(_stopBanner);
        _chatPanel.Children.Add(_undoBar);
        _welcome = BuildWelcome();
        _chatPanel.Children.Add(_welcome);
        _chatRestored = false;
        _contextSent = false;
        _resumeText = null;
        _turnInFlight = false;
        _engineDead = false;
    }

    private void ConfirmReopen(PcStore.Engagement g)
    {
        if (_engine?.Busy == true) { SetStatus("Aguarde a resposta atual (ou clique em PARAR) antes de reabrir outro atendimento."); return; }
        var cur = AppSession.Store.CurrentEngagement();
        var card = DialogHeader($"Reabrir o Atendimento #{g.Number}?",
            $"A conversa volta para a tela e a IA continua com o contexto. O Atendimento #{cur?.Number} fica pausado no histórico.");
        card.Spacing = 12;
        var yes = new Button { Content = "Reabrir e continuar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => { HideOverlay(); _ = ReopenEngagementAsync(g); };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private async Task ReopenEngagementAsync(PcStore.Engagement g)
    {
        SetStatus($"Reabrindo o atendimento #{g.Number}…", true);
        try { if (_engine != null) await _engine.DisposeAsync(); } catch { }
        _engine = null;
        string? conv = AppSession.Store.ReopenEngagement(g.Number);
        ResetChatView();
        RestoreChat();
        _resumeText = "ATENDIMENTO REABERTO: continue a partir do que já foi feito:\n"
                      + AppSession.Store.BuildEngagementSummary(g.Number);
        ShowBanner($"Atendimento #{g.Number} reaberto",
            conv != null ? "A IA continua a conversa de onde parou." : "Não encontrei a conversa original; a IA continua a partir do resumo.",
            Pal.Gold, withHistory: true);
        ShowTab(true);
        await StartEngineAsync();
        SetStatus($"Atendimento #{g.Number} reaberto.");
    }
}
