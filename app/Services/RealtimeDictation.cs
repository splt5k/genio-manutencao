using System.Diagnostics;

namespace Genio.Services;

/// <summary>
/// Mesclador determinístico de texto para ditado em tempo real: permite que o técnico edite
/// qualquer parte do campo enquanto a voz continua transcrevendo no trecho vivo sem perder edições.
/// </summary>
public sealed class LiveTextMerger
{
    public int LiveStart { get; private set; }
    public int LiveLength { get; private set; }
    public string LastKnownText { get; private set; } = "";
    public bool UserCorrectedSinceLastCommit { get; private set; }

    public void Reset(string initialText)
    {
        initialText ??= "";
        LiveStart = initialText.Length;
        LiveLength = 0;
        LastKnownText = initialText;
        UserCorrectedSinceLastCommit = false;
    }

    /// <summary>
    /// Reconcilia uma edição manual do usuário contra o trecho vivo atual.
    /// Retorna true se o usuário alterou/corrigiu dentro do trecho vivo (exige descartar transcrições em voo).
    /// </summary>
    public bool OnUserEdited(string newText, int caretIndex)
    {
        newText ??= "";
        if (newText == LastKnownText) return false;

        int oldLen = LastKnownText.Length;
        int newLen = newText.Length;
        int minLen = Math.Min(oldLen, newLen);

        int prefix = 0;
        while (prefix < minLen && LastKnownText[prefix] == newText[prefix]) prefix++;

        int suffix = 0;
        int maxSuffix = minLen - prefix;
        while (suffix < maxSuffix && LastKnownText[oldLen - 1 - suffix] == newText[newLen - 1 - suffix]) suffix++;

        int editStart = prefix;
        int editOldEnd = oldLen - suffix;
        int editNewEnd = newLen - suffix;
        int delta = newLen - oldLen;
        int liveEnd = LiveStart + LiveLength;

        // Caso 1: edição estritamente antes do trecho vivo -> desloca LiveStart e mantém ditado intacto.
        if (editOldEnd <= LiveStart)
        {
            LiveStart = Math.Clamp(LiveStart + delta, 0, newLen);
            LastKnownText = newText;
            return false;
        }

        // Caso 2: edição estritamente após o trecho vivo -> preserva LiveStart e LiveLength.
        if (editStart >= liveEnd)
        {
            LiveStart = Math.Clamp(LiveStart, 0, newLen);
            LiveLength = Math.Clamp(LiveLength, 0, newLen - LiveStart);
            LastKnownText = newText;
            return false;
        }

        // Caso 3: edição tocou ou sobrepôs o trecho vivo -> aceita correção do usuário como texto fixo.
        LiveStart = Math.Clamp(Math.Max(editNewEnd, liveEnd + delta), 0, newLen);
        LiveLength = 0;
        LastKnownText = newText;
        UserCorrectedSinceLastCommit = true;
        return true;
    }

