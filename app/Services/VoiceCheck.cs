using NAudio.Wave;

namespace Genio.Services;

/// <summary>Diagnóstico da voz sem abrir a janela: <c>GenioManutencao.exe --voicetest fala.wav</c> (WAV 16 kHz mono). Extrai o modelo embutido e grava o resultado em Dados\voicetest.txt.</summary>
public static class VoiceCheck
{
    public static int Run(string wav)
    {
        string outFile = System.IO.Path.Combine(Paths.Dados, "voicetest.txt");
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!VoiceAssets.EnsureAsync().GetAwaiter().GetResult()) { File.WriteAllText(outFile, "FALHOU: este build não traz o modelo de voz"); return 2; }
            double prep = sw.Elapsed.TotalSeconds;
            using var wr = new WaveFileReader(wav);
            var pcm = new byte[wr.Length]; int n = wr.Read(pcm, 0, pcm.Length);
            var smp = MicRecorder.ToFloat(pcm[..n]);
            string txt = Transcriber.RunAsync(smp).GetAwaiter().GetResult();
            File.WriteAllText(outFile, $"OK [{VoiceAssets.Runtime}] preparo {prep:0.0}s, {smp.Length / 16000.0:0.0}s de áudio em {sw.Elapsed.TotalSeconds - prep:0.0}s: {txt}");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(outFile, "FALHOU: " + ex.GetType().Name + ": " + ex.Message); return 1; }
    }
}
