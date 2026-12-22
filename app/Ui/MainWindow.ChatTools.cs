using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Ferramentas do chat: acoes na bolha do usuario (Editar pergunta, Voltar para aqui, Copiar, Lembrar),
/// cartao de aprovacao unico para blocos ```acao JSON, reversao canonica, colapso > 120 palavras,
/// visualizacao do payload enviado e regras do tecnico.
/// </summary>
public sealed partial class MainWindow
{
    private Button? _exportBtn;
    private bool _chatRestored;
    private StackPanel? _liveCardPanel;

    private sealed record ProposedAction(
        string Tool,
        string Target,
        string What,
        string Risk,
        bool Reversible,
        bool RequiresAdmin,
        string Command);

    private static Button SmallBtn(string text, string tip)
    {
        var b = new Button
        {
            Content = text,
            Classes = { "subtle" },
            Padding = new Thickness(7, 2),
            FontSize = 11,
            MinHeight = 0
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

    /// <summary>Acoes sob cada bolha: Copiar, e para usuario Editar pergunta / Voltar para aqui / Lembrar.</summary>
    private Control BubbleActions(string text, bool user, int turnIndex = -1, string? sentPayload = null)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };

        var copy = SmallBtn("Copiar", "Copiar o texto desta mensagem");
        copy.Click += async (_, _) => await CopyAsync(text);
        row.Children.Add(copy);

        if (user)
        {
            var edit = SmallBtn("Editar pergunta", "Trazer esta pergunta de volta para a caixa para corrigir e reenviar");
            edit.Click += (_, _) =>
            {
                if (turnIndex >= 0 && AppSession.Conversations != null)
                {
                    var turns = AppSession.Conversations.ActiveBranch.Turns;
                    if (turnIndex < turns.Count && string.Equals(turns[turnIndex].Role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        var (oldText, _) = AppSession.Conversations.EditUserTurn(turnIndex);
                        _input.Text = oldText;
                        _input.Focus();
                        _input.CaretIndex = oldText.Length;
                        ReloadActiveBranchView();
                        ShowUndoBar();
                        SetStatus("Pergunta pronta para edição. A versão anterior ficou arquivada no histórico.");
                        return;
                    }
                }
                _input.Text = text;
                _input.Focus();
                _input.CaretIndex = text.Length;
                SetStatus("Ajuste o texto e envie novamente.");
            };
            row.Children.Add(edit);

            var rewind = SmallBtn("Voltar para aqui", "Restaurar a conversa exatamente até esta pergunta (arquiva o restante no Histórico)");
            rewind.Click += (_, _) =>
            {
                if (turnIndex >= 0 && AppSession.Conversations != null && AppSession.Conversations.RewindToTurn(turnIndex))
                {
                    ReloadActiveBranchView();
                    ShowUndoBar();
                    SetStatus("Conversa restaurada para esta pergunta.");
                }
                else
                {
                    SetStatus("Não foi possível voltar para esta pergunta.");
                }
            };
            row.Children.Add(rewind);

            var learn = SmallBtn("Lembrar", "Guardar como regra permanente para os próximos atendimentos");
            learn.Click += (_, _) => ShowRuleDialog(text);
            row.Children.Add(learn);
        }
        else if (!string.IsNullOrWhiteSpace(sentPayload))
        {
            var sentBtn = SmallBtn("Ver o que foi enviado", "Exibir o texto exato (já sanitizado) enviado ao modelo neste turno");
            sentBtn.Click += (_, _) => ShowSentPayloadOverlay(sentPayload);
            row.Children.Add(sentBtn);
        }

        return row;
    }

    private void ShowSentPayloadOverlay(string payload)
    {
        var card = DialogHeader("O que foi enviado para a IA", "Conteúdo já sanitizado (senhas, chaves, tokens, e-mails, CPFs e caminhos de usuário mascarados).");
        card.Spacing = 10;
        var box = new Border
        {
            Background = Pal.B(Pal.CodeBg),
            BorderBrush = Pal.B(Pal.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new SelectableTextBlock
                {
                    Text = payload,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Pal.B(Pal.Text)
                }
            }
        };
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => HideOverlay();
        card.Children.Add(box);
        card.Children.Add(close);
        ShowOverlay(card);
    }

    /// <summary>Respostas com mais de 120 palavras recolhem detalhes extras com botao "Ver detalhes".</summary>
    private Control BuildAssistantBody(string text, string? sentPayload)
    {
        int words = MarkdownLite.CountWords(text);
        if (words <= 120)
            return MarkdownLite.Build(text);

        // Extrai resumo inicial (ate 3 primeiras linhas nao vazias ou ~70 palavras)
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var previewLines = new List<string>();
        int previewWords = 0;
        foreach (var l in lines)
        {
            if (previewLines.Count >= 5 || previewWords >= 65) break;
            if (string.IsNullOrWhiteSpace(l) && previewLines.Count == 0) continue;
            previewLines.Add(l);
            previewWords += MarkdownLite.CountWords(l);
        }
        string previewMd = string.Join("\n", previewLines).Trim();
        if (string.IsNullOrWhiteSpace(previewMd)) previewMd = text[..Math.Min(320, text.Length)] + "…";

        var previewCtrl = MarkdownLite.Build(previewMd);
        var fullCtrl = MarkdownLite.Build(text);
        fullCtrl.IsVisible = false;

        var host = new StackPanel { Spacing = 8 };
        host.Children.Add(previewCtrl);
        host.Children.Add(fullCtrl);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var toggle = new Button { Content = "Ver detalhes", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(10, 4), MinHeight = 0 };
        var payloadBtn = new Button { Content = "Ver o que foi enviado", Classes = { "subtle" }, FontSize = 11.5, Padding = new Thickness(8, 4), MinHeight = 0, IsVisible = false };
        payloadBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(sentPayload)) ShowSentPayloadOverlay(sentPayload);
        };