    /// <summary>
    /// Aplica uma atualização parcial ou definitiva da voz somente em [LiveStart .. LiveStart + LiveLength],
    /// preservando edições concorrentes, cursor e seleção do usuário.
    /// </summary>
    public (string text, int caret, int selStart, int selEnd) ApplyVoiceUpdate(
        string currentText,
        int currentCaret,
        int currentSelStart,
        int currentSelEnd,
        string fragment,
        bool commit)
    {
        currentText ??= "";
        fragment ??= "";

        if (currentText != LastKnownText)
            OnUserEdited(currentText, currentCaret);

        int oldLiveStart = Math.Clamp(LiveStart, 0, currentText.Length);
        int oldLiveLength = Math.Clamp(LiveLength, 0, currentText.Length - oldLiveStart);
        int oldLiveEnd = oldLiveStart + oldLiveLength;

        string trimmed = fragment.Trim();
        bool needsLeadingSpace =
            trimmed.Length > 0 &&
            oldLiveStart > 0 &&
            !char.IsWhiteSpace(currentText[oldLiveStart - 1]);
        string inserted = trimmed.Length == 0 ? "" : (needsLeadingSpace ? " " + trimmed : trimmed);

        string result = string.Concat(
            currentText.AsSpan(0, oldLiveStart),
            inserted,
            currentText.AsSpan(oldLiveEnd));

        int newLiveEnd = oldLiveStart + inserted.Length;
        int delta = newLiveEnd - oldLiveEnd;

        bool wasCollapsed = currentSelStart == currentSelEnd;
        bool wasAtEnd = wasCollapsed && currentCaret == oldLiveEnd;

        int newCaret = MapPosition(currentCaret, oldLiveStart, oldLiveEnd, newLiveEnd, delta, wasAtEnd);
        int newSelStart = MapPosition(currentSelStart, oldLiveStart, oldLiveEnd, newLiveEnd, delta, wasAtEnd);
        int newSelEnd = MapPosition(currentSelEnd, oldLiveStart, oldLiveEnd, newLiveEnd, delta, wasAtEnd);

        newCaret = Math.Clamp(newCaret, 0, result.Length);
        newSelStart = Math.Clamp(newSelStart, 0, result.Length);
        newSelEnd = Math.Clamp(newSelEnd, 0, result.Length);

        if (commit)
        {
            LiveStart = newLiveEnd;
            LiveLength = 0;
            UserCorrectedSinceLastCommit = false;
        }
        else
        {
            LiveStart = oldLiveStart;
            LiveLength = inserted.Length;
        }
        LastKnownText = result;

        return (result, newCaret, newSelStart, newSelEnd);
    }

    private static int MapPosition(int pos, int oldStart, int oldEnd, int newEnd, int delta, bool atEndMoves)
    {
        if (pos < oldStart) return pos;
        if (pos == oldStart) return (oldStart == oldEnd && atEndMoves) ? newEnd : pos;
        if (pos > oldEnd) return pos + delta;
        // pos está em (oldStart .. oldEnd]
        return atEndMoves ? newEnd : Math.Min(pos, newEnd);
    }
}

/// <summary>
/// Sessão de ditado em tempo real: captura do microfone com VAD por energia,
/// atualizações incrementais do Whisper, commit por pausa natural ou corte no ponto mais silencioso.
/// </summary>
public sealed class RealtimeDictationSession : IDisposable
{
    private const int PollMs = 450;
    private const int MinSamples = 9600;            // 0,6 s em 16 kHz
    private const int MaxWindowSamples = 160_000;   // 10 s em 16 kHz
    private const int CutSearchSamples = 48_000;    // últimos 3 s
    private const int OverlapSamples = 4000;        // 250 ms em 16 kHz
    private const int CommitSilenceMs = 1150;
    public const int DefaultCommitSilenceMs = CommitSilenceMs;
    private const int TailMinSamples = 6400;        // 0,4 s em 16 kHz
    private const float SpeechPeakThreshold = 0.01f;
    private const float SpeechRmsThreshold = 0.012f;
    private const float SilenceRmsThreshold = 0.008f;

    private readonly MicRecorder _rec = new();
    private readonly CancellationTokenSource _loopCts = new();
    private readonly CancellationTokenSource _tailCts = new();
    private readonly object _stateLock = new();

    private Func<string>? _contextProvider;
    private Task? _loopTask;
    private int _voiceOffset;
    private int _gen;
    private bool _hadSpeech;
    private int _silenceMs;
    private string _lastPartial = "";
    private volatile bool _cancelled;
    private volatile bool _stopping;
    private bool _disposed;

    public event Action<string, bool>? FragmentUpdated;

    public RealtimeDictationSession(Func<string>? contextProvider = null)
    {
        _contextProvider = contextProvider;
    }

    public void SetContextProvider(Func<string>? provider) =>
        Volatile.Write(ref _contextProvider, provider);

    private string? ReadContextTail()
    {
        var provider = Volatile.Read(ref _contextProvider);
        if (provider == null) return null;
        try
        {
            string raw = (provider() ?? "").Trim();
            if (raw.Length == 0) return null;
            if (raw.Length > 120)
            {
                int cutIndex = raw.Length - 120;
                string slice = raw[cutIndex..];
                if (!char.IsWhiteSpace(raw[cutIndex - 1]))
                {
                    int space = slice.IndexOf(' ');
                    if (space >= 0 && space + 1 < slice.Length)
                        slice = slice[(space + 1)..];
                }
                raw = slice.Trim();
            }
            return raw.Length == 0 ? null : raw;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeContinuation(string text, string? contextTail)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(contextTail))
            return text;
        char last = contextTail.TrimEnd()[^1];
        if (last is '.' or '!' or '?' or '\n')
            return text;
        return System.Text.RegularExpressions.Regex.Replace(text, @"^(?:[.,;:]+\s*)", "").TrimStart();
    }

