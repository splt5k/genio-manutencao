using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

// Cota da conta, escolha de modelo/esforço e diálogo "Conta e segurança".
public sealed partial class MainWindow
{
    // ---------- cota ----------
    private readonly StackPanel _quotaPanel = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private List<QuotaGroup>? _quota;
    private DispatcherTimer? _infoTimer;
    private bool _quotaBusy;

    private Control BuildQuotaCard()
    {
        _quotaPanel.Children.Add(new TextBlock { Text = "Cota: consultando…", Classes = { "muted" }, FontSize = 12 });
        return _quotaPanel;
    }

    private static string ShortGroup(string name) =>
        name.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase) ? "Gemini" : name.Replace(" models", "").Replace("Claude and GPT", "Claude e GPT");

    private static Color QuotaColor(double pct) => pct >= 40 ? Pal.Teal : pct >= 15 ? Pal.Warn : Pal.Bad;

    private async Task RefreshQuotaAsync()
    {
        if (_quotaBusy || AppSession.Demo) return;
        _quotaBusy = true;
        try
        {
            var q = await AgyInfo.UsageAsync();
            if (q == null)
            {
                if (_quota == null) { _quotaPanel.Children.Clear(); _quotaPanel.Children.Add(new TextBlock { Text = "Cota indisponível (sem sessão ou rede)", Classes = { "muted" }, FontSize = 12 }); }
                return;
            }
            _quota = q;
            _quotaPanel.Children.Clear();
            foreach (var g in q)
            {
                var weekly = g.Buckets.FirstOrDefault(b => b.Window == "weekly");
                var fiveH = g.Buckets.FirstOrDefault(b => b.Window == "5h");
                double pct = Math.Round((weekly?.Remaining ?? 0) * 100);
                string sub = pct <= 0 ? "Esgotada · " + AgyInfo.ResetText(weekly?.Reset) : AgyInfo.ResetText(weekly?.Reset);
                if (fiveH != null && !fiveH.Disabled) sub += $" · janela de 5 h: {Math.Round(fiveH.Remaining * 100):0}%";
                var col = Pal.B(QuotaColor(pct));
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 4), Background = Pal.B("#151B26"), BorderBrush = Pal.B("#2A3345"), BorderThickness = new Thickness(1),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 6,
                        Children =
                        {
                            new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = col, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = ShortGroup(g.Name), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = $"{pct:0}%", Foreground = col, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
                        }
                    }
                };
                ToolTip.SetTip(pill, $"Cota da conta · {ShortGroup(g.Name)}: {pct:0}% restante na semana. {sub.Trim(' ', '·')}");
                _quotaPanel.Children.Add(pill);
            }
        }
        catch (Exception ex) { Paths.Log("quota ui: " + ex.Message); }
        finally { _quotaBusy = false; }
    }

    private void StartInfoLoops()
    {
        if (_infoTimer != null) return;
        _ = RefreshQuotaAsync();
        _ = LoadModelsAsync();
        _infoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _infoTimer.Tick += (_, _) => { if (_engine?.Busy != true) _ = RefreshQuotaAsync(); };
        _infoTimer.Start();
    }

    // ---------- modelo e esforço ----------
    private sealed record ModelGroup(string BaseId, string Label, List<(string eff, string id)> Efforts);
    private readonly ComboBox _cbModel = new() { MinWidth = 200, IsEnabled = false };
    private readonly ComboBox _cbEffort = new() { MinWidth = 120, IsEnabled = false };
    private readonly List<ModelGroup> _groups = new();
    private bool _modelInit;

    private readonly ComboBox _cbSub = new() { MinWidth = 150, IsEnabled = false };

    private void FillSubCombo()
    {
        var names = new List<string> { "Desligados" };
        names.AddRange(_groups.Select(g => g.Label));
        _cbSub.ItemsSource = names;
        string cur = AppSession.Store.State.SubModel;
        int idx = cur.Length == 0 ? 0 : _groups.FindIndex(g => g.BaseId == cur || g.Efforts.Any(e => e.id == cur)) + 1;
        _cbSub.SelectedIndex = Math.Max(idx, 0);
        _cbSub.IsEnabled = true;
    }

    private void OnSubChanged()
    {
        if (_modelInit) return;
        int i = _cbSub.SelectedIndex; string id = "";
        if (i > 0 && i <= _groups.Count) { var g = _groups[i - 1]; id = g.Efforts.Count > 0 ? g.Efforts[0].id : g.BaseId; }   // menor esforço: coleta não precisa raciocinar muito
        var st = AppSession.Store.State;
        if (id == st.SubModel) return;
        st.SubModel = id; AppSession.Store.Save();
        AppSession.Store.Log("nota", id.Length == 0 ? "Subagentes desligados." : $"Subagentes ligados com o modelo {id}.");
        if (_contextSent) _subNote = Prompts.SubagentNote(id.Length > 0);
        SetStatus(id.Length == 0 ? "Subagentes desligados." : "Subagentes ligados: a IA pode delegar levantamentos de leitura em paralelo.");
    }

    private Control BuildModelBar()
    {
        _cbModel.SelectionChanged += (_, _) => OnModelBaseChanged();
        _cbEffort.SelectionChanged += (_, _) => _ = ApplyModelSelectionAsync();
        _cbSub.SelectionChanged += (_, _) => OnSubChanged();
        ToolTip.SetTip(_cbSub, "Subagentes: a IA principal delega levantamentos de leitura (rede, disco, eventos…) a este modelo, em paralelo, enquanto você continua conversando. Só leitura; o gerente confere o resultado.");
        Avalonia.Automation.AutomationProperties.SetName(_cbSub, "Modelo dos subagentes");
        ToolTip.SetTip(_cbModel, "Modelo de IA usado nesta conversa. Trocar reinicia o motor mantendo a conversa.");
        ToolTip.SetTip(_cbEffort, "Esforço de raciocínio: mais alto = mais lento e mais cota.");
        Avalonia.Automation.AutomationProperties.SetName(_cbModel, "Modelo de IA");
        Avalonia.Automation.AutomationProperties.SetName(_cbEffort, "Esforço de raciocínio");
        var bar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "Modelo", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, _cbModel,
                new TextBlock { Text = "Esforço", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, _cbEffort,
                new TextBlock { Text = "Subagentes", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, _cbSub,
                new Border { Width = 1, Height = 18, Background = Pal.B("#2A3345"), VerticalAlignment = VerticalAlignment.Center }, BuildQuotaCard()
            }
        };
        foreach (var c in bar.Children) c.Margin = new Thickness(0, 2, 8, 2);   // espaçamento que quebra linha em janela estreita
        return bar;
    }

    private static readonly Regex LabelEffort = new(@"\s*\((Low|Medium|High|XHigh)\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private async Task LoadModelsAsync()
    {
        var models = await AgyInfo.ModelsAsync();
        if (models == null) { ToolTip.SetTip(_cbModel, "Não consegui listar os modelos agora."); return; }
        _groups.Clear();
        var order = new[] { "low", "medium", "high", "xhigh" };
        foreach (var m in models)
        {
            var (b, eff) = AgyInfo.SplitEffort(m.Id);
            var g = _groups.FirstOrDefault(x => x.BaseId == b);
            if (g == null) { g = new ModelGroup(b, LabelEffort.Replace(m.Label, ""), new()); _groups.Add(g); }
            if (eff != null) g.Efforts.Add((eff, m.Id));
        }
        foreach (var g in _groups) g.Efforts.Sort((a, b) => Array.IndexOf(order, a.eff).CompareTo(Array.IndexOf(order, b.eff)));

        _modelInit = true;
        var names = new List<string> { "Automático (padrão do agy)" };
        names.AddRange(_groups.Select(g => g.Label));
        _cbModel.ItemsSource = names;
        string cur = AppSession.Store.State.Model;
        var (cb, ce) = AgyInfo.SplitEffort(cur);
        var sel = _groups.FindIndex(g => g.BaseId == cb || g.BaseId == cur);
        _cbModel.SelectedIndex = cur.Length == 0 || sel < 0 ? 0 : sel + 1;
        FillEfforts(sel < 0 ? null : _groups[sel], ce);
        _cbModel.IsEnabled = true;
        FillSubCombo();
        _modelInit = false;
    }

    private void FillEfforts(ModelGroup? g, string? preferred)
    {
        if (g == null || g.Efforts.Count == 0)
        {
            _cbEffort.ItemsSource = new[] { "Padrão" }; _cbEffort.SelectedIndex = 0; _cbEffort.IsEnabled = false; return;
        }
        _cbEffort.ItemsSource = g.Efforts.Select(e => AgyInfo.EffortLabel(e.eff)).ToList();
        int idx = g.Efforts.FindIndex(e => e.eff == preferred);
        if (idx < 0) idx = g.Efforts.FindIndex(e => e.eff == "high");
        if (idx < 0) idx = 0;
        _cbEffort.SelectedIndex = idx; _cbEffort.IsEnabled = true;
    }

    private void OnModelBaseChanged()
    {
        if (_modelInit) return;
        int i = _cbModel.SelectedIndex;
        _modelInit = true;
        FillEfforts(i <= 0 ? null : _groups[i - 1], null);
        _modelInit = false;
        _ = ApplyModelSelectionAsync();
    }

    private string CurrentModelId()
    {
        int i = _cbModel.SelectedIndex;
        if (i <= 0 || i > _groups.Count) return "";
        var g = _groups[i - 1];
        if (g.Efforts.Count == 0) return g.BaseId;
        int e = Math.Clamp(_cbEffort.SelectedIndex, 0, g.Efforts.Count - 1);
        return g.Efforts[e].id;
    }

    private async Task ApplyModelSelectionAsync()
    {
        if (_modelInit) return;
        string id = CurrentModelId();
        var st = AppSession.Store.State;
        if (id == st.Model) return;
        if (_engine?.Busy == true)
        {
            SetStatus("Aguarde a resposta atual terminar para trocar de modelo.");
            _modelInit = true; await LoadModelsAsync(); _modelInit = false; return;
        }
        st.Model = id; AppSession.Store.Save();
        string label = id.Length == 0 ? "automático" : id;
        AppSession.Store.Log("nota", $"Modelo alterado para {label}.");
        SetStatus($"Modelo: {label}. Reiniciando o motor…", true);
        if (_engine != null) { await _engine.DisposeAsync(); await StartEngineAsync(); }
    }

    // ---------- conta e segurança ----------
    private void ShowAccountDialog(string? notice = null, bool ok = false)
    {
        string? json = null;
        try { json = AppSession.Password != null ? Vault.TryOpen(AppSession.Password) : CredStore.Read().json ?? CredStore.FindSessions().FirstOrDefault().json; } catch { }
        var (email, method) = AgyInfo.Account(json);

        var card = DialogHeader("Conta e segurança", "A sessão fica criptografada neste pendrive.");
        card.Spacing = 10;
        card.Children.Add(InfoRow("Conta Google", email ?? "não identificada"));
        card.Children.Add(InfoRow("Login", method switch { null => "—", "consumer" => "Google (conta pessoal)", var m => m }));
        card.Children.Add(InfoRow("Plano", "só o terminal do agy mostra (ex.: Google AI Pro)"));
        var planBtn = new Button { Content = "Ver plano no terminal do agy", HorizontalAlignment = HorizontalAlignment.Left };
        planBtn.Click += (_, _) =>
        {
            try
            {
                string pid = AppSession.Machine.MachineId;
                var psi = new System.Diagnostics.ProcessStartInfo(AppSession.MotorPath!) { UseShellExecute = false, CreateNoWindow = false, WorkingDirectory = Paths.Workspace(pid) };
                string home = Paths.AgyHome(pid);
                psi.Environment["USERPROFILE"] = home; psi.Environment["HOME"] = home;
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex) { Paths.Log("ver plano: " + ex.Message); }
        };
        card.Children.Add(planBtn);
        if (_quota != null)
            foreach (var g in _quota)
            {
                var w = g.Buckets.FirstOrDefault(b => b.Window == "weekly");
                card.Children.Add(InfoRow(ShortGroup(g.Name), $"{Math.Round((w?.Remaining ?? 0) * 100):0}% na semana · {AgyInfo.ResetText(w?.Reset)}"));
            }

        card.Children.Add(new Border { Height = 1, Background = Pal.B("#222B3B"), Margin = new Thickness(0, 6) });
        card.Children.Add(new TextBlock { Text = "Alterar senha mestra", FontWeight = FontWeight.SemiBold });

        if (!Vault.Exists || AppSession.Password == null)
        {
            card.Children.Add(new TextBlock { Text = "Disponível depois de entrar com a conta Google.", Classes = { "muted" }, FontSize = 12 });
        }
        else
        {
            var cur = PasswordBox("Senha atual"); var n1 = PasswordBox("Nova senha (mín. 6 caracteres)"); var n2 = PasswordBox("Repita a nova senha");
            var msg = new TextBlock { Text = notice ?? "", Foreground = Pal.B(ok ? Pal.Ok : Pal.Bad), FontSize = 12, IsVisible = notice != null, TextWrapping = TextWrapping.Wrap };
            var go = new Button { Content = "Alterar senha", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            async Task Submit()
            {
                string c = cur.Text ?? "", a = n1.Text ?? "", b = n2.Text ?? "";
                void Err(string t) { msg.Text = t; msg.Foreground = Pal.B(Pal.Bad); msg.IsVisible = true; }
                if (a.Length < 6) { Err("A nova senha precisa de pelo menos 6 caracteres."); return; }
                if (a != b) { Err("As novas senhas não conferem."); return; }
                go.IsEnabled = false; go.Content = "Verificando…";
                string? s = await Task.Run(() => Vault.TryOpen(c));
                if (s == null) { go.IsEnabled = true; go.Content = "Alterar senha"; Err("Senha atual incorreta."); return; }
                go.Content = "Criptografando…";
                await Task.Run(() => Vault.Save(s, a));
                try { UnlockCache.Save(AppSession.Machine.MachineId, AppSession.Machine.Uuid, a); } catch { }
                AppSession.Password = a;
                AppSession.Store.Log("nota", "Senha mestra alterada.");
                ShowAccountDialog("Senha alterada. Em outros PCs, use a nova senha na próxima abertura.", true);
            }
            go.Click += async (_, _) => await Submit();
            n2.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await Submit(); } };
            card.Children.Add(cur); card.Children.Add(n1); card.Children.Add(n2); card.Children.Add(msg); card.Children.Add(go);
        }
        if (Vault.Exists && AppSession.Password != null)
        {
            var logout = new Button { Content = "Sair desta conta (entrar com outra)", Classes = { "ghost" }, Foreground = Pal.B(Pal.Bad), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            logout.Click += (_, _) => ConfirmLogout();
            card.Children.Add(logout);
        }
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => HideOverlay();
        card.Children.Add(close);
        ShowOverlay(card);
    }

    private void ConfirmLogout()
    {
        var card = DialogHeader("Sair desta conta?", "O cofre deste pendrive será apagado e a credencial removida deste PC. Depois você entra com outra conta Google. O histórico dos atendimentos é mantido.");
        card.Spacing = 12;
        var yes = new Button { Content = "Sim, sair da conta", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancelar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += async (_, _) => await LogoutAsync();
        no.Click += (_, _) => ShowAccountDialog();
        card.Children.Add(yes); card.Children.Add(no);
        ShowOverlay(card);
    }

    /// <summary>Encerra o motor, apaga o cofre e a credencial deste PC e volta para a tela de login.</summary>
    private async Task LogoutAsync()
    {
        HideOverlay();
        SetStatus("Saindo da conta…", true);
        try { if (_engine != null) { var e = _engine; _engine = null; await e.DisposeAsync(); } } catch { }
        string id = AppSession.Machine.MachineId;
        try { SessionGuard.Release(id, null); } catch (Exception ex) { Paths.Log("logout release: " + ex.Message); }
        try { File.Delete(Paths.VaultFile); File.Delete(Paths.TargetFile); } catch (Exception ex) { Paths.Log("logout vault: " + ex.Message); }
        try { UnlockCache.Clear(id); } catch { }
        AppSession.Password = null;
        AppSession.Store.Log("nota", "Saiu da conta Google; cofre apagado. Aguardando novo login.");
        _quota = null;
        _quotaPanel.Children.Clear();
        _quotaPanel.Children.Add(new TextBlock { Text = "Sem conta", Classes = { "muted" }, FontSize = 12 });
        SetEngineState("Sem sessão", Pal.Muted);
        ShowOnboarding();
    }

    private static Control InfoRow(string k, string v)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
        g.Children.Add(new TextBlock { Text = k, Classes = { "muted" }, FontSize = 12 });
        var t = new TextBlock { Text = v, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(t, 1); g.Children.Add(t);
        return g;
    }
}
