using System.Reflection;
using System.Text;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Genio.Services;

/// <summary>
/// Voz 100% portátil: suporta layout não-single-file (pasta voz\ ou runtimes\ ao lado do .exe)
/// e fallback para recursos embutidos extraídos em data\voz na primeira utilização.
/// </summary>
public static class VoiceAssets
{
    private const string ModelRes = "voz.modelo";
    private const string NativePrefix = "voz.native.";
    private const string VulkanPrefix = "voz.native.vulkan.";

    public static string Dir => Paths.VoiceData;
    public static string ModelPath => System.IO.Path.Combine(Dir, "modelo.bin");
    private static string NativeDir => System.IO.Path.Combine(Dir, "runtimes", "win-x64");
    private static string VulkanDir => System.IO.Path.Combine(Dir, "runtimes", "vulkan", "win-x64");

    /// <summary>Qual motor de cálculo o Whisper carregou (para o log): placa de vídeo ou processador.</summary>
    public static string Runtime { get; set; } = "";

    private static readonly object LibLock = new();
    private static bool _libSet;

    /// <summary>True quando nao ha arquivo somente-cpu.txt em Data\voz ou AppDir\voz.</summary>
    private static bool IsCpuOnly() =>
        File.Exists(System.IO.Path.Combine(Paths.Data, "voz", "somente-cpu.txt")) ||
        File.Exists(System.IO.Path.Combine(Paths.AppDir, "voz", "somente-cpu.txt"));