        toggle.Click += (_, _) =>
        {
            bool expand = !fullCtrl.IsVisible;
            previewCtrl.IsVisible = !expand;
            fullCtrl.IsVisible = expand;
            toggle.Content = expand ? "Recolher detalhes" : "Ver detalhes";
            if (!string.IsNullOrWhiteSpace(sentPayload))
                payloadBtn.IsVisible = expand;
        };

        actionsRow.Children.Add(toggle);
        actionsRow.Children.Add(payloadBtn);
        host.Children.Add(actionsRow);
        return host;
    }

    private void AddAssistantBubble(string text, string? sentPayload = null) =>
        _chatPanel.Children.Add(BuildAssistantBubble(text, sentPayload));

    private Control BuildAssistantBubble(string text, string? sentPayload = null)
    {
        var actions = ExtractActions(ref text);
        var logoHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top };
        logoHost.Children.Add(new Logo());

        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BuildAssistantBody(text, sentPayload),
                BubbleActions(text, false, sentPayload: sentPayload)
            }
        };
        foreach (var act in actions) content.Children.Add(BuildApprovalCard(act));

        var card = new Border
        {
            Background = Pal.B(Pal.AiBubbleBg),
            BorderBrush = Pal.B(Pal.AiBubbleBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(14, 11),
            Child = content
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Stretch };
        card.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(card, 1);
        row.Children.Add(logoHost);
        row.Children.Add(card);
        return row;
    }

    // ================= cartoes de aprovacao ```acao JSON =================
    private static readonly Regex ActionBlock =
        new(@"```acao[ \t]*\r?\n(.*?)(```|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string StripActions(string text) => ActionBlock.Replace(text, "").TrimEnd();

    private static List<ProposedAction> ExtractActions(ref string text)
    {
        var list = new List<ProposedAction>();
        foreach (Match m in ActionBlock.Matches(text))
        {
            if (m.Groups[2].Value != "```") continue;
            string raw = m.Groups[1].Value.Trim();
            if (raw.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                string tool = GetStr(root, "tool", "genio_comando_livre");
                string target = GetStr(root, "target", "Sistema");
                string what = GetStr(root, "what", "Executar alteração proposta");
                string risk = GetStr(root, "risk", "medio");
                bool reversible = root.TryGetProperty("reversible", out var rv) && rv.ValueKind == JsonValueKind.True;
                bool reqAdmin = root.TryGetProperty("requiresAdmin", out var ra) && ra.ValueKind == JsonValueKind.True;
                string cmd = GetStr(root, "command", "");
                list.Add(new ProposedAction(tool, target, what, risk, reversible, reqAdmin, cmd));
            }
            catch (Exception ex)
            {
                Paths.Log("acao parse: " + ex.Message);
            }
        }
        text = ActionBlock.Replace(text, "").TrimEnd();
        return list;
    }

    private static string GetStr(JsonElement obj, string prop, string fallback)
    {
        if (obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString()?.Trim() ?? fallback;
        return fallback;
    }

    private Control BuildApprovalCard(ProposedAction a)
    {
        bool highRisk = a.Risk.Equals("alto", StringComparison.OrdinalIgnoreCase) || a.Risk.Equals("high", StringComparison.OrdinalIgnoreCase);
        var spec = ToolPolicy.ResolveSpec(a.Tool, a.Command);
        bool reversible = a.Reversible && spec.Reversible != ReversibleKind.None;

        var riskColor = highRisk ? Pal.Bad : a.Risk.Equals("baixo", StringComparison.OrdinalIgnoreCase) ? Pal.Ok : Pal.Warn;
        var card = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(12, 10),
            Background = Pal.B(highRisk ? Pal.BadSoft : Pal.Elevated),
            BorderBrush = Pal.B(highRisk ? Pal.Bad : Pal.Border),
            BorderThickness = new Thickness(1)
        };

        var stack = new StackPanel { Spacing = 6 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = "Ação sugerida", FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
        head.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1),
            Background = Pal.B(Pal.Bg),
            BorderBrush = Pal.B(riskColor),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = $"Risco {(highRisk ? "alto" : a.Risk.Equals("baixo", StringComparison.OrdinalIgnoreCase) ? "baixo" : "médio")}", FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(riskColor) }
        });
        head.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1),
            Background = Pal.B(Pal.Bg),
            BorderBrush = Pal.B(reversible ? Pal.Teal : Pal.Warn),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = reversible ? "Dá para desfazer" : "Sem desfazer", FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(reversible ? Pal.Teal : Pal.Warn) }
        });
        stack.Children.Add(head);

        stack.Children.Add(new TextBlock { Text = a.What, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(InfoRow("Onde", a.Target));
        if (a.RequiresAdmin && !AppSession.Machine.IsAdmin)
            stack.Children.Add(InfoRow("Permissão", "Requer elevação (auxiliar GenioHelper)"));

        if (!string.IsNullOrWhiteSpace(a.Command))
        {
            // Comando recolhido (aberto em risco alto, para o técnico ler antes de executar).
            var cmdBox = new Border
            {
                IsVisible = highRisk,
                Background = Pal.B(Pal.CodeBg),
                BorderBrush = Pal.B(Pal.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 6),
                Child = new SelectableTextBlock
                {
                    Text = FormatCommand(a.Command),
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Pal.B(Pal.CodeText)
                }
            };
            var toggle = SmallBtn(highRisk ? "▾ Ocultar comando" : "▸ Ver comando técnico", "Mostra o PowerShell que será executado");
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Click += (_, _) =>
            {
                cmdBox.IsVisible = !cmdBox.IsVisible;
                toggle.Content = cmdBox.IsVisible ? "▾ Ocultar comando" : "▸ Ver comando técnico";
            };
            stack.Children.Add(toggle);
            stack.Children.Add(cmdBox);
        }

        var resultArea = new StackPanel { Spacing = 6, IsVisible = false };
        var applyBtn = new Button
        {
            Content = "Executar",
            Classes = { highRisk ? "danger" : "primary" },
            Padding = new Thickness(14, 5),
            FontSize = 12,
            IsEnabled = !Paths.IsReadOnly
        };
        var cancelBtn = new Button { Content = "Cancelar", Classes = { "ghost" }, Padding = new Thickness(12, 5), FontSize = 12 };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { applyBtn, cancelBtn } };

        applyBtn.Click += async (_, _) =>
        {
            applyBtn.IsEnabled = false;
            cancelBtn.IsEnabled = false;
            applyBtn.Content = "Executando…";
            var res = await ExecuteApprovedActionAsync(a);
            btns.IsVisible = false;
            resultArea.IsVisible = true;
            resultArea.Children.Add(BuildAppliedActionFooter(a, res, spec.Reversible));
        };
        cancelBtn.Click += (_, _) =>
        {
            btns.IsVisible = false;
            resultArea.IsVisible = true;
            resultArea.Children.Add(new TextBlock { Text = "Cancelado pelo técnico.", Classes = { "muted" }, FontSize = 11.5 });
        };

        stack.Children.Add(btns);
        stack.Children.Add(resultArea);
        card.Child = stack;
        return card;
    }

    /// <summary>Só para exibição: quebra o comando em linhas após ';' e '|' fora de aspas. O texto executado não muda.</summary>
    private static string FormatCommand(string command)
    {
        var sb = new StringBuilder(command.Length + 64);
        char quote = '\0';
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            sb.Append(c);
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            bool pipe = c == '|' && (i + 1 >= command.Length || command[i + 1] != '|');
            if (c != ';' && !pipe) continue;
            while (i + 1 < command.Length && command[i + 1] == ' ') i++;
            sb.Append('\n');
            if (pipe) sb.Append("  ");
        }
        return sb.ToString();
    }

    private async Task<ToolExecResult> ExecuteApprovedActionAsync(ProposedAction a)
    {
        var journal = AppSession.Journal ??= new ActionJournal(AppSession.Machine.MachineId);
        var (epoch, turnId) = AppSession.Turn.BeginTurn();

        return await AppSession.Gate.ExecuteMutationAsync(
            epoch: epoch,
            turnId: turnId,
            journal: journal,
            machineId: AppSession.Machine.MachineId,
            toolName: a.Tool,
            targetKey: a.Target,
            description: a.What,
            risk: a.Risk,
            commandText: a.Command,
            stateBeforeJson: "{}",
            expectedAfterJson: "{}",
            runner: async (_, ct) =>
            {
                if (AppSession.Demo)
                {
                    await Task.Delay(350, ct);
                    return (true, "{\"demo\":true}", "Alteração simulada com sucesso.", "");
                }

                if (a.RequiresAdmin && !AppSession.Machine.IsAdmin)
                {
                    string reqPayload = JsonSerializer.Serialize(new { target = a.Target, what = a.What, command = a.Command });
                    var hreq = new HelperRequest(Guid.NewGuid().ToString("N")[..12], (int)epoch, turnId.ToString(), a.Tool, reqPayload);
                    var hres = await ElevatedHelperClient.ExecuteAsync(hreq, ct: ct);
                    return (hres.Ok, hres.StateAfterJson, hres.Ok ? hres.Output : (hres.Error ?? hres.Output), "");
                }

                if (!string.IsNullOrWhiteSpace(a.Command))
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{a.Command.Replace("\"", "\\\"")}\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    string outTxt = await p.StandardOutput.ReadToEndAsync(ct);
                    string errTxt = await p.StandardError.ReadToEndAsync(ct);
                    await p.WaitForExitAsync(ct);
                    return (p.ExitCode == 0, "{}", string.IsNullOrWhiteSpace(outTxt) ? errTxt : outTxt, "");
                }

                return (false, "{}", "Nenhum comando executável fornecido.", "");
            },
            onInvalidateCache: cats => AppSession.Conversations?.InvalidateCategories(cats));
    }

    private Control BuildAppliedActionFooter(ProposedAction a, ToolExecResult res, ReversibleKind kind)
    {
        var panel = new StackPanel { Spacing = 5 };
        if (!res.Success)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Não executado: " + (res.Error ?? res.Output),
                Foreground = Pal.B(Pal.Bad),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }

        AppSession.Turn.MarkActionExecuted(_lastTurnEpoch, _lastTurnId);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = "Executado.", Foreground = Pal.B(Pal.Ok), FontWeight = FontWeight.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });

        bool canRevert = kind is ReversibleKind.Service or ReversibleKind.StartupItem or ReversibleKind.RegistryKey or ReversibleKind.QuarantineFile
                         && !string.IsNullOrWhiteSpace(res.ActionId);
        if (canRevert)
        {
            var revBtn = new Button { Content = "Reverter alteração", Classes = { "ghost" }, FontSize = 11.5, Padding = new Thickness(9, 3), MinHeight = 0 };
            revBtn.Click += (_, _) => ConfirmRevertAction(res.ActionId!, a.Target, revBtn);
            row.Children.Add(revBtn);
        }

        panel.Children.Add(row);
        if (!string.IsNullOrWhiteSpace(res.Output))
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 260,
                Content = new SelectableTextBlock { Text = PcStore.Trunc(res.Output.Trim(), 6000), Classes = { "muted", "mono" }, FontSize = 11, TextWrapping = TextWrapping.Wrap }
            });
        return panel;
    }

    private void ConfirmRevertAction(string actionId, string target, Button triggerBtn)
    {
        var card = DialogHeader("Reverter esta alteração?",
            $"O Gênio vai verificar o estado atual de \"{target}\" e só reverter se ele coincidir com o estado registrado após a aplicação.");
        card.Spacing = 12;
        var yes = new Button { Content = "Confirmar reversão", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += async (_, _) =>
        {
            HideOverlay();
            triggerBtn.IsEnabled = false;
            SetStatus($"Revertendo \"{target}\"…", true);
            var journal = AppSession.Journal ??= new ActionJournal(AppSession.Machine.MachineId);
            var reverter = new ActionReverter(journal, new WindowsSystemStateAdapter());
            var result = await reverter.RevertBatchAsync(new[] { actionId }, AppSession.Machine.MachineId, AppSession.Turn.SessionEpoch, AppSession.Turn.TurnId);
            if (result.AllSucceeded)
            {
                triggerBtn.Content = "Revertida";
                SetStatus($"Alteração em \"{target}\" revertida com sucesso.");
            }
            else
            {
                triggerBtn.IsEnabled = true;
                AddNotice("Reversão interrompida", result.StopReason ?? "Estado atual diverge do esperado.", true);
                SetStatus("Não foi possível reverter a alteração.");
            }
        };
        no.Click += (_, _) => HideOverlay();
        card.Children.Add(yes);
        card.Children.Add(no);
        ShowOverlay(card);
    }

    private int RestoreChat()
    {
        var cur = AppSession.Store.CurrentEngagement();
        var chat = cur == null ? new List<ChatEntry>() : AppSession.Store.ReadEngagementChat(cur);
        int seeded = chat.Count(c => c.Legacy);
        if (chat.Count == 0 || _chatRestored) return 0;
        _chatRestored = true;
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        if (seeded > 0)
            _chatPanel.Children.Add(new TextBlock { Text = "Conversa recuperada do histórico do atendimento.", Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        foreach (var m in chat)
        {
            if (m.Role == "user") AddUserBubble(m.Text);
            else AddAssistantBubble(m.Text);
        }
        ScrollEnd();
        return chat.Count;
    }

    private async Task ExportChatAsync()
    {
        var cur = AppSession.Store.CurrentEngagement();
        var chat = cur == null ? new List<ChatEntry>() : AppSession.Store.ReadEngagementChat(cur);
        if (chat.Count == 0) { SetStatus("Ainda não há conversa para exportar."); return; }
        if (_exportBtn != null) _exportBtn.IsEnabled = false;
        SetStatus("Gerando o PDF da conversa…", true);
        try
        {
            var r = await ChatExport.ExportAsync(chat, AppSession.Machine.Hostname, AppSession.Machine.MachineId);
            string file = r.Pdf ?? r.Html;
            SetStatus(r.Pdf != null ? "PDF salvo em data\\exportar." : (r.Note ?? "Exportado em HTML."));
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); } catch { }
            AppSession.Store.Log("acao", "Conversa exportada: " + Path.GetFileName(file));
        }
        catch (Exception ex) { SetStatus("Falha ao exportar: " + ex.Message); }
        finally { if (_exportBtn != null) _exportBtn.IsEnabled = true; }
    }

    // ================= regras do tecnico =================
    private readonly List<string> _newRules = new();
    private static readonly Regex RuleBlock =
        new(@"```regra[ \t]*\r?\n?(.*?)(```|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static List<string> ExtractRules(ref string text)
    {
        var found = new List<string>();
        foreach (Match m in RuleBlock.Matches(text))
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

    private Control RuleSuggestion(string rule)
    {
        var txt = new TextBlock { Text = rule, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        var title = new TextBlock { Text = "Aprender esta regra para os próximos atendimentos?", FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Pal.B(Pal.Gold) };
        var yes = new Button { Content = "Lembrar", Classes = { "primary" }, Padding = new Thickness(12, 4), FontSize = 12 };
        var edit = new Button { Content = "Ajustar…", Classes = { "ghost" }, Padding = new Thickness(12, 4), FontSize = 12 };
        var no = new Button { Content = "Ignorar", Classes = { "subtle" }, Padding = new Thickness(10, 4), FontSize = 12 };
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Background = Pal.B(Pal.AccentSoft), BorderBrush = Pal.B(Pal.Gold), BorderThickness = new Thickness(1) };
        yes.Click += (_, _) => { SaveRule(rule); box.IsVisible = false; };
        no.Click += (_, _) => box.IsVisible = false;
        edit.Click += (_, _) => ShowRuleDialog(rule, () => box.IsVisible = false);
        box.Child = new StackPanel { Spacing = 6, Children = { title, txt, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { yes, edit, no } } } };
        return box;
    }

    private void ShowRuleDialog(string initial, Action? onSaved = null)
    {
        var card = DialogHeader("Guardar como regra", "Escreva a regra de forma geral e direta. Ela valerá para todos os PCs e atendimentos.");
        card.Spacing = 10;
        var tb = new TextBox { Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 200 };
        var save = new Button { Content = "Guardar regra", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) => { SaveRule(tb.Text ?? ""); HideOverlay(); onSaved?.Invoke(); };
        cancel.Click += (_, _) => HideOverlay();
        card.Children.Add(tb);
        card.Children.Add(save);
        card.Children.Add(cancel);
        ShowOverlay(card);
    }

    private void ShowRulesDialog()
    {
        var card = DialogHeader("Regras do técnico", "A IA segue estas regras em todo atendimento. Ficam em data\\regras.json.");
        card.Spacing = 8;
        var list = new StackPanel { Spacing = 6 };
        void Fill()
        {
            list.Children.Clear();
            var all = Rules.Load();
            if (all.Count == 0) list.Children.Add(new TextBlock { Text = "Nenhuma regra ainda. Use \"Lembrar\" numa mensagem sua.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            foreach (var r in all)
            {
                var rr = r;
                var on = new CheckBox { IsChecked = r.Enabled, VerticalAlignment = VerticalAlignment.Top };
                on.Click += (_, _) => Rules.SetEnabled(rr.Id, on.IsChecked == true);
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
        addBtn.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(add); addRow.Children.Add(addBtn);
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => HideOverlay();
        card.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320 });
        card.Children.Add(addRow);
        card.Children.Add(close);
        ShowOverlay(card);
    }
}
