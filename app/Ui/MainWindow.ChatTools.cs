using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Ferramentas do chat: remontar a conversa guardada, copiar, editar e exportar em PDF.</summary>
public sealed partial class MainWindow
{
    private Button? _exportBtn;
    private bool _chatRestored;
    private StackPanel? _liveCardPanel;

    private static Button SmallBtn(string text, string tip)
    {
        var b = new Button
        {
            Content = text, Classes = { "ghost" }, Padding = new Thickness(8, 2), FontSize = 11, MinHeight = 0, Opacity = 0.75,
        };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private async Task CopyAsync(string text)
    {
        try
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) { await cb.SetTextAsync(text); SetStatus("Copiado para a área de transferência."); }
        }
        catch { SetStatus("Não consegui copiar."); }
    }

    /// <summary>Linha "Copiar" (e "Editar", nas mensagens do técnico) sob cada bolha.</summary>
    private Control BubbleActions(string text, bool user)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var copy = SmallBtn("Copiar", "Copiar o texto desta mensagem");
        copy.Click += async (_, _) => await CopyAsync(text);
        row.Children.Add(copy);
        if (user)
        {
            var edit = SmallBtn("Editar", "Trazer o texto de volta para a caixa, ajustar e enviar de novo");
            edit.Click += (_, _) =>
            {
                _input.Text = text; _input.Focus(); _input.CaretIndex = text.Length;
                SetStatus("Ajuste o texto e envie de novo (a conversa segue, é uma nova mensagem).");
            };
            row.Children.Add(edit);
            var learn = SmallBtn("Lembrar", "Guardar como regra para os próximos atendimentos");
            learn.Click += (_, _) => ShowRuleDialog(text);
            row.Children.Add(learn);
        }
        return row;
    }

    private void AddAssistantBubble(string text) => _chatPanel.Children.Add(BuildAssistantBubble(text));

    /// <summary>Bolha completa da IA (usada ao remontar o histórico).</summary>
    private Control BuildAssistantBubble(string text)
    {
        var logoHost = new Grid { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top }; logoHost.Children.Add(new Logo());
        var card = new Border
        {
            Background = Pal.B("#10151D"), BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4), Padding = new Thickness(14, 10), MaxWidth = 760,
            Child = new StackPanel { Spacing = 6, Children = { MarkdownLite.Build(text), BubbleActions(text, false) } }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Left };
        card.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(card, 1);
        row.Children.Add(logoHost); row.Children.Add(card);
        return row;
    }

    /// <summary>Remonta na tela a conversa do atendimento em andamento (guardada em chat.jsonl).</summary>
    private int RestoreChat()
    {
        var cur = AppSession.Store.CurrentEngagement();
        var chat = cur == null ? new List<ChatEntry>() : AppSession.Store.ReadEngagementChat(cur);
        int seeded = chat.Count(c => c.Legacy);
        if (chat.Count == 0 || _chatRestored) return 0;
        _chatRestored = true;
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        if (seeded > 0)
            _chatPanel.Children.Add(new TextBlock { Text = "Conversa recuperada do histórico do atendimento (mensagens longas aparecem resumidas, pois foram feitas numa versão anterior).", Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        foreach (var m in chat)
        {
            if (m.Role == "user") AddUserBubble(m.Text); else AddAssistantBubble(m.Text);
        }
        ScrollEnd();
        return chat.Count;
    }

    private async Task ExportChatAsync()
    {
        var cur = AppSession.Store.CurrentEngagement();
        var chat = cur == null ? new List<ChatEntry>() : AppSession.Store.ReadEngagementChat(cur);
        int seeded = chat.Count(c => c.Legacy);
        if (chat.Count == 0) { SetStatus("Ainda não há conversa para exportar."); return; }
        if (_exportBtn != null) _exportBtn.IsEnabled = false;
        SetStatus("Gerando o PDF da conversa…", true);
        try
        {
            var r = await ChatExport.ExportAsync(chat, AppSession.Machine.Hostname, AppSession.Machine.MachineId);
            string file = r.Pdf ?? r.Html;
            SetStatus(r.Pdf != null ? "PDF salvo em Dados\\exportar." : (r.Note ?? "Exportado em HTML."));
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); } catch { }
            AppSession.Store.Log("acao", "Conversa exportada: " + Path.GetFileName(file));
        }
        catch (Exception ex) { SetStatus("Falha ao exportar: " + ex.Message); }
        finally { if (_exportBtn != null) _exportBtn.IsEnabled = true; }
    }

    // ================= regras do técnico =================
    private readonly List<string> _newRules = new();
    private static readonly System.Text.RegularExpressions.Regex RuleBlock =
        new(@"```regra[ \t]*\r?\n?(.*?)(```|$)", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Tira os blocos ```regra do texto exibido (a IA os escreve para propor aprendizado) e devolve as propostas.</summary>
    private static List<string> ExtractRules(ref string text)
    {
        var found = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in RuleBlock.Matches(text))
        {
            string r = m.Groups[1].Value.Trim().TrimStart('-', '*', ' ').Trim();
            if (m.Groups[2].Value == "```" && r.Length >= 5) found.Add(r);
        }
        text = RuleBlock.Replace(text, "").TrimEnd();
        return found;
    }

    private static string StripRules(string text) => TaskBlock.Replace(RuleBlock.Replace(text, ""), "").TrimEnd();

    private void SaveRule(string text)
    {
        var r = Rules.Add(text);
        if (r == null) { SetStatus("Essa regra já existe (ou está vazia)."); return; }
        _newRules.Add(r.Text);
        AppSession.Store.Log("nota", "Regra do técnico adicionada: " + PcStore.Trunc(r.Text, 160));
        SetStatus("Regra guardada: vale para todos os PCs e atendimentos.");
    }

    /// <summary>Cartão "posso lembrar disto?" sob a resposta em que a IA propôs uma regra.</summary>
    private Control RuleSuggestion(string rule)
    {
        var txt = new TextBlock { Text = rule, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        var title = new TextBlock { Text = "Aprender esta regra para os próximos atendimentos?", FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Pal.B(Pal.Gold) };
        var yes = new Button { Content = "Lembrar", Classes = { "primary" }, Padding = new Thickness(12, 4), FontSize = 12 };
        var edit = new Button { Content = "Ajustar…", Classes = { "ghost" }, Padding = new Thickness(12, 4), FontSize = 12 };
        var no = new Button { Content = "Ignorar", Classes = { "ghost" }, Padding = new Thickness(12, 4), FontSize = 12 };
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Background = Pal.B("#17130A"), BorderBrush = Pal.B("#5A4616"), BorderThickness = new Thickness(1) };
        yes.Click += (_, _) => { SaveRule(rule); box.IsVisible = false; };
        no.Click += (_, _) => box.IsVisible = false;
        edit.Click += (_, _) => ShowRuleDialog(rule, () => box.IsVisible = false);
        box.Child = new StackPanel { Spacing = 6, Children = { title, txt, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { yes, edit, no } } } };
        return box;
    }

    /// <summary>Editar o texto da regra e guardar (usado por "Lembrar" nas suas mensagens e por "Ajustar…").</summary>
    private void ShowRuleDialog(string initial, Action? onSaved = null)
    {
        var card = DialogHeader("Guardar como regra", "Escreva a regra de forma geral e direta (ex.: \"Instale sempre o driver oficial do fabricante, nunca o genérico do Windows\"). Ela valerá para todos os PCs e atendimentos.");
        card.Spacing = 10;
        var tb = new TextBox { Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 200 };
        var save = new Button { Content = "Guardar regra", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) => { SaveRule(tb.Text ?? ""); HideOverlay(); onSaved?.Invoke(); };
        cancel.Click += (_, _) => HideOverlay();
        card.Children.Add(tb); card.Children.Add(save); card.Children.Add(cancel);
        ShowOverlay(card);
    }

    /// <summary>Lista das regras: ligar/desligar, apagar e adicionar.</summary>
    private void ShowRulesDialog()
    {
        var card = DialogHeader("Regras do técnico", "A IA segue estas regras em todo atendimento, em qualquer PC. Ficam em Dados\\regras.json, no pendrive.");
        card.Spacing = 8;
        var list = new StackPanel { Spacing = 6 };
        void Fill()
        {
            list.Children.Clear();
            var all = Rules.Load();
            if (all.Count == 0) list.Children.Add(new TextBlock { Text = "Nenhuma regra ainda. Use \"Lembrar\" numa mensagem sua ou aceite as que a IA propuser.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            foreach (var r in all)
            {
                var rr = r;
                var on = new CheckBox { IsChecked = r.Enabled, VerticalAlignment = VerticalAlignment.Top };
                on.Click += (_, _) => Rules.SetEnabled(rr.Id, on.IsChecked == true);
                ToolTip.SetTip(on, "Ligada: a IA obedece");
                var t = new TextBlock { Text = r.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
                var del = new Button { Content = "Apagar", Classes = { "ghost" }, Padding = new Thickness(8, 2), FontSize = 11 };
                del.Click += (_, _) => { Rules.Remove(rr.Id); Fill(); };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                Grid.SetColumn(t, 1); Grid.SetColumn(del, 2);
                row.Children.Add(on); row.Children.Add(t); row.Children.Add(del);
                list.Children.Add(row);
            }
        }
        Fill();
        var add = new TextBox { Watermark = "Nova regra…", AcceptsReturn = false };
        var addBtn = new Button { Content = "Adicionar", Classes = { "primary" } };
        addBtn.Click += (_, _) => { SaveRule(add.Text ?? ""); add.Text = ""; Fill(); };
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        addBtn.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(add); addRow.Children.Add(addBtn);
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => HideOverlay();
        card.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320 });
        card.Children.Add(addRow); card.Children.Add(close);
        ShowOverlay(card);
    }
}