    private static IEnumerable<string> CandidateBaseDirs()
    {
        string[] raw =
        {
            Paths.AppDir,
            System.IO.Path.Combine(Paths.AppDir, "voz"),
            System.IO.Path.Combine(Paths.Data, "voz"),
            Paths.BinDir,
            System.IO.Path.Combine(Paths.BinDir, "voz"),
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in raw)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string norm;
            try { norm = System.IO.Path.GetFullPath(dir).TrimEnd('\\', '/'); }
            catch { norm = dir.TrimEnd('\\', '/'); }
            if (seen.Add(norm)) yield return norm;
        }
    }

    private static bool HasVulkanRuntimeDir()
    {
        foreach (var b in CandidateBaseDirs())
        {
            string vk = System.IO.Path.Combine(b, "runtimes", "vulkan", "win-x64");
            if (!Directory.Exists(vk)) continue;
            try
            {
                if (Directory.EnumerateFiles(vk, "*.dll").Any()) return true;
            }
            catch { }
        }
        return false;
    }

    private static bool IsVulkanModelAllowed()
    {
        if (IsCpuOnly()) return false;
        if (RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan) return true;
        if (RuntimeOptions.LoadedLibrary != null) return false;
        return HasVulkanRuntimeDir();
    }

    private static string? FindModelFile(string fileName)
    {
        string[] candidates =
        {
            System.IO.Path.Combine(Paths.AppDir, "voz", fileName),
            System.IO.Path.Combine(Paths.Data, "voz", fileName),
            System.IO.Path.Combine(Paths.BinDir, "voz", fileName),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>Resolve o modelo leve padrao (modelo.bin): AppDir\voz, Data\voz, BinDir\voz ou ModelPath.</summary>
    public static string ResolveDefaultModelPath() =>
        FindModelFile("modelo.bin") ?? ModelPath;

    /// <summary>
    /// Resolve o caminho do modelo em ordem de prioridade.
    /// Quando Vulkan GPU esta permitido (sem somente-cpu.txt e com runtime Vulkan ou ja carregado),
    /// prefere modelo-pro.bin opcional; caso contrario usa modelo.bin leve universal.
    /// </summary>
    public static string ResolveModelPath()
    {
        if (IsVulkanModelAllowed())
        {
            string? proModel = FindModelFile("modelo-pro.bin");
            if (proModel != null) return proModel;
        }

        return ResolveDefaultModelPath();
    }

    /// <summary>Lista os diretórios nativos existentes (CPU win-x64 e vulkan\win-x64) em ordem de prioridade.</summary>
    public static string[] ResolveNativeDirs()
    {
        var found = new List<string>();
        foreach (var b in CandidateBaseDirs())
        {
            string cpu = System.IO.Path.Combine(b, "runtimes", "win-x64");
            if (Directory.Exists(cpu)) found.Add(cpu);
            string vk = System.IO.Path.Combine(b, "runtimes", "vulkan", "win-x64");
            if (Directory.Exists(vk)) found.Add(vk);
        }
        return found.ToArray();
    }

    /// <summary>True se o modelo existir em disco ou vier embutido no executável.</summary>
    public static bool Available =>
        File.Exists(ResolveModelPath()) ||
        Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains(ModelRes);

    /// <summary>
    /// Extrai apenas o que faltar dos recursos embutidos (quando existirem) e sempre configura PATH,
    /// RuntimeOptions.LibraryPath e RuntimeLibraryOrder caso whisper.dll esteja presente em algum diretório resolvido.
    /// </summary>
    public static async Task<bool> EnsureAsync(IProgress<string>? status = null)
    {
        var asm = Assembly.GetExecutingAssembly();
        var names = asm.GetManifestResourceNames();
        bool hasVulkanRes = names.Any(n => n.StartsWith(VulkanPrefix, StringComparison.Ordinal));
        bool hasCpuRes = names.Any(n => n.StartsWith(NativePrefix, StringComparison.Ordinal) && !n.StartsWith(VulkanPrefix, StringComparison.Ordinal));
        bool hasModelRes = names.Contains(ModelRes);

        if (hasVulkanRes || hasCpuRes || hasModelRes)
        {
            await Task.Run(() =>
            {
                if (hasCpuRes)
                {
                    Directory.CreateDirectory(NativeDir);
                    foreach (var n in names.Where(n => n.StartsWith(NativePrefix, StringComparison.Ordinal) && !n.StartsWith(VulkanPrefix, StringComparison.Ordinal)))
                        Extract(asm, n, System.IO.Path.Combine(NativeDir, n[NativePrefix.Length..]));
                }
                if (hasVulkanRes)
                {
                    Directory.CreateDirectory(VulkanDir);
                    foreach (var n in names.Where(n => n.StartsWith(VulkanPrefix, StringComparison.Ordinal)))
                        Extract(asm, n, System.IO.Path.Combine(VulkanDir, n[VulkanPrefix.Length..]));
                }
                if (hasModelRes)
                {
                    Directory.CreateDirectory(Dir);
                    if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length != ResLen(asm, ModelRes))
                        status?.Report("Preparando o reconhecimento de voz (só na primeira vez)...");
                    Extract(asm, ModelRes, ModelPath);
                }
            }).ConfigureAwait(false);
        }

        ConfigureNativeLibrary();
        return File.Exists(ResolveModelPath());
    }

    private static void ConfigureNativeLibrary()
    {
        lock (LibLock)
        {
            if (_libSet) return;

            string? chosenBase = null;
            string? chosenNative = null;
            foreach (var baseDir in CandidateBaseDirs())
            {
                string candidate = System.IO.Path.Combine(baseDir, "runtimes", "win-x64");
                if (File.Exists(System.IO.Path.Combine(candidate, "whisper.dll")))
                {
                    chosenBase = baseDir;
                    chosenNative = candidate;
                    break;
                }
            }

            if (chosenBase == null || chosenNative == null)
            {
                // Fallback: checa qualquer diretório resolvido (inclusive vulkan\win-x64)
                foreach (var dir in ResolveNativeDirs())
                {
                    if (File.Exists(System.IO.Path.Combine(dir, "whisper.dll")))
                    {
                        chosenNative = dir;
                        var parent = Directory.GetParent(dir);
                        if (parent != null && parent.Name.Equals("vulkan", StringComparison.OrdinalIgnoreCase))
                            parent = parent.Parent;
                        if (parent != null && parent.Name.Equals("runtimes", StringComparison.OrdinalIgnoreCase))
                            chosenBase = parent.Parent?.FullName ?? Dir;
                        else
                            chosenBase = parent?.FullName ?? Dir;
                        break;
                    }
                }
            }

            if (chosenBase == null || chosenNative == null) return;

            // Garante que as DLLs auxiliares (ggml-*.dll e Vulkan, se existir) sejam encontradas pelo Windows.
            var pathDirs = new List<string> { chosenNative };
            string siblingVulkan = System.IO.Path.Combine(chosenBase, "runtimes", "vulkan", "win-x64");
            if (Directory.Exists(siblingVulkan) && !siblingVulkan.Equals(chosenNative, StringComparison.OrdinalIgnoreCase))
                pathDirs.Add(siblingVulkan);

            string currentPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            var existing = new HashSet<string>(
                currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);
            var toPrepend = pathDirs.Where(d => !existing.Contains(d)).ToList();
            if (toPrepend.Count > 0)
                Environment.SetEnvironmentVariable("PATH", string.Join(";", toPrepend) + ";" + currentPath);

            // Só a pasta importa: o carregador do Whisper.net procura <base>\runtimes\win-x64
            RuntimeOptions.LibraryPath = System.IO.Path.Combine(chosenBase, "whisper.dll");

            bool cpuOnly = IsCpuOnly();

            RuntimeOptions.RuntimeLibraryOrder = cpuOnly
                ? new List<RuntimeLibrary> { RuntimeLibrary.Cpu }
                : new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };

            _libSet = true;
        }
    }

    private static long ResLen(Assembly a, string name) { using var s = a.GetManifestResourceStream(name); return s?.Length ?? -1; }

    private static void Extract(Assembly asm, string res, string dest)
    {
        using var src = asm.GetManifestResourceStream(res);
        if (src == null) return;
        if (File.Exists(dest) && new FileInfo(dest).Length == src.Length) return;
        string part = dest + ".part";
        using (var dst = File.Create(part)) src.CopyTo(dst);
        File.Move(part, dest, true);
    }
}