    public bool IsActive => !_cancelled && !_stopping && !_disposed && _loopTask != null && !_loopTask.IsCompleted;

    public void Start()
    {
        _rec.Start();
        _loopTask = Task.Run(() => LoopAsync(_loopCts.Token));
    }

    /// <summary>
    /// Deve ser chamado quando o usuário edita manualmente o trecho vivo: avança o offset para o
    /// ponto atual do áudio e invalida resultados em voo para nunca sobrescrever a correção.
    /// </summary>
    public void NotifyUserCorrectedLiveSpan()
    {
        lock (_stateLock)
        {
            _voiceOffset = _rec.Length;
            _hadSpeech = false;
            _silenceMs = 0;
            _lastPartial = "";
            Interlocked.Increment(ref _gen);
        }
    }

    /// <summary>Cancela imediatamente a sessão e o microfone (&lt; 50 ms) sem drenar áudio final.</summary>
    public void CancelImmediate()
    {
        _cancelled = true;
        Interlocked.Increment(ref _gen);
        try { _loopCts.Cancel(); } catch { }
        try { _tailCts.Cancel(); } catch { }
        _rec.StopImmediate();
        lock (_stateLock)
        {
            _hadSpeech = false;
            _silenceMs = 0;
            _lastPartial = "";
        }
    }

