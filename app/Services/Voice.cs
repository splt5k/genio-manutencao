using System.Reflection;
using System.Text;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Genio.Services;

/// <summary>
/// Voz 100% portátil: o modelo (whisper.cpp "small" quantizado) e as DLLs nativas vão embutidos no .exe e são extraídos para
/// Dados\voz na primeira vez que o técnico usa o microfone. Nada é baixado e nada fica fora da pasta do Gênio.
/// </summary>
public static class VoiceAssets
{
    private const string ModelRes = "voz.modelo";
    private const string NativePrefix = "voz.native.";
    public static string Dir => System.IO.Path.Combine(Paths.Dados, "voz");
    public static string ModelPath => System.IO.Path.Combine(Dir, "modelo.bin");
    private const string VulkanPrefix = "voz.native.vulkan.";
    private static string VulkanDir => System.IO.Path.Combine(Dir, "runtimes", "vulkan", "win-x64");
    /// <summary>Qual motor de cálculo o Whisper carregou (para o log): placa de vídeo ou processador.</summary>
    public static string Runtime { get; set; } = "";
    private static string NativeDir => System.IO.Path.Combine(Dir, "runtimes", "win-x64");   // layout que o carregador do Whisper.net procura a partir da pasta do LibraryPath
    private static bool _libSet;

    /// <summary>True se este .exe traz o modelo dentro (ou se ele já foi extraído).</summary>
    public static bool Available => File.Exists(ModelPath) || Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains(ModelRes);

    /// <summary>Extrai o que faltar (só na primeira vez) e aponta a biblioteca nativa. Devolve false se este build não traz a voz.</summary>
    public static async Task<bool> EnsureAsync(IProgress<string>? status = null)
    {
        var asm = Assembly.GetExecutingAssembly();
        var names = asm.GetManifestResourceNames();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(NativeDir);
            Directory.CreateDirectory(VulkanDir);
            foreach (var n in names.Where(n => n.StartsWith(VulkanPrefix)))
                Extract(asm, n, System.IO.Path.Combine(VulkanDir, n[VulkanPrefix.Length..]));
            foreach (var n in names.Where(n => n.StartsWith(NativePrefix) && !n.StartsWith(VulkanPrefix)))
                Extract(asm, n, System.IO.Path.Combine(NativeDir, n[NativePrefix.Length..]));
            if (names.Contains(ModelRes))
            {
                if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length != ResLen(asm, ModelRes)) status?.Report("Preparando o reconhecimento de voz (só na primeira vez)…");
                Extract(asm, ModelRes, ModelPath);
            }
        });
        string lib = System.IO.Path.Combine(NativeDir, "whisper.dll");
        if (!_libSet && File.Exists(lib))
        {
            // as DLLs auxiliares (ggml-*.dll) ficam na mesma pasta; o PATH garante que o Windows as encontre
            Environment.SetEnvironmentVariable("PATH", NativeDir + ";" + Environment.GetEnvironmentVariable("PATH"));
            RuntimeOptions.LibraryPath = System.IO.Path.Combine(Dir, "whisper.dll");   // só a pasta importa: o carregador procura Dir\runtimes\win-x64
            // placa de vídeo (Vulkan: NVIDIA, AMD e Intel) quando houver; senão o processador. Para forçar só CPU: crie Dados\voz\somente-cpu.txt
            RuntimeOptions.RuntimeLibraryOrder = File.Exists(System.IO.Path.Combine(Dir, "somente-cpu.txt"))
                ? new List<RuntimeLibrary> { RuntimeLibrary.Cpu }
                : new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };
            _libSet = true;
        }
        return File.Exists(ModelPath);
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
    private readonly MemoryStream _buf = new();

    public static bool HasDevice { get { try { return WaveIn.DeviceCount > 0; } catch { return false; } } }

    public void Start()
    {
        _in = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
        _in.DataAvailable += (_, e) => { lock (_buf) _buf.Write(e.Buffer, 0, e.BytesRecorded); };
        _in.StartRecording();
    }

    /// <summary>Quantidade de amostras já gravadas (16 kHz).</summary>
    public int Length { get { lock (_buf) return (int)(_buf.Length / 2); } }

    /// <summary>Cópia do que já foi gravado a partir da amostra <paramref name="from"/>, sem parar a gravação.</summary>
    public float[] Snapshot(int from)
    {
        byte[] pcm; lock (_buf) pcm = _buf.ToArray();
        int start = Math.Min(from * 2, pcm.Length);
        return ToFloat(pcm[start..]);
    }
    public float[] Stop()
    {
        try { _in?.StopRecording(); } catch { }
        Thread.Sleep(250);   // deixa chegar o último bloco
        try { _in?.Dispose(); } catch { }
        _in = null;
        byte[] pcm; lock (_buf) pcm = _buf.ToArray();
        return ToFloat(pcm);
    }

    public static float[] ToFloat(byte[] pcm16)
    {
        var f = new float[pcm16.Length / 2];
        for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        return f;
    }

    public void Dispose() { try { _in?.Dispose(); } catch { } _in = null; }
}

/// <summary>Transcrição local (nada sai do PC). O modelo fica na memória só por um tempo, para não pesar no PC do cliente.</summary>
public static class Transcriber
{
    private static WhisperFactory? _factory;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Timer? _idle;

    private const string Hint = "Conversa técnica em português do Brasil sobre manutenção de computadores: Windows, driver, SSD, BIOS, impressora, rede, antivírus, atualização.";

    public static async Task<string> RunAsync(float[] samples)
    {
        await Gate.WaitAsync();
        try
        {
            _idle?.Dispose();
            if (_factory == null)
            {
                _factory = WhisperFactory.FromPath(VoiceAssets.ModelPath);
                VoiceAssets.Runtime = RuntimeOptions.LoadedLibrary?.ToString() ?? "?";
                Paths.Log("voz: motor de cálculo = " + VoiceAssets.Runtime);
            }
            await using var proc = _factory.CreateBuilder()
                .WithLanguage("pt").WithPrompt(Hint).WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 2, 8)).Build();
            var sb = new StringBuilder();
            await foreach (var seg in proc.ProcessAsync(samples)) sb.Append(seg.Text);
            return Clean(sb.ToString());
        }
        finally
        {
            _idle = new Timer(_ => Unload(), null, 90_000, Timeout.Infinite);
            Gate.Release();
        }
    }

    public static void Unload()
    {
        if (!Gate.Wait(0)) return;
        try { _factory?.Dispose(); _factory = null; } finally { Gate.Release(); }
    }

    /// <summary>Whisper inventa frases típicas de legenda quando só há silêncio ou ruído; descarta.</summary>
    private static string Clean(string t)
    {
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\[[^\]]*\]|\([^)]*\)", " ");   // [MÚSICA], (risos)
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        string low = t.ToLowerInvariant();
        string[] junk = { "amara.org", "legendas pela comunidade", "obrigado por assistir", "inscreva-se", "tradução e legendas" };
        return junk.Any(low.Contains) ? "" : t;
    }

    /// <summary>Volume de pico (0 a 1): abaixo de ~0,01 o microfone não captou nada.</summary>
    public static float Peak(float[] s) { float m = 0; foreach (var v in s) { var a = Math.Abs(v); if (a > m) m = a; } return m; }
}