/// <summary>Gravação do microfone em 16 kHz, 16 bits, mono (o formato que o Whisper espera).</summary>
public sealed class MicRecorder : IDisposable
{
    private WaveIn? _in;
    private readonly object _inLock = new();
    private readonly MemoryStream _buf = new();

    public int SampleRate => 16000;

    public static bool HasDevice { get { try { return WaveIn.DeviceCount > 0; } catch { return false; } } }

    public void Start()
    {
        lock (_inLock)
        {
            _buf.SetLength(0);
            _in = new WaveIn { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 100 };
            _in.DataAvailable += (_, e) => { lock (_buf) _buf.Write(e.Buffer, 0, e.BytesRecorded); };
            _in.StartRecording();
        }
    }

    /// <summary>Quantidade de amostras já gravadas (16 kHz).</summary>
    public int Length { get { lock (_buf) return (int)(_buf.Length / 2); } }

    /// <summary>Energia RMS dos últimos <paramref name="lastMs"/> ms gravados, sem alocar cópia inteira do buffer.</summary>
    public float RecentRms(int lastMs)
    {
        if (lastMs <= 0) return 0f;
        int wantSamples = (int)Math.Min((long)SampleRate * lastMs / 1000, int.MaxValue);
        if (wantSamples <= 0) return 0f;

        lock (_buf)
        {
            int totalSamples = (int)(_buf.Length / 2);
            if (totalSamples <= 0) return 0f;
            int count = Math.Min(wantSamples, totalSamples);
            int startByte = (totalSamples - count) * 2;

            double sumSq = 0;
            if (_buf.TryGetBuffer(out ArraySegment<byte> seg))
            {
                int baseOffset = seg.Offset + startByte;
                byte[] arr = seg.Array!;
                for (int i = 0; i < count; i++)
                {
                    short s = BitConverter.ToInt16(arr, baseOffset + i * 2);
                    double v = s / 32768.0;
                    sumSq += v * v;
                }
            }
            else
            {
                long savedPos = _buf.Position;
                _buf.Position = startByte;
                byte[] tmp = new byte[count * 2];
                int read = _buf.Read(tmp, 0, tmp.Length);
                _buf.Position = savedPos;
                count = read / 2;
                if (count <= 0) return 0f;
                for (int i = 0; i < count; i++)
                {
                    short s = BitConverter.ToInt16(tmp, i * 2);
                    double v = s / 32768.0;
                    sumSq += v * v;
                }
            }
            return (float)Math.Sqrt(sumSq / count);
        }
    }