    /// <summary>Encerra o loop vivo e transcreve rapidamente a cauda pendente caso haja fala não confirmada.</summary>
    public async Task<string> StopAsync()
    {
        if (_cancelled) return "";
        _stopping = true;
        try { _loopCts.Cancel(); } catch { }

        if (_loopTask != null)
        {
            try { await _loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Paths.Log("ditado loop: " + ex.Message); }
        }

        if (_cancelled) return "";

        _rec.Stop();
        if (_cancelled) return "";

        int offset;
        int gen;
        string fallbackPartial;
        lock (_stateLock)
        {
            offset = _voiceOffset;
            gen = Volatile.Read(ref _gen);
            fallbackPartial = _lastPartial;
        }

        float[] tail = _rec.Snapshot(offset);
        if (tail.Length >= TailMinSamples && Transcriber.Peak(tail) >= SpeechPeakThreshold)
        {
            try
            {
                string? contextTail = ReadContextTail();
                string finalText = await Transcriber.RunAsync(tail, _tailCts.Token, contextTail: contextTail).ConfigureAwait(false);
                finalText = SanitizeContinuation(finalText, contextTail);
                if (!_cancelled && gen == Volatile.Read(ref _gen))
                {
                    lock (_stateLock)
                    {
                        _voiceOffset = offset + tail.Length;
                        _lastPartial = "";
                        _hadSpeech = false;
                        _silenceMs = 0;
                    }
                    if (!string.IsNullOrEmpty(finalText))
                        Emit(finalText, true);
                    return finalText;
                }
                return "";
            }
            catch (OperationCanceledException)
            {
                return "";
            }
            catch (Exception ex)
            {
                Paths.Log("ditado final: " + ex.Message);
            }
        }

        if (!_cancelled && gen == Volatile.Read(ref _gen) && !string.IsNullOrEmpty(fallbackPartial))
        {
            lock (_stateLock) _lastPartial = "";
            Emit(fallbackPartial, true);
            return fallbackPartial;
        }

        return "";
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        long lastTick = Stopwatch.GetTimestamp();
        while (!ct.IsCancellationRequested && !_cancelled)
        {
            try { await Task.Delay(PollMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            long now = Stopwatch.GetTimestamp();
            int elapsedMs = (int)Math.Clamp((now - lastTick) * 1000.0 / Stopwatch.Frequency, 1, 2000);
            lastTick = now;

            if (_cancelled || ct.IsCancellationRequested) break;

            float rms = _rec.RecentRms(300);
            int offset;
            int gen;
            bool hadSpeech;
            int silenceMs;
            lock (_stateLock)
            {
                offset = _voiceOffset;
                gen = Volatile.Read(ref _gen);
                if (rms >= SpeechRmsThreshold)
                    _hadSpeech = true;
                if (rms < SilenceRmsThreshold)
                    _silenceMs += elapsedMs;
                else
                    _silenceMs = 0;
                hadSpeech = _hadSpeech;
                silenceMs = _silenceMs;
            }

            float[] chunk = _rec.Snapshot(offset);
            if (chunk.Length < MinSamples) continue;

            float peak = Transcriber.Peak(chunk);
            if (peak >= SpeechPeakThreshold)
            {
                lock (_stateLock)
                {
                    _hadSpeech = true;
                    hadSpeech = true;
                }
            }

            if (!hadSpeech) continue;

            bool naturalPause = hadSpeech && silenceMs >= CommitSilenceMs;
            bool overWindow = chunk.Length >= MaxWindowSamples;

            try
            {
                string? contextTail = ReadContextTail();
                if (overWindow)
                {
                    int cut = FindQuietestOffset(chunk, CutSearchSamples);
                    float[] slice = (cut > MinSamples && cut < chunk.Length) ? chunk[..cut] : chunk;
                    string committed = await Transcriber.RunAsync(
                        slice,
                        ct,
                        seg => { if (!_cancelled && gen == Volatile.Read(ref _gen)) Emit(SanitizeContinuation(seg, contextTail), false); },
                        contextTail).ConfigureAwait(false);
                    committed = SanitizeContinuation(committed, contextTail);

                    if (!_cancelled && gen == Volatile.Read(ref _gen))
                    {
                        lock (_stateLock)
                        {
                            _voiceOffset = Math.Max(offset + 1, offset + slice.Length - OverlapSamples);
                            _hadSpeech = false;
                            _silenceMs = 0;
                            _lastPartial = "";
                        }
                        Emit(committed, true);
                    }
                }
                else
                {
                    string text = await Transcriber.RunAsync(
                        chunk,
                        ct,
                        seg => { if (!_cancelled && gen == Volatile.Read(ref _gen)) Emit(SanitizeContinuation(seg, contextTail), false); },
                        contextTail).ConfigureAwait(false);
                    text = SanitizeContinuation(text, contextTail);

                    if (!_cancelled && gen == Volatile.Read(ref _gen))
                    {
                        if (naturalPause)
                        {
                            lock (_stateLock)
                            {
                                _voiceOffset = offset + chunk.Length;
                                _hadSpeech = false;
                                _silenceMs = 0;
                                _lastPartial = "";
                            }
                            Emit(text, true);
                        }
                        else
                        {
                            bool changed;
                            lock (_stateLock)
                            {
                                changed = text != _lastPartial;
                                if (changed) _lastPartial = text;
                            }
                            if (changed) Emit(text, false);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Paths.Log("ditado: " + ex.Message);
            }
        }
    }

    private static int FindQuietestOffset(float[] chunk, int searchTailSamples)
    {
        const int frameSize = 1600; // 100 ms em 16 kHz
        int start = Math.Max(MinSamples, chunk.Length - searchTailSamples);
        if (chunk.Length - start < frameSize) return chunk.Length;

        int bestPos = chunk.Length;
        double bestEnergy = double.MaxValue;
        for (int pos = start; pos + frameSize <= chunk.Length; pos += frameSize)
        {
            double sum = 0;
            for (int i = 0; i < frameSize; i++)
            {
                float v = chunk[pos + i];
                sum += v * v;
            }
            if (sum < bestEnergy)
            {
                bestEnergy = sum;
                bestPos = pos + frameSize / 2;
            }
        }
        return bestPos;
    }

    private void Emit(string text, bool commit)
    {
        try { FragmentUpdated?.Invoke(text, commit); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelImmediate();
        _loopCts.Dispose();
        _tailCts.Dispose();
        _rec.Dispose();
    }
}
