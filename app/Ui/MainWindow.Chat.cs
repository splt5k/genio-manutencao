using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

public sealed partial class MainWindow
{
    private readonly StackPanel _chatPanel = new() { Spacing = 14, Margin = new Thickness(24, 18, 24, 8) };
    private readonly ScrollViewer _chatScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 46, MaxHeight = 150, Watermark = "Descreva o problema deste PC…  (Enter envia · Shift+Enter quebra linha)" };
    private readonly Button _sendBtn = new() { Content = "Enviar", Classes = { "primary" }, MinWidth = 96 };
    private readonly WrapPanel _chips = new();
    private readonly Grid _chatView = new() { RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly Grid _histView = new() { IsVisible = false };
    private readonly StackPanel _histList = new() { Spacing = 8, Margin = new Thickness(24, 18) };
    private readonly Border _banner = new() { IsVisible = false };
    private Control? _welcome;

    private IEngine? _engine;
    private EngineMode _mode = EngineMode.Rapido;
    private bool _contextSent;
    private string? _modePrefix;
    private string? _resumeText;

    // bolha em streaming
    private StringBuilder? _sb;
    private ContentControl? _liveContent;
    private TextBlock? _liveActivity;
    private Spinner? _liveSpin;
    private DispatcherTimer? _renderTimer;
    private bool _dirty;
    private int _stepsDone;

    private Control BuildRightPanel()
    {
        // abas
        _tabChat.IsChecked = true;
        _tabChat.Click += (_, _) => ShowTab(true);
        _tabHist.Click += (_, _) => ShowTab(false);
        _exportBtn = new Button { Content = "Exportar PDF", Classes = { "ghost" }, Padding = new Thickness(12, 6), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_exportBtn, "Salva a conversa inteira em PDF na pasta Dados\\exportar");
        _exportBtn.Click += async (_, _) => await ExportChatAsync();
        var tabsLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _tabChat, _tabHist } };
        Grid.SetColumn(_exportBtn, 1);
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(24, 14, 24, 0), Children = { tabsLeft, _exportBtn } };

        // chat
        _chatScroll.Content = _chatPanel;
        _chatPanel.Children.Add(_banner);
        _welcome = BuildWelcome();
        _chatPanel.Children.Add(_welcome);

        foreach (var q in Prompts.Quick)
        {
            var b = new Button { Content = q.Label, Classes = { "chip" } };
            b.Click += (_, _) => _ = SendUserAsync(q.Prompt, q.Label, q.Broad);
            _chips.Children.Add(b);
        }

        // Túnel: roda antes do TextBox (que com AcceptsReturn trataria o Enter como quebra de linha).
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; _ = SendFromInputAsync(); }
            else if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { _ = PasteAsync(); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _sendBtn.Click += async (_, _) => await SendFromInputAsync();
        _stopBtn.Click += async (_, _) => await StopNowAsync();

        var attachBtn = new Button { Content = "📎", Classes = { "ghost" }, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 16 };
        ToolTip.SetTip(attachBtn, "Anexar imagem ou arquivo (também vale colar com Ctrl+V ou arrastar para a janela)");
        attachBtn.Click += async (_, _) => await PickFilesAsync();
        attachBtn.Margin = new Thickness(0, 0, 8, 0);
        var micBtn = BuildMicButton();
        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
        Grid.SetColumn(_input, 1); inputRow.Children.Add(attachBtn);
        Grid.SetColumn(micBtn, 2);
        _stopBtn.Margin = new Thickness(10, 0, 0, 0); _stopBtn.VerticalAlignment = VerticalAlignment.Stretch; _stopBtn.VerticalContentAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_stopBtn, 3);
        _sendBtn.Margin = new Thickness(10, 0, 0, 0); _sendBtn.VerticalAlignment = VerticalAlignment.Stretch; _sendBtn.VerticalContentAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_sendBtn, 4);
        inputRow.Children.Add(_input); inputRow.Children.Add(micBtn); inputRow.Children.Add(_stopBtn); inputRow.Children.Add(_sendBtn);

        var bottom = new StackPanel { Spacing = 10, Margin = new Thickness(24, 6, 24, 18), Children = { _subPanel, _chips, _attachBar, inputRow, BuildModelBar() } };
        Grid.SetRow(bottom, 1);
        Grid.SetRow(_chatScroll, 0);
        _chatView.Children.Add(_chatScroll); _chatView.Children.Add(bottom);

        _histView.Children.Add(new ScrollViewer { Content = _histList });

        var area = new Grid();
        area.Children.Add(_chatView); area.Children.Add(_histView);
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(area, 1);
        panel.Children.Add(tabs); panel.Children.Add(area);
        return new Border { Margin = new Thickness(6, 16, 16, 16), Classes = { "card" }, Padding = new Thickness(0), Child = panel, ClipToBounds = true };
    }

    private void ShowTab(bool chat)
    {
        _tabChat.IsChecked = chat; _tabHist.IsChecked = !chat;
        _chatView.IsVisible = chat; _histView.IsVisible = !chat;
        if (_exportBtn != null) _exportBtn.IsVisible = chat;
        if (!chat) RefreshHistory();
    }

    private Control BuildWelcome()
    {
        var logoHost = new Grid { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
        logoHost.Children.Add(new Logo());
        return new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 40, 0, 0),
            Children =
            {
                logoHost,
                new TextBlock { Text = "Como posso ajudar neste PC?", FontSize = 22, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Descreva o problema com suas palavras ou use um atalho abaixo.\nEu só investigo o que você pedir — nada roda sozinho.", Classes = { "muted" }, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
            }
        };
    }

    // ================= inicialização =================
    private async Task InitAsync()
    {
        var store = AppSession.Store;
        var m = AppSession.Machine;
        SetStatus("Iniciando atendimento…", true);

        // histórico e faixa de contexto
        switch (store.Arrival)
        {
            case Arrival.NewPc:
                store.Log("inicio", "Primeiro atendimento neste PC.");
                ShowBanner("PC novo", $"Criei um perfil isolado para {m.Hostname}. Nada de outros computadores se mistura aqui.", Pal.Teal);
                break;
            case Arrival.KnownPc:
                store.Log("inicio", $"Novo atendimento (#{store.PreviousEngagements + 1}).");
                ShowBanner($"PC conhecido · atendimento #{store.PreviousEngagements + 1}", $"Já passei por aqui em {store.State.FirstSeen:dd/MM/yyyy}. O histórico deste PC está na aba ao lado.", Pal.Teal, withHistory: true);
                break;
            case Arrival.RebootResume:
                store.Log("reboot", "Reinicialização detectada; atendimento retomado.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Reinicialização detectada — atendimento retomado", "Lembro do que foi feito antes de reiniciar. Posso continuar de onde paramos e conferir se o reparo funcionou.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
            case Arrival.SameBootResume:
                store.Log("nota", "Gênio reaberto sem reinicialização.");
                _resumeText = store.BuildResumeSummary();
                ShowBanner("Atendimento em andamento retomado", "O Gênio foi reaberto neste mesmo boot. A conversa anterior continua disponível.", Pal.Gold, withHistory: true, resumeButton: true);
                break;
        }
        if (store.Arrival is Arrival.SameBootResume or Arrival.RebootResume) RestoreChat();
        if (Enum.TryParse<EngineMode>(store.State.Mode, true, out var saved)) { _mode = saved; SyncModeButtons(); }

        StartTelemetry();

        if (AppSession.Demo) { await StartEngineAsync(); await DemoHooksAsync(); return; }
#if DEBUG
        // Somente em desenvolvimento: usa a sessão que já existe neste PC, sem passar pelo cofre.
        if (Environment.GetEnvironmentVariable("GENIO_NOAUTH") == "1") { await StartEngineAsync(); await DemoHooksAsync(); return; }
#endif
        await BeginAuthAsync();
    }

    /// <summary>Só no modo demo (GENIO_DEMO=1): permite fotografar telas/estados para QA visual.</summary>
    private async Task DemoHooksAsync()
    {
        string show = Environment.GetEnvironmentVariable("GENIO_DEMO_SHOW") ?? "";
        string msg = Environment.GetEnvironmentVariable("GENIO_DEMO_MSG") ?? "";
        if (msg.Length > 0) { await SendUserAsync(msg, msg, false); await Task.Delay(4500); }
        if (int.TryParse(Environment.GetEnvironmentVariable("GENIO_DEMO_PICK"), out int pick))
        {
            await Task.Delay(6000);
            _cbModel.SelectedIndex = pick;       // dispara a troca real de modelo (salva e reinicia o motor)
            await Task.Delay(6000);
        }
        switch (show)
        {
            case "hist": ShowTab(false); break;
            case "close": ShowCloseDialog(); break;
            case "unlock": ShowUnlock(); break;
            case "onboard": ShowOnboarding(); break;
            case "password": ShowCreatePassword("{}"); break;
#if DEBUG
            case "alert":
                await Task.Delay(9000);   // espera a 1ª varredura de saúde
                OpenErrorsDialog();
                break;
            case "restart": await RestartWithSummaryAsync(); break;
            case "killconfirm": ConfirmKill(Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") ?? ""); break;
            case "kill": await KillAsync(Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") ?? ""); Paths.Log("demo: kill concluído"); break;
            case "md":
                ShowTab(true); if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
                AddUserBubble("por que vc usou driver generico?"); AppSession.Store.AppendChat("user", "por que vc usou driver generico?"); BeginLiveBubble();
                FinishTurn("Boa cobrança. Segue a explicação direta dos três pontos:\n\n### 1. Por que foi usado o `Microsoft IPP Class Driver`\n- Na verificação do repositório de drivers (`Get-PrinterDriver` e `pnputil /enum-drivers`), não havia nenhum driver **Kyocera** presente.\n- O `Microsoft IPP Class Driver` é nativo do Windows 11.\n\n### 2. Driver Nativo vs. Oficial\n| Aspecto | Nativo (`Microsoft IPP Class Driver`) | Oficial (`Kyocera KX Driver`) |\n|---|---|---|\n| **Impressão básica** | Funciona (A4, duplex) | Funciona |\n| **Recursos avançados** | Limitado ao padrão IPP | Libera **códigos de departamento** |\n| **Scanner no PC** | Não instala driver de scanner | Junto com o pacote TWAIN/WIA ou *Kyocera Quick Scan* |\n\n### 3. Você consegue escanear do painel?\n- **Não**, nem com o IPP.\n  1. Neste PC: criar uma pasta via SMB.\n  2. Na impressora: cadastrar este PC no Livro de Endereços.\n\n---\nTexto final.\n\n```mudancas\n- Driver oficial Kyocera KX instalado | Remover em Impressoras > Propriedades do servidor de impressão\n- Impressora padrão alterada para ECOSYS M2640idw | Definir outra como padrão\n```"); break;
            case "histdet": await Task.Delay(6000); ShowTab(false); ShowEngagement(AppSession.Store.ReadEngagements().Last(), Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") == "chg"); break;
            case "newatt": await Task.Delay(6000); await StartNewEngagementAsync(); break;
            case "pause": await Task.Delay(5000); FinishAndClose(false); break;
            case "reopen": await Task.Delay(6000); await ReopenEngagementAsync(AppSession.Store.ReadEngagements().First()); break;
            case "rule":
                ShowTab(true); if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
                AddUserBubble("nunca instala driver generico, usa o oficial!"); AppSession.Store.AppendChat("user", "nunca instala driver generico, usa o oficial!"); BeginLiveBubble();
                FinishTurn("Entendido, você tem razão. Vou buscar o driver oficial do fabricante daqui em diante.\n\n```regra\nInstale sempre o driver oficial do fabricante; nunca use o genérico do Windows sem avisar o técnico.\n```"); break;
            case "rulesdlg": await Task.Delay(7000); Rules.Add("Responda sempre em português."); ShowRulesDialog(); Paths.Log("demo: ctx=" + Prompts.Context(AppSession.Machine, _mode, null).Contains("Responda sempre em português")); break;
            case "sub":   // GENIO_DEMO_SLOW=ms (duração das tarefas); GENIO_DEMO_Q=stop para testar o ■ Parar
                {
                    AppSession.Store.State.SubModel = "demo-sub";
                    ShowTab(true); if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
                    AddUserBubble("Veja a rede e o disco deste PC"); BeginLiveBubble();
                    FinishTurn("Vou delegar a rede e o disco e continuo aqui com você.\n\n```tarefa rede\nVerifique DNS, gateway e latência. Somente leitura.\n```\n\n```tarefa disco\nVerifique SMART e espaço livre dos discos. Somente leitura.\n```");
                    await Task.Delay(1800);
                    _input.Text = "Enquanto isso, como está a memória?"; await SendFromInputAsync();
                    Paths.Log($"demo: subs={_subs.Count(s => !s.Done)} painel={_subPanel.IsVisible} gerenteBusy={_engine?.Busy} fila={_queue.Count}");
                    await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("GENIO_DEMO_HOLD"), out int hold) ? hold : 0);
                    if (Environment.GetEnvironmentVariable("GENIO_DEMO_Q") == "stop") { await StopNowAsync(); Paths.Log($"demo: após Parar subs={_subs.Count} fila={_queue.Count}"); }
                    await Task.Delay(9000);
                    Paths.Log($"demo: final subs={_subs.Count(s => !s.Done)} fila={_queue.Count} bolhas={_chatPanel.Children.Count}");
                    break;
                }
            case "queue":   // GENIO_DEMO_SLOW=1; GENIO_DEMO_Q=wait|interrupt|stop
                {
                    string mode = Environment.GetEnvironmentVariable("GENIO_DEMO_Q") ?? "wait";
                    await Task.Delay(2500);
                    _input.Text = "Verifique o espaço do disco C:"; await SendFromInputAsync();
                    await Task.Delay(1000);
                    _input.Text = mode == "wait" ? "Depois confira também a memória" : "Na verdade, esquece o disco e veja a memória";
                    await SendFromInputAsync();
                    _input.Text = "E me diga o uptime"; await SendFromInputAsync();
                    Paths.Log($"demo: fila={_queue.Count} busy={_engine?.Busy} parar={_stopBtn.IsVisible} cmd={_runningCmd}");
                    await Task.Delay(3500);   // janela para captura
                    if (mode == "interrupt") await InterruptAndSendAsync();
                    else if (mode == "stop") await StopNowAsync();
                    await Task.Delay(6000);
                    Paths.Log($"demo: depois fila={_queue.Count} busy={_engine?.Busy} bolhas={_chatPanel.Children.Count} interrompido={_interrupted}");
                    break;
                }
            case "mic":
                {
                    bool has = MicRecorder.HasDevice; string res = "sem dispositivo";
                    if (has)
                    {
                        try { using var mr = new MicRecorder(); mr.Start(); await Task.Delay(2500); var sm = mr.Stop(); res = $"amostras={sm.Length} ({sm.Length / 16000.0:0.0}s) pico={Transcriber.Peak(sm):0.000}"; }
                        catch (Exception ex) { res = "erro: " + ex.Message; }
                    }
                    Paths.Log($"demo: mic dispositivo={has} {res}");
                    break;
                }
            case "micsend":
                {
                    await Task.Delay(3000);
                    await ToggleMicAsync();
                    await Task.Delay(9000);
                    Paths.Log($"demo: micsend antes: gravando={_rec != null} caixa=[{_input.Text}]");
                    await SendFromInputAsync();
                    Paths.Log($"demo: micsend depois: gravando={_rec != null} caixa=[{_input.Text}] readonly={_input.IsReadOnly} mic={(_micBtn!.IsEnabled)}");
                    break;
                }
            case "micui":
                {
                    await Task.Delay(3000);
                    await ToggleMicAsync();
                    for (int i = 0; i < 4; i++) { await Task.Delay(3500); Paths.Log($"demo: micui parcial {i}: [{_input.Text}] readonly={_input.IsReadOnly}"); }
                    await ToggleMicAsync();
                    Paths.Log($"demo: micui final: [{_input.Text}] readonly={_input.IsReadOnly}");
                    break;
                }
            case "voice":
                {
                    string wav = Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") ?? "";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await VoiceAssets.EnsureAsync();
                    using var wr = new NAudio.Wave.WaveFileReader(wav);
                    var pcm = new byte[wr.Length]; int got = wr.Read(pcm, 0, pcm.Length);
                    var smp = MicRecorder.ToFloat(pcm[..got]);
                    string txt = await Transcriber.RunAsync(smp);
                    Paths.Log($"demo: voz pico={Transcriber.Peak(smp):0.00} dur={smp.Length / 16000.0:0.0}s tempo={sw.Elapsed.TotalSeconds:0.0}s texto=[{txt}]");
                    _input.Text = txt;
                    break;
                }
            case "livelog":
                await Task.Delay(6000);
                AddUserBubble("Diagnóstico geral"); BeginLiveBubble();
                var lg = _liveLog;
                AddLiveLog(lg, "think", "Vou avaliar a saúde dos discos, o uso de recursos e os erros recentes do sistema usando as ferramentas de leitura antes de priorizar os achados.");
                AddLiveLog(lg, "tool", "Ferramenta de diagnóstico: genio_saude_discos");
                AddLiveLog(lg, "ok", "concluído");
                AddLiveLog(lg, "cmd", "Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | Select-Object displayName, productState; Get-MpComputerStatus | Select-Object AntivirusEnabled, RealTimeProtectionEnabled");
                AddLiveLog(lg, "ok", "concluído");
                AddLiveLog(lg, "edit", "Alterando hosts");
                AddLiveLog(lg, "cmd", "sfc /scannow");
                AddLiveLog(lg, "fail", "falhou (código 2)");
                if (Environment.GetEnvironmentVariable("GENIO_DEMO_MSG") == "fim") { var tg = (ValueTuple<Button, ScrollViewer>)lg!.Tag!; _sb!.Append("Pronto, resumo do diagnóstico."); FinishTurn(null); await Task.Delay(1500); Paths.Log($"demo: scrollVisible={tg.Item2.IsVisible} btn={tg.Item1.Content} steps={_liveLogSteps}"); }
                break;
            case "attach":
                await Task.Delay(7000);
                foreach (var p in (Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) await AddAttachmentFileAsync(p);
                bool pasted = await PasteAsync();
                Paths.Log("demo: colou=" + pasted + " anexos=" + _attachments.Count);
                if (Environment.GetEnvironmentVariable("GENIO_DEMO_MSG") == "send") { _input.Text = "veja os anexos"; await SendFromInputAsync(); }
                break;
            case "export": await Task.Delay(8000); await ExportChatAsync(); Paths.Log("demo: export ok"); break;
            case "menu":
                await Task.Delay(9000);
                foreach (var r in _procsPanel.Children.OfType<Grid>().Where(r => (r.Children[0] as TextBlock)?.Text == (Environment.GetEnvironmentVariable("GENIO_DEMO_KILL") ?? "svchost")).Take(1)) r.ContextMenu?.Open(r);
                await Task.Delay(4000);
                Paths.Log("demo: freeze=" + _procFreeze);
                break;
            case "killprot": ConfirmKill("svchost"); Paths.Log("demo: svchost overlay=" + _overlay.IsVisible); break;
#endif
        }
    }

    private void SyncModeButtons()
    {
        _modeRapido.IsChecked = _mode == EngineMode.Rapido;
        _modeSeguro.IsChecked = _mode == EngineMode.Seguro;
        _modeCompleto.IsChecked = _mode == EngineMode.Completo;
    }

    private async void OnModeClicked(ToggleButton clicked)
    {
        var target = clicked == _modeSeguro ? EngineMode.Seguro : clicked == _modeCompleto ? EngineMode.Completo : EngineMode.Rapido;
        if (_engine?.Busy == true) { SyncModeButtons(); SetStatus("Aguarde a resposta atual terminar para trocar de modo."); return; }
        _mode = target; SyncModeButtons();
        AppSession.Store.State.Mode = target.ToString().ToLowerInvariant(); AppSession.Store.Save();
        AppSession.Store.Log("nota", $"Modo alterado para {target}.");
        _modePrefix = Prompts.ModeNote(target);
        SetStatus($"Modo {target} ativo.");
        if (_engine != null) { await _engine.DisposeAsync(); await StartEngineAsync(); }
    }

    // ================= motor =================
    private async Task StartEngineAsync()
    {
        if (_engine != null) { try { await _engine.DisposeAsync(); } catch { } _engine = null; }
        var store = AppSession.Store;

        if (AppSession.Demo) _engine = new DemoEngine();
        else
        {
            if (AppSession.MotorPath == null || !File.Exists(AppSession.MotorPath))
            {
                SetEngineState("Motor ausente", Pal.Bad);
                AddNotice("Motor de IA não encontrado", "Não achei o agy.exe. Use a versão do Gênio com o motor embutido (build.ps1) ou coloque o agy.exe em Dados\\motor\\.", true);
                SetStatus("Motor de IA ausente.");
                return;
            }
            SetStatus("Conferindo o login do motor de IA…", true);
            if (await AgyAuth.SignedInAsync(AppSession.MotorPath, AppSession.Machine.MachineId) == false) { OnAuthNeeded(); return; }
            _engine = new AgyEngine(AppSession.MotorPath, AppSession.Machine.MachineId, _mode, store.State.ConversationId, store.State.Model);
        }
        _engine.Event += OnEngineEvent;
        try
        {
            SetStatus("Conectando ao motor de IA…", true);
            _quotaHit = false;
            await _engine.StartAsync();
            SetEngineState("IA pronta", Pal.Ok);
            StartInfoLoops();
            SetStatus("Pronto. Descreva o problema ou escolha um atalho.");
        }
        catch (Exception ex)
        {
            Paths.Log("Falha ao iniciar motor: " + ex);
            SetEngineState("Falha no motor", Pal.Bad);
            AddNotice("Não consegui iniciar o motor de IA", ex.Message, true);
            SetStatus("Falha ao iniciar o motor.");
        }
    }

    private Control? _authCard, _authNotice;

    /// <summary>Um único aviso de login; o próximo envio (ou o botão) confere de novo.</summary>
    private void OnAuthNeeded()
    {
        _engineDead = true;
        SetEngineState("Sem login", Pal.Bad);
        SetStatus("O motor de IA está sem login.");
        if (_authCard != null) _chatPanel.Children.Remove(_authCard);
        if (_authNotice != null) _chatPanel.Children.Remove(_authNotice);
        AddNotice("O motor de IA pediu login", "A sessão não foi aceita pelo motor (pode ter expirado ou o motor foi atualizado). Nada fica tentando em segundo plano. Se persistir, use Conta → Sair da conta e entre de novo.", true);
        _authNotice = _chatPanel.Children[^1];
        var retry = new Button { Content = "Tentar de novo", Classes = { "primary" }, Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        retry.Click += async (_, _) => { retry.IsEnabled = false; AgyAuth.Needed = false; _engineDead = false; await StartEngineAsync(); if (_engine != null && !AgyAuth.Needed) { retry.IsVisible = false; if (_authNotice != null) _authNotice.IsVisible = false; } };
        _authCard = retry;
        _chatPanel.Children.Add(retry); ScrollEnd();
    }

    private void OnEngineEvent(EngineEvent e) => Dispatcher.UIThread.Post(() =>
    {
        switch (e.Kind)
        {
            case EngineEventKind.Ready:
                if (!string.IsNullOrEmpty(e.ConversationId) && !e.ConversationId.StartsWith("demo-")) { AppSession.Store.State.ConversationId = e.ConversationId; AppSession.Store.Save(); AppSession.Store.NoteConversation(e.ConversationId); }
                break;
            case EngineEventKind.Delta:
                _sb?.Append(e.Text); _dirty = true;
                break;
            case EngineEventKind.Step:
                if (!Prompts.IsActionStep(e.StepType)) break;
                if (_liveActivity != null)
                {
                    bool done = e.StepState == "DONE";
                    if (done) { _stepsDone++; AppSession.Store.Log("acao", Prompts.FriendlyStep(e.StepType)); }
                    _liveActivity.Text = done ? $"{_stepsDone} ação(ões) concluída(s)" : Prompts.FriendlyStep(e.StepType) + "…";
                    SetStatus(Prompts.FriendlyStep(e.StepType) + "…", true);
                }
                break;
            case EngineEventKind.TurnDone:
                if (!string.IsNullOrEmpty(e.ConversationId) && !e.ConversationId.StartsWith("demo-")) { AppSession.Store.State.ConversationId = e.ConversationId; AppSession.Store.Save(); AppSession.Store.NoteConversation(e.ConversationId); }
                FinishTurn(e.Text, e.Usage);
                if (_queue.Count > 0)
                {
                    // fila segue sozinha ao fim do turno; após ■ Parar espera o técnico, a não ser que ele tenha pedido "interromper e enviar"
                    if (e.Text != "(interrompido)" || _drainAfterCancel) { _drainAfterCancel = false; _ = DrainQueueAsync(); }
                }
                break;
            case EngineEventKind.Error:
                FinishTurn(null);
                if (e.IsAuth) OnAuthNeeded();
                else if (e.IsQuota) AddNotice("Limite de uso da conta Google atingido", FriendlyQuota(e.Text), true);
                else AddNotice("A IA retornou um erro", e.Text, true);
                _quotaHit = e.IsQuota;
                SetEngineState(e.IsQuota ? "Sem cota" : "Erro", Pal.Warn);
                break;
            case EngineEventKind.ConversationLost:
                _ = RecoverConversationAsync();
                break;
            case EngineEventKind.Exited:
                if (!_quotaHit) SetEngineState("Motor parou", Pal.Bad);
                SetStatus(_quotaHit ? "Sem cota na conta Google. Tente novamente quando renovar." : "O motor de IA parou. Envie uma mensagem para reiniciá-lo.");
                _engineDead = true;
                FinishTurn(null);
                break;
        }
    });

    private bool _engineDead, _quotaHit;

    private static string FriendlyQuota(string raw)
    {
        int i = raw.IndexOf("Resets in", StringComparison.OrdinalIgnoreCase);
        string reset = i >= 0 ? raw[i..].Replace("Resets in", "Renova em").TrimEnd('.') : "";
        return $"A cota individual desta conta acabou. {reset}. Você pode esperar a renovação ou trocar a sessão por outra conta.".Replace(" .", ".");
    }

    // ================= enviar =================
    private async Task SendFromInputAsync()
    {
        // Enviar encerra o ditado: termina de converter o que foi falado e só então envia
        if (_rec != null) await StopAndTranscribeAsync();
        else while (_voiceBusy) await Task.Delay(100);
        string text = _input.Text?.Trim() ?? "";
        if (text.Length == 0 && _attachments.Count == 0) return;
        if (_engine == null) { SetStatus("A IA ainda não está pronta."); return; }
        if (text.Length == 0) text = "Analise o(s) arquivo(s) anexado(s).";
        _input.Text = "";
        _stopped = false;
        var (ai, show) = TakeAttachments(text);
        // IA trabalhando (ou já há mensagens esperando): entra na fila em vez de bloquear
        if (_engine.Busy || _queue.Count > 0)
        {
            EnqueueMessage(text + ai, text + show, false);
            if (!_engine.Busy) await DrainQueueAsync();
            return;
        }
        await SendUserAsync(text + ai, text + show, false);
    }

    private async Task SendUserAsync(string prompt, string display, bool broad, bool showBubble = true)
    {
        if (_engine == null && !_engineDead) { if (showBubble) _input.Text = display; SetStatus("A IA ainda não está pronta."); return; }
        if (_engineDead)
        {
            _engineDead = false; AgyAuth.Needed = false;
            await StartEngineAsync();
            if (_engine == null || _engineDead) { if (showBubble) _input.Text = display; return; }   // a mensagem volta para a caixa
        }
        if (_engine == null) return;
        if (_engine.Busy) { SetStatus("Aguarde a resposta atual (ou clique em Parar)."); return; }
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        _stopped = false;

        if (showBubble)   // mensagens vindas da fila já têm bolha e já foram registradas
        {
            AddUserBubble(display);
            AppSession.Store.Log("usuario", PcStore.Trunc(display, 400));
            AppSession.Store.AppendChat("user", display);
        }

        _lastPrompt = prompt; _lastBroad = broad; _turnInFlight = true;
        string payload = ComposePayload(prompt, broad);

        BeginLiveBubble();
        SetBusyUi(true);
        try { await _engine.SendAsync(payload); }
        catch (Exception ex)
        {
            FinishTurn(null);
            AddNotice("Falha ao enviar", ex.Message, true);
            _engineDead = true;
        }
    }

    private string _lastPrompt = "";
    private bool _lastBroad, _turnInFlight;

    private string ComposePayload(string prompt, bool broad)
    {
        var payload = new StringBuilder();
        if (!_contextSent)
        {
            payload.AppendLine(Prompts.Context(AppSession.Machine, _mode, _resumeText, SubagentsOn)); _newRules.Clear();
            _contextSent = true; _resumeText = null; _modePrefix = null; _subNote = null;
        }
        else if (_modePrefix != null) { payload.AppendLine($"[{_modePrefix}]"); _modePrefix = null; }
        if (_subNote != null) { payload.AppendLine(_subNote); _subNote = null; }
        if (_interrupted)
        {
            payload.AppendLine("[O técnico interrompeu o seu trabalho anterior" + (_interruptCmd != null ? $" enquanto rodava: {ClipCmd(_interruptCmd)}" : "")
                + ". Isso pode ter ficado incompleto: confira o estado atual antes de continuar e não presuma que terminou.]");
            _interrupted = false; _interruptCmd = null;
        }
        if (_newRules.Count > 0) { foreach (var r in _newRules) payload.AppendLine($"[NOVA REGRA DO TÉCNICO, vale daqui em diante: {r}]"); _newRules.Clear(); }
        if (broad && _mode != EngineMode.Completo) payload.AppendLine("[O técnico autorizou investigação ampla neste pedido.]");
        payload.Append(prompt);
        return payload.ToString();
    }

    /// <summary>A conversa guardada não existe mais (ex.: pasta do motor apagada): recomeça com o resumo do histórico.</summary>
    private async Task RecoverConversationAsync()
    {
        SetStatus("Conversa anterior não encontrada; recomeçando com o resumo do histórico…", true);
        AppSession.Store.State.ConversationId = null; AppSession.Store.Save();
        AppSession.Store.Log("nota", "Conversa anterior não encontrada; nova conversa iniciada com o resumo.");
        _contextSent = false;
        _resumeText = AppSession.Store.BuildEngagementSummary(AppSession.Store.CurrentEngagement()?.Number ?? 0);
        bool resend = _turnInFlight;
        await StartEngineAsync();
        if (resend && _engine != null)
        {
            try { await _engine.SendAsync(ComposePayload(_lastPrompt, _lastBroad)); }
            catch (Exception ex) { FinishTurn(null); AddNotice("Falha ao reenviar", ex.Message, true); _engineDead = true; }
        }
    }

    // Conversa longa: o agy reenvia o histórico inteiro a cada turno, então a entrada por turno só cresce
    // (medido: 43 mil de entrada para uma pergunta trivial após 4 turnos com saídas grandes; `agy conversations compact` não reduz isso).
    // O limite é uma heurística nossa, não um valor oficial.
    private const long LongConvInput = 100_000;
    private bool _longOffered;

    private Control LongConvCard(TokenUsage u)
    {
        var go = new Button { Content = "Continuar com resumo", Classes = { "primary" }, Padding = new Thickness(12, 6) };
        var skip = new Button { Content = "Ignorar", Classes = { "ghost" }, Padding = new Thickness(12, 6) };
        var card = new Border
        {
            Background = Pal.B("#1F1A0E"), BorderBrush = Pal.B(Pal.Gold), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(go); row.Children.Add(skip);
        card.Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = "Conversa longa", FontWeight = FontWeight.SemiBold, Foreground = Pal.B(Pal.Gold) },
                new TextBlock { Text = $"Cada resposta já reenvia {TokenUsage.K(u.Input)} tokens de histórico. Reiniciar com o resumo do atendimento reduz esse gasto; o que já foi feito continua registrado.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 },
                row
            }
        };
        skip.Click += (_, _) => card.IsVisible = false;
        go.Click += async (_, _) =>
        {
            if (_engine == null || _engine.Busy || _queue.Count > 0) { SetStatus("Espere a IA terminar antes de reiniciar a conversa.", true); return; }
            card.IsVisible = false;
            await RestartWithSummaryAsync();
        };
        return card;
    }

    private async Task RestartWithSummaryAsync()
    {
        var store = AppSession.Store;
        store.State.ConversationId = null; store.Save();
        store.Log("nota", "Conversa reiniciada com o resumo do atendimento para reduzir o gasto de tokens.");
        _contextSent = false; _longOffered = false;
        _resumeText = store.BuildEngagementSummary(store.CurrentEngagement()?.Number ?? 0);
        await StartEngineAsync();
        AddNotice("Conversa reiniciada", "A IA recomeçou com o resumo do atendimento. O histórico acima continua visível e registrado.", false);
    }

    private void SetBusyUi(bool busy)
    {
        _stopBtn.IsVisible = busy;   // Enviar continua ativo: o que for escrito agora entra na fila
        foreach (var c in _chips.Children.OfType<Button>()) c.IsEnabled = !busy;
        if (busy) SetEngineState("Pensando…", Pal.Gold);
        else if (!_engineDead) SetEngineState("IA pronta", Pal.Ok);
    }

    // ================= bolhas =================
    /// <summary>Texto da mensagem do técnico, com senhas escondidas (clique para ver).</summary>
    private static SelectableTextBlock UserText(string text)
    {
        var tb = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#FFE9B8") };
        var inl = new Avalonia.Controls.Documents.InlineCollection();
        Secrets.AddRun(inl, Secrets.Mark(text));
        tb.Inlines = inl;
        return tb;
    }

    private void AddUserBubble(string text)
    {
        var b = new Border
        {
            Background = Pal.B("#2A2412"), BorderBrush = Pal.B("#5A4616"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(14, 10), MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = UserText(text)
        };
        _chatPanel.Children.Add(new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Right, Children = { b, BubbleActions(text, true) } }); ScrollEnd();
    }

    private void BeginLiveBubble()
    {
        _sb = new StringBuilder(); _stepsDone = 0;
        _liveActivity = new TextBlock { Text = "Pensando…", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _liveSpin = new Spinner { Width = 14, Height = 14, Thickness = 2, VerticalAlignment = VerticalAlignment.Center };
        _liveContent = new ContentControl { Content = null };

        var logoHost = new Grid { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top }; logoHost.Children.Add(new Logo());
        var activity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _liveSpin, _liveActivity } };
        var card = new Border
        {
            Background = Pal.B("#10151D"), BorderBrush = Pal.B("#232C3B"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4), Padding = new Thickness(14, 10), MaxWidth = 760,
            Child = _liveCardPanel = new StackPanel { Spacing = 8, Children = { activity, BuildLiveLog(), _liveContent } }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), HorizontalAlignment = HorizontalAlignment.Left };
        card.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(card, 1);
        row.Children.Add(logoHost); row.Children.Add(card);
        _chatPanel.Children.Add(row); ScrollEnd();

        StartLiveLog();
        _renderTimer?.Stop();
        _renderTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Normal, (_, _) =>
        {
            if (!_dirty || _sb == null || _liveContent == null) return;
            _dirty = false;
            _liveContent.Content = MarkdownLite.Build(StripRules(_sb.ToString()));
            ScrollEnd();
        });
        _renderTimer.Start();
    }

    private long _tokSession;   // tokens gastos nesta sessão do app (gerente + subagentes), como o agy informa

    private void FinishTurn(string? finalText, TokenUsage? usage = null)
    {
        if (usage != null) _tokSession += usage.Total;
        _ = RefreshQuotaAsync();
        _renderTimer?.Stop();
        StopLiveLog(true);
        if (_sb != null && _liveContent != null)
        {
            string text = _sb.Length > 0 ? _sb.ToString() : (finalText ?? "");
            var suggested = ExtractRules(ref text);
            var tasks = finalText == "(interrompido)" ? new List<(string name, string instr)>() : ExtractTasks(ref text);
            if (tasks.Count > 0 && text.Trim().Length == 0)
                _liveContent.Content = new TextBlock { Text = "Delegando: " + string.Join(", ", tasks.Select(t => t.name)) + "…", Classes = { "muted" } };
            else if (text.Trim().Length > 0 && text != "(interrompido)")
            {
                _liveContent.Content = MarkdownLite.Build(text.TrimEnd());
                AppSession.Store.Log("ia", PcStore.Trunc(text.Trim(), 500));
                AppSession.Store.AppendChat("ia", text.TrimEnd());
                _liveCardPanel?.Children.Add(BubbleActions(text.TrimEnd(), false));
                foreach (var s in suggested) _liveCardPanel?.Children.Add(RuleSuggestion(s));
            }
            else if (finalText == "(interrompido)") _liveContent.Content = new TextBlock { Text = "Interrompido.", Classes = { "muted" } };
            if (_liveActivity != null) _liveActivity.Text = _stepsDone > 0 ? $"{_stepsDone} ação(ões) executada(s)" : "Concluído";
            if (_liveSpin != null) _liveSpin.IsVisible = false;
            if (usage != null) _liveCardPanel?.Children.Add(new TextBlock { Text = "⚡ " + usage.Label(), Classes = { "muted" }, FontSize = 10.5 });
            if (tasks.Count > 0) DispatchTasks(tasks);
            if (usage != null && usage.Input >= LongConvInput && !_longOffered && finalText != "(interrompido)") { _longOffered = true; _liveCardPanel?.Children.Add(LongConvCard(usage)); }
        }
        _sb = null; _liveContent = null; _liveActivity = null; _liveSpin = null; _turnInFlight = false; _runningCmd = null;
        SetBusyUi(false);
        RefreshQueueUi();
        SetStatus("Pronto." + (_tokSession > 0 ? $" · {TokenUsage.K(_tokSession)} tokens nesta sessão" : ""));
        ScrollEnd();
    }

    private void AddNotice(string title, string detail, bool bad)
    {
        var c = bad ? Pal.Warn : Pal.Teal;
        var b = new Border
        {
            Background = Pal.B("#1F1A0E"), BorderBrush = Pal.B(c), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) },
                    new SelectableTextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Foreground = Pal.B("#D9C9A0") }
                }
            }
        };
        if (_welcome != null) { _chatPanel.Children.Remove(_welcome); _welcome = null; }
        _chatPanel.Children.Add(b); ScrollEnd();
    }

    private void ShowBanner(string title, string text, Color c, bool withHistory = false, bool resumeButton = false)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Pal.B(c) });
        body.Children.Add(new TextBlock { Text = text, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        if (resumeButton)
        {
            var b = new Button { Content = "Continuar de onde paramos", Classes = { "primary" }, Padding = new Thickness(12, 6) };
            b.Click += (_, _) => { _banner.IsVisible = false; _input.Focus(); };
            var chk = new Button { Content = "Conferir o que foi feito", Classes = { "ghost" }, Padding = new Thickness(12, 6) };
            ToolTip.SetTip(chk, "Pede à IA para revisar o atendimento anterior (sem alterar nada)");
            chk.Click += (_, _) => { _banner.IsVisible = false; _ = SendUserAsync("Retome o atendimento deste PC: revise o que foi feito antes, confira se o reparo funcionou e liste o que ainda falta testar. Não altere nada ainda; me diga o que verificou.", "Conferir o que foi feito", false); };
            btns.Children.Add(b); btns.Children.Add(chk);
        }
        if (withHistory)
        {
            var h = new Button { Content = "Ver histórico deste PC", Classes = { "ghost" }, Padding = new Thickness(12, 6) };
            h.Click += (_, _) => ShowTab(false);
            btns.Children.Add(h);
        }
        if (btns.Children.Count > 0) body.Children.Add(btns);
        _banner.Background = Pal.B("#12171F"); _banner.BorderBrush = Pal.B(c); _banner.BorderThickness = new Thickness(1);
        _banner.CornerRadius = new CornerRadius(12); _banner.Padding = new Thickness(14, 10); _banner.Child = body; _banner.IsVisible = true;
    }

    private void ScrollEnd() => Dispatcher.UIThread.Post(() => _chatScroll.ScrollToEnd(), DispatcherPriority.Background);

    // ================= histórico =================
    private void RefreshRawTimeline()
    {
        _histList.Children.Clear();
        var s = AppSession.Store.State; var m = AppSession.Machine;
        _histList.Children.Add(new TextBlock { Text = "Histórico deste PC", FontSize = 18, FontWeight = FontWeight.SemiBold });
        _histList.Children.Add(new TextBlock
        {
            Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
            Text = $"{m.Hostname} ({m.MachineId}) · primeiro atendimento em {s.FirstSeen:dd/MM/yyyy HH:mm} · aberto {s.Runs}x · guardado no pendrive em Dados\\pcs\\{m.MachineId}"
        });
        var items = AppSession.Store.ReadTimeline();
        items.Reverse();
        if (items.Count == 0) _histList.Children.Add(new TextBlock { Text = "Ainda não há registros.", Classes = { "muted" } });
        foreach (var e in items.Take(300))
        {
            var (label, color) = e.Kind switch
            {
                "inicio" => ("INÍCIO", Pal.Teal), "reboot" => ("REINÍCIO", Pal.Gold), "usuario" => ("VOCÊ", Color.Parse("#FFE9B8")),
                "acao" => ("AÇÃO", Pal.Teal), "ia" => ("IA", Color.Parse("#B8C2D4")), "fim" => ("FIM", Pal.Muted), _ => ("NOTA", Pal.Muted)
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("92,76,*") };
            row.Children.Add(new TextBlock { Text = e.Ts.ToString("dd/MM HH:mm"), Classes = { "muted", "mono" }, FontSize = 11.5 });
            var tag = new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Pal.B(color), VerticalAlignment = VerticalAlignment.Center };
            var shownText = e.Kind == "ia" ? PcStore.Trunc(System.Text.RegularExpressions.Regex.Replace(e.Text, @"\s*\n\s*", " "), 260) : e.Text;
            var txt = new SelectableTextBlock { Text = shownText, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            Grid.SetColumn(tag, 1); Grid.SetColumn(txt, 2);
            row.Children.Add(tag); row.Children.Add(txt);
            _histList.Children.Add(new Border { Padding = new Thickness(0, 6), BorderBrush = Pal.B("#1C2432"), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
        }
    }
}