    /// <summary>Cópia do que já foi gravado a partir da amostra <paramref name="from"/>, sem parar a gravação.</summary>
    public float[] Snapshot(int from)
    {
        byte[] slice;
        lock (_buf)
        {
            int totalBytes = (int)_buf.Length;
            int start = Math.Clamp(from * 2, 0, totalBytes);
            int len = totalBytes - start;
            if (len < 2) return Array.Empty<float>();
            len -= len % 2;
            slice = new byte[len];
            if (_buf.TryGetBuffer(out ArraySegment<byte> seg))
            {
                Buffer.BlockCopy(seg.Array!, seg.Offset + start, slice, 0, len);
            }
            else
            {
                long savedPos = _buf.Position;
                _buf.Position = start;
                int read = _buf.Read(slice, 0, len);
                _buf.Position = savedPos;
                if (read < len) Array.Resize(ref slice, read - (read % 2));
            }
        }
        return ToFloat(slice);
    }

    public float[] Stop()
    {
        WaveIn? active;
        lock (_inLock)
        {
            active = _in;
            _in = null;
        }
        if (active != null)
        {
            try { active.StopRecording(); } catch { }
            Thread.Sleep(250);   // deixa chegar o último bloco
            try { active.Dispose(); } catch { }
        }
        byte[] pcm;
        lock (_buf) pcm = _buf.ToArray();
        return ToFloat(pcm);
    }

    /// <summary>Para e descarta a captura imediatamente sem aguardar o dreno de 250 ms (STOP/Esc &lt; 100 ms).</summary>
    public void StopImmediate()
    {
        WaveIn? active;
        lock (_inLock)
        {
            active = _in;
            _in = null;
        }
        if (active != null)
        {
            try { active.StopRecording(); } catch { }
            try { active.Dispose(); } catch { }
        }
    }

    public static float[] ToFloat(byte[] pcm16)
    {
        var f = new float[pcm16.Length / 2];
        for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        return f;
    }

    public void Dispose() => StopImmediate();
}

/// <summary>Transcrição local (nada sai do PC). O modelo fica na memória só por um tempo, para não pesar no PC do cliente.</summary>
public static class Transcriber
{
    private static WhisperFactory? _factory;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Timer? _idle;

    private const string Hint = "Conversa técnica em português do Brasil sobre manutenção de computadores: Windows, driver, SSD, BIOS, impressora, rede, antivírus, atualização.";

    /// <summary>Monta o prompt do Whisper ancorando o final do contexto anterior (ate 120 chars, sem cortar palavra).</summary>
    public static string BuildPrompt(string? contextTail)
    {
        if (string.IsNullOrWhiteSpace(contextTail)) return Hint;
        string trimmed = System.Text.RegularExpressions.Regex.Replace(contextTail.Trim(), @"\s+", " ");
        const int maxTail = 120;
        if (trimmed.Length > maxTail)
        {
            int cutIndex = trimmed.Length - maxTail;
            string slice = trimmed[cutIndex..];
            if (!char.IsWhiteSpace(trimmed[cutIndex - 1]))
            {
                int space = slice.IndexOf(' ');
                if (space >= 0 && space + 1 < slice.Length)
                    slice = slice[(space + 1)..];
            }
            trimmed = slice.Trim();
        }
        return trimmed.Length == 0 ? Hint : Hint + " " + trimmed;
    }

