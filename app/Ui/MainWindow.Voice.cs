using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Ditado por voz: grava do microfone, transcreve localmente (Whisper embutido no .exe) e põe o texto na caixa para o técnico revisar.</summary>
public sealed partial class MainWindow
{
    private Button? _micBtn;
    private MicRecorder? _rec;
    private DispatcherTimer? _recTimer;
    private DateTime _recStart;
    private bool _voiceBusy;
    private const int MaxRecSeconds = 120;

    // Ícones vetoriais (os emojis saem desalinhados e mudam de aparência entre PCs)
    private static Control MicIcon(IBrush color) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse("M12,14 A3,3 0 0 0 15,11 L15,6 A3,3 0 0 0 9,6 L9,11 A3,3 0 0 0 12,14 Z M18,11 A6,6 0 0 1 6,11 M12,17 L12,21 M8.5,21 L15.5,21"),
        Stroke = color, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Stretch = Stretch.Uniform, Width = 18, Height = 18
    };
    private static Control StopIcon() => new Border { Width = 13, Height = 13, CornerRadius = new CornerRadius(3), Background = Pal.B(Pal.Bad) };

    private Button BuildMicButton()
    {
        _micBtn = new Button { Content = MicIcon(Pal.B("#E7ECF3")), Classes = { "ghost" }, Margin = new Thickness(10, 0, 0, 0), Width = 46, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(_micBtn, "Falar em vez de digitar: clique, fale e clique de novo. A conversão em texto é feita neste PC, sem gastar a cota da IA.");
        Avalonia.Automation.AutomationProperties.SetName(_micBtn, "Falar (ditado por voz)");
        _micBtn.Click += async (_, _) => await ToggleMicAsync();
        return _micBtn;
    }

    private void MicIdle() { _micBtn!.IsEnabled = true; _micBtn.Content = MicIcon(Pal.B("#E7ECF3")); }

    // Ditado ao vivo: a cada ~2 s o trecho gravado é convertido e o texto aparece na caixa enquanto o técnico fala.
    private string _voiceBase = "", _voiceDone = "";
    private int _voiceOffset;
    private CancellationTokenSource? _liveCts;
    private Task? _liveTask;

    private static string Join(params string[] parts) => string.Join(" ", parts.Where(p => p.Length > 0).Select(p => p.Trim()));

    private void ShowVoiceText(string partial)
    {
        _input.Text = Join(_voiceBase, _voiceDone, partial);
        _input.CaretIndex = _input.Text.Length;
    }

    private async Task LiveLoopAsync(MicRecorder rec, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1800, ct); } catch (OperationCanceledException) { return; }
            try
            {
                var win = rec.Snapshot(_voiceOffset);
                if (win.Length < 24000 || Transcriber.Peak(win) < 0.01f) continue;   // menos de 1,5 s ou silêncio
                string txt = await Transcriber.RunAsync(win);
                if (ct.IsCancellationRequested) return;
                if (win.Length > 16000 * 20)
                {
                    // trecho longo: fecha o que já foi dito, cortando no ponto mais silencioso dos últimos segundos (não no meio de uma palavra)
                    int cut = QuietestPoint(win, win.Length - 16000 * 8, win.Length - 16000);
                    string fin = await Transcriber.RunAsync(win[..cut]);
                    if (ct.IsCancellationRequested) return;
                    _voiceDone = Join(_voiceDone, fin); _voiceOffset += cut;
                    txt = await Transcriber.RunAsync(win[cut..]);
                    if (ct.IsCancellationRequested) return;
                }
                string p = txt;
                await Dispatcher.UIThread.InvokeAsync(() => ShowVoiceText(p));
            }
            catch (Exception ex) { Paths.Log("voz ao vivo: " + ex.Message); }
        }
    }

    private static int QuietestPoint(float[] s, int from, int to)
    {
        int best = to; double bestE = double.MaxValue;
        for (int i = from; i + 1600 <= to; i += 800)
        {
            double e = 0; for (int k = 0; k < 1600; k++) e += s[i + k] * s[i + k];
            if (e < bestE) { bestE = e; best = i + 800; }
        }
        return best;
    }

    private async Task ToggleMicAsync()
    {
        if (_voiceBusy) return;
        if (_rec != null) { await StopAndTranscribeAsync(); return; }

        if (!MicRecorder.HasDevice) { SetStatus("Nenhum microfone encontrado neste PC."); return; }
        _voiceBusy = true;
        try
        {
            SetStatus("Preparando o reconhecimento de voz…", true);
            if (!await VoiceAssets.EnsureAsync(new Progress<string>(m => SetStatus(m, true)))) { SetStatus("Este build não traz o reconhecimento de voz."); return; }
        }
        catch (Exception ex) { Paths.Log("voz: " + ex.Message); SetStatus("Não consegui preparar a voz: " + ex.Message); return; }
        finally { _voiceBusy = false; }

        try
        {
            _rec = new MicRecorder(); _rec.Start();
        }
        catch (Exception ex)
        {
            _rec?.Dispose(); _rec = null;
            Paths.Log("mic: " + ex.Message);
            SetStatus("Não consegui usar o microfone. Confira em Configurações > Privacidade > Microfone se o acesso está liberado.");
            return;
        }
        _recStart = DateTime.Now;
        _voiceBase = (_input.Text ?? "").Trim(); _voiceDone = ""; _voiceOffset = 0;
        _input.IsReadOnly = true;   // o texto vai aparecendo; para corrigir, pare a gravação
        _micBtn!.Content = StopIcon();
        _liveCts = new CancellationTokenSource();
        _liveTask = Task.Run(() => LiveLoopAsync(_rec, _liveCts.Token));
        _recTimer?.Stop();
        _recTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, async (_, _) =>
        {
            int s = (int)(DateTime.Now - _recStart).TotalSeconds;
            SetStatus($"Gravando… {s / 60}:{s % 60:00}  (clique no quadrado para parar e corrigir)", true);
            if (s >= MaxRecSeconds) await StopAndTranscribeAsync();
        });
        _recTimer.Start();
        SetStatus("Gravando… fale agora. O texto aparece na caixa; clique no quadrado vermelho para parar e corrigir.", true);
    }

    private async Task StopAndTranscribeAsync()
    {
        if (_rec == null || _voiceBusy) return;
        _voiceBusy = true;
        _recTimer?.Stop();
        var rec = _rec; _rec = null;
        _micBtn!.IsEnabled = false; _micBtn.Content = new TextBlock { Text = "…", FontSize = 16 };
        SetStatus("Finalizando o texto…", true);
        string tail = "";
        try
        {
            _liveCts?.Cancel();
            try { if (_liveTask != null) await _liveTask; } catch { }
            var samples = await Task.Run(() => rec.Stop());
            rec.Dispose();
            var rest = _voiceOffset < samples.Length ? samples[_voiceOffset..] : Array.Empty<float>();
            if (rest.Length >= 8000 && Transcriber.Peak(rest) >= 0.01f) tail = await Task.Run(() => Transcriber.RunAsync(rest));
        }
        catch (Exception ex) { Paths.Log("voz: " + ex.Message); SetStatus("Não consegui converter a fala: " + ex.Message); }
        finally { _input.IsReadOnly = false; MicIdle(); _voiceBusy = false; }

        ShowVoiceText(tail);
        _input.Focus(); _input.CaretIndex = (_input.Text ?? "").Length;
        bool said = _voiceDone.Length > 0 || tail.Length > 0;
        SetStatus(said ? "Texto da fala inserido. Revise, corrija se precisar e envie. Clique no microfone para continuar falando." : "Não captei nada. Tente falar mais perto do microfone.");
    }
}
