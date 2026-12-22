using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Ditado em tempo real editavel: usa RealtimeDictationSession + LiveTextMerger.
/// O TextBox permanece sempre editavel durante a gravacao; edicoes manuais no trecho vivo
/// invalidam resultados em voo para nunca sobrescrever correcoes do tecnico.
/// </summary>
public sealed partial class MainWindow
{
    private Button? _micBtn;
    private RealtimeDictationSession? _dictation;
    private readonly LiveTextMerger _voiceMerger = new();
    private string _voiceContextTail = "";
    private bool _applyingVoiceText;
    private bool _voiceBusy;
    private bool _voicePulse;
    private DispatcherTimer? _voicePulseTimer;
    private DateTime _recStart;
    private const int MaxRecSeconds = 120;

    private static Control MicIcon(IBrush color) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse("M12,14 A3,3 0 0 0 15,11 L15,6 A3,3 0 0 0 9,6 L9,11 A3,3 0 0 0 12,14 Z M18,11 A6,6 0 0 1 6,11 M12,17 L12,21 M8.5,21 L15.5,21"),
        Stroke = color,
        StrokeThickness = 1.8,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Stretch = Stretch.Uniform,
        Width = 17,
        Height = 17
    };

    private static Control StopMicIcon() => new Border
    {
        Width = 11,
        Height = 11,
        CornerRadius = new CornerRadius(2.5),
        Background = Pal.B(Pal.Bad)
    };

    private Button BuildMicButton()
    {
        _micBtn = new Button
        {
            Content = MicIcon(Pal.B(Pal.Text)),
            Classes = { "subtle" },
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(_micBtn, "Ditado ao vivo: fale e corrija qualquer palavra na caixa enquanto grava (local, 0 tokens).");
        Avalonia.Automation.AutomationProperties.SetName(_micBtn, "Falar (ditado ao vivo)");
        _micBtn.Click += async (_, _) => await ToggleMicAsync();
        return _micBtn;
    }

    private void UpdateVoiceContextTail()
    {
        string text = _input.Text ?? "";
        int len = Math.Clamp(_voiceMerger.LiveStart, 0, text.Length);
        if (len <= 0)
        {
            Volatile.Write(ref _voiceContextTail, "");
            return;
        }
        int start = Math.Max(0, len - 140);
        Volatile.Write(ref _voiceContextTail, text.Substring(start, len - start));
    }

    private void SetupVoiceTextSync()
    {
        _input.TextChanged += (_, _) =>
        {
            if (_applyingVoiceText || _dictation?.IsActive != true) return;
            bool correctedLive = _voiceMerger.OnUserEdited(_input.Text ?? "", _input.CaretIndex);
            UpdateVoiceContextTail();
            if (correctedLive)
            {
                _dictation.NotifyUserCorrectedLiveSpan();
            }
        };
    }

    private void RefreshMicVisuals()
    {
        if (_micBtn == null) return;
        if (_dictation?.IsActive == true)
        {
            _micBtn.Content = StopMicIcon();
            _micBtn.BorderThickness = new Thickness(1);
            _micBtn.BorderBrush = Pal.B(_voicePulse ? Pal.Bad : Pal.Gold);
            _micBtn.Background = Pal.B(_voicePulse ? Pal.BadSoft : Pal.AccentSoft);
        }
        else
        {
            _micBtn.Content = MicIcon(Pal.B(Pal.Text));
            _micBtn.BorderThickness = new Thickness(0);
            _micBtn.Background = Brushes.Transparent;
        }
    }

    private void MicIdle()
    {
        _voicePulseTimer?.Stop();
        _voicePulse = false;
        if (_micBtn != null)
        {
            _micBtn.IsEnabled = true;
            RefreshMicVisuals();
        }
        RefreshComposerVisuals();
    }

    private void ApplyVoiceFragment(string fragment, bool commit)
    {
        if (_dictation == null) return;
        var current = _input.Text ?? "";
        var (text, caret, selStart, selEnd) = _voiceMerger.ApplyVoiceUpdate(
            current,
            _input.CaretIndex,
            _input.SelectionStart,
            _input.SelectionEnd,
            fragment,
            commit);
        UpdateVoiceContextTail();

        _applyingVoiceText = true;
        try
        {
            _input.Text = text;
            _input.SelectionStart = selStart;
            _input.SelectionEnd = selEnd;
            _input.CaretIndex = caret;
        }
        finally
        {
            _applyingVoiceText = false;
        }
    }

    private async Task ToggleMicAsync()
    {
        if (_voiceBusy) return;
        if (_dictation != null)
        {
            await StopVoiceForSendAsync(fromUserStop: true);
            return;
        }

        if (!MicRecorder.HasDevice)
        {
            SetStatus("Nenhum microfone encontrado neste PC.");
            return;
        }

        _voiceBusy = true;
        try
        {
            SetStatus("Preparando o reconhecimento de voz…", true);
            if (!await VoiceAssets.EnsureAsync(new Progress<string>(m => SetStatus(m, true))))
            {
                SetStatus("Este build não traz o reconhecimento de voz.");
                return;
            }
        }
        catch (Exception ex)
        {
            Paths.Log("voz: " + ex.Message);
            SetStatus("Não consegui preparar a voz: " + ex.Message);
            return;
        }
        finally
        {
            _voiceBusy = false;
        }

        var session = new RealtimeDictationSession(() => Volatile.Read(ref _voiceContextTail));
        session.FragmentUpdated += (fragment, commit) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_dictation, session)) return;
                ApplyVoiceFragment(fragment, commit);
            });

        try
        {
            _voiceMerger.Reset(_input.Text ?? "");
            UpdateVoiceContextTail();
            _dictation = session;
            session.Start();
        }
        catch (Exception ex)
        {
            _dictation = null;
            session.Dispose();
            Paths.Log("mic: " + ex.Message);
            SetStatus("Não consegui usar o microfone. Confira em Configurações > Privacidade > Microfone.");
            MicIdle();
            return;
        }

        // Mantem a caixa sempre editavel durante o ditado.
        _input.IsReadOnly = false;
        _recStart = DateTime.Now;
        RefreshMicVisuals();
        RefreshComposerVisuals();

        _voicePulseTimer?.Stop();
        _voicePulseTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(550), DispatcherPriority.Normal, async (_, _) =>
        {
            _voicePulse = !_voicePulse;
            RefreshMicVisuals();
            RefreshComposerVisuals();
            int s = (int)(DateTime.Now - _recStart).TotalSeconds;
            if (s >= MaxRecSeconds)
                await StopVoiceForSendAsync(fromUserStop: true);
        });
        _voicePulseTimer.Start();
        SetStatus("Ditado ao vivo - fale e corrija qualquer palavra na caixa", true);
    }

    private void CancelVoiceImmediate()
    {
        var session = _dictation;
        _dictation = null;
        Volatile.Write(ref _voiceContextTail, "");
        if (session != null)
        {
            try { session.CancelImmediate(); } catch { }
            try { session.Dispose(); } catch { }
        }
        _input.IsReadOnly = false;
        MicIdle();
        SetStatus("Ditado cancelado.");
    }

    private async Task StopVoiceForSendAsync(bool fromUserStop = false)
    {
        var session = _dictation;
        if (session == null || _voiceBusy) return;
        _voiceBusy = true;
        _voicePulseTimer?.Stop();
        if (_micBtn != null)
        {
            _micBtn.IsEnabled = false;
            _micBtn.Content = new TextBlock { Text = "…", FontSize = 14 };
        }
        SetStatus("Finalizando o ditado…", true);
        try
        {
            string tail = await session.StopAsync();
            // Desvincula _dictation antes de aplicar o tail final para impedir duplicacao com FragmentUpdated ja postado
            _dictation = null;
            if (!string.IsNullOrEmpty(tail))
                ApplyVoiceFragment(tail, commit: true);
        }
        catch (Exception ex)
        {
            Paths.Log("voz stop: " + ex.Message);
            SetStatus("Não consegui concluir o ditado: " + ex.Message);
        }
        finally
        {
            _dictation = null;
            Volatile.Write(ref _voiceContextTail, "");
            try { session.Dispose(); } catch { }
            _input.IsReadOnly = false;
            MicIdle();
            _voiceBusy = false;
        }

        if (fromUserStop)
        {
            _input.Focus();
            _input.CaretIndex = (_input.Text ?? "").Length;
            SetStatus("Ditado finalizado. Revise o texto na caixa e envie.");
        }
    }
}