    public static async Task<string> RunAsync(float[] samples, CancellationToken ct = default, Action<string>? onSegment = null, string? contextTail = null)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _idle?.Dispose();
            _idle = null;
            if (_factory == null)
            {
                string modelPath = VoiceAssets.ResolveModelPath();
                string defaultModelPath = VoiceAssets.ResolveDefaultModelPath();
                bool isPro = !string.Equals(modelPath, defaultModelPath, StringComparison.OrdinalIgnoreCase);
                string loadedModel = modelPath;

                try
                {
                    _factory = WhisperFactory.FromPath(modelPath);
                    if (isPro && RuntimeOptions.LoadedLibrary == RuntimeLibrary.Cpu && File.Exists(defaultModelPath))
                    {
                        Paths.Log("voz: Vulkan indisponivel (fallback CPU); recarregando modelo leve.");
                        _factory.Dispose();
                        _factory = WhisperFactory.FromPath(defaultModelPath);
                        loadedModel = defaultModelPath;
                    }
                }
                catch (Exception ex) when (isPro && File.Exists(defaultModelPath))
                {
                    Paths.Log("voz: falha ao carregar modelo-pro (" + ex.Message + "); usando modelo leve.");
                    _factory?.Dispose();
                    _factory = WhisperFactory.FromPath(defaultModelPath);
                    loadedModel = defaultModelPath;
                }

                VoiceAssets.Runtime = RuntimeOptions.LoadedLibrary?.ToString() ?? "?";
                Paths.Log("voz: motor de cálculo = " + VoiceAssets.Runtime + ", modelo = " + System.IO.Path.GetFileName(loadedModel));
            }
            ct.ThrowIfCancellationRequested();
            string prompt = BuildPrompt(contextTail);
            await using var proc = _factory.CreateBuilder()
                .WithLanguage("pt").WithPrompt(prompt).WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 2, 8)).Build();
            var sb = new StringBuilder();
            await foreach (var seg in proc.ProcessAsync(samples, ct).ConfigureAwait(false))
            {
                sb.Append(seg.Text);
                if (onSegment != null)
                {
                    try { onSegment(Clean(sb.ToString())); } catch { }
                }
            }
            return Clean(sb.ToString());
        }
        finally
        {
            _idle?.Dispose();
            _idle = new Timer(_ => Unload(), null, 90_000, Timeout.Infinite);
            Gate.Release();
        }
    }

    public static void Unload()
    {
        if (!Gate.Wait(0)) return;
        try
        {
            _idle?.Dispose();
            _idle = null;
            _factory?.Dispose();
            _factory = null;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Whisper inventa frases típicas de legenda ou pontuação solta quando só há silêncio ou ruído; descarta.</summary>
    public static string Clean(string t)
    {
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\[[^\]]*\]|\([^)]*\)", " ");   // [MÚSICA], (risos)
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return "";
        t = System.Text.RegularExpressions.Regex.Replace(t, @"^(?:[.,;:!?…]+\s*|-\s+)+", "");
        if (!t.Any(char.IsLetterOrDigit)) return "";
        string low = t.ToLowerInvariant();
        string[] junk = { "amara.org", "legendas pela comunidade", "obrigado por assistir", "inscreva-se", "tradução e legendas" };
        return junk.Any(low.Contains) ? "" : t;
    }

    /// <summary>Volume de pico (0 a 1): abaixo de ~0,01 o microfone não captou nada.</summary>
    public static float Peak(float[] s) { float m = 0; foreach (var v in s) { var a = Math.Abs(v); if (a > m) m = a; } return m; }
}
