using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Histórico por atendimento (lista → conversa completa e mudanças feitas no PC) e "Novo atendimento".</summary>
public sealed partial class MainWindow
{
    private sealed record ChangeItem(DateTime Ts, string What, string Undo, string Source);

    // ================= lista de atendimentos =================
    private void RefreshHistory()
    {
        _histList.Children.Clear();
        var store = AppSession.Store; var m = AppSession.Machine;
        _histList.Children.Add(new TextBlock { Text = "Histórico deste PC", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
            Text = $"{m.Hostname} ({m.MachineId}) · guardado no pendrive em Dados\\pcs\\{m.MachineId}. Clique em um atendimento para ver a conversa e o que foi alterado no PC."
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
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = Pal.B(g.Current ? "#12301F" : "#1A2231"),
                Child = new TextBlock { Text = g.Status, FontSize = 11, Foreground = Pal.B(g.Current ? Pal.Ok : Pal.Muted) }
            };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, chip } };
            var sub = new TextBlock
            {
                Classes = { "muted" }, FontSize = 12,
                Text = $"{g.Start:dd/MM/yyyy HH:mm} · {msgs} pergunta(s) · {(changes == 0 ? "nenhuma mudança registrada" : changes + " mudança(s) no PC")}"
            };
            var card = new Border
            {
                Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(10), Background = Pal.B("#10151D"),
                BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel { Spacing = 3, Children = { head, sub } }
            };
            card.PointerEntered += (_, _) => card.Background = Pal.B("#161D29");
            card.PointerExited += (_, _) => card.Background = Pal.B("#10151D");
            var gg = g;
            card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) ShowEngagement(gg, false); };
            _histList.Children.Add(card);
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

    // ================= detalhe de um atendimento =================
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
            pdf.IsEnabled = false; SetStatus("Gerando o PDF…", true);
            try
            {
                var r = await ChatExport.ExportAsync(chat, $"{AppSession.Machine.Hostname}_atendimento{g.Number}", AppSession.Machine.MachineId);
                string file = r.Pdf ?? r.Html;
                SetStatus(r.Pdf != null ? "PDF salvo em Dados\\exportar." : (r.Note ?? "Exportado em HTML."));
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); } catch { }
            }
            catch (Exception ex) { SetStatus("Falha ao exportar: " + ex.Message); }
            finally { pdf.IsEnabled = true; }
        };
        var reopen = new Button { Content = "Reabrir e continuar", Classes = { "primary" }, Margin = new Thickness(0, 0, 8, 0), IsVisible = !g.Current };
        ToolTip.SetTip(reopen, "Volta a este atendimento com o contexto que a IA tinha");
        reopen.Click += (_, _) => ConfirmReopen(g);
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Children = { reopen, pdf } };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(rightBtns, 2); bar.Children.Add(back); bar.Children.Add(rightBtns);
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
                        Background = Pal.B("#2A2412"), BorderBrush = Pal.B("#5A4616"), BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(14, 10), MaxWidth = 620,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Child = new SelectableTextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#FFE9B8") }
                    });
                else _histList.Children.Add(BuildAssistantBubble(c.Text));
            }
            return;
        }

        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Text = "Alterações que a IA informou ter executado (campo \"mudanças\" ao fim de cada resposta) e ações feitas pelo próprio Gênio. A lista vem do relato da IA: confira no PC antes de dar como certo."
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
            body.Margin = new Thickness(10, 0, 0, 0); Grid.SetColumn(body, 1);
            row.Children.Add(bar2); row.Children.Add(body);
            _histList.Children.Add(new Border { Padding = new Thickness(0, 6), BorderBrush = Pal.B("#1C2432"), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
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

    // ================= novo atendimento =================
    private void ConfirmNewEngagement()
    {
        if (_engine?.Busy == true) { SetStatus("Aguarde a resposta atual (ou clique em Parar) antes de encerrar o atendimento."); return; }
        var cur = AppSession.Store.CurrentEngagement();
        var card = DialogHeader("Encerrar este atendimento?",
            $"O Atendimento #{cur?.Number} é dado como concluído e fica salvo no histórico. Se o problema voltar, você pode reabri-lo depois com o contexto que a IA tinha. Um atendimento novo, do zero, começa agora.");
        card.Spacing = 12;
        var forget = new CheckBox { Content = "Esquecer a senha mestra neste PC (recomendado ao sair do cliente)", FontSize = 12 };
        var yes = new Button { Content = "Encerrar e abrir um novo", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) =>
        {
            if (forget.IsChecked == true) { try { UnlockCache.Clear(AppSession.Machine.MachineId); } catch { } }
            HideOverlay(); _ = StartNewEngagementAsync();
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(forget); card.Children.Add(yes); card.Children.Add(no);
        ShowOverlay(card);
    }

    private async Task StartNewEngagementAsync()
    {
        SetStatus("Preparando um novo atendimento…", true);
        try { if (_engine != null) await _engine.DisposeAsync(); } catch { }
        _engine = null;
        int n = AppSession.Store.StartNewEngagement();
        ResetChatView();
        ShowBanner($"Novo atendimento · #{n}", "Conversa nova, sem memória da anterior. O atendimento anterior está no histórico deste PC e pode ser reaberto.", Pal.Teal, withHistory: true);
        await StartEngineAsync();
        SetStatus($"Atendimento #{n} iniciado.");
    }

    private void ResetChatView()
    {
        CancelAllSubs(); _queue.Clear(); _stopped = false; _longOffered = false;
        _chatPanel.Children.Clear();
        _chatPanel.Children.Add(_banner);
        _welcome = BuildWelcome();
        _chatPanel.Children.Add(_welcome);
        _chatRestored = false; _contextSent = false; _resumeText = null; _turnInFlight = false; _engineDead = false;
    }

    // ================= reabrir um atendimento antigo =================
    private void ConfirmReopen(PcStore.Engagement g)
    {
        if (_engine?.Busy == true) { SetStatus("Aguarde a resposta atual (ou clique em Parar) antes de reabrir outro atendimento."); return; }
        var cur = AppSession.Store.CurrentEngagement();
        var card = DialogHeader($"Reabrir o Atendimento #{g.Number}?",
            $"A conversa dele volta para a tela e a IA continua com o contexto que tinha na época. O Atendimento #{cur?.Number} fica pausado no histórico.");
        card.Spacing = 12;
        var yes = new Button { Content = "Reabrir e continuar", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => { HideOverlay(); _ = ReopenEngagementAsync(g); };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes); card.Children.Add(no);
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
        // se a conversa do agy não puder ser retomada, a IA recebe este resumo no primeiro envio
        _resumeText = "ATENDIMENTO REABERTO: o técnico tinha dado este atendimento como concluído, mas o problema voltou. Continue a partir do que já foi feito:\n"
                      + AppSession.Store.BuildEngagementSummary(g.Number);
        ShowBanner($"Atendimento #{g.Number} reaberto",
            conv != null ? "A IA continua a conversa de onde parou, com o contexto daquela época." : "Não encontrei a conversa original da IA; ela vai continuar a partir de um resumo do que foi feito.",
            Pal.Gold, withHistory: true);
        ShowTab(true);
        await StartEngineAsync();
        SetStatus($"Atendimento #{g.Number} reaberto.");
    }
}
