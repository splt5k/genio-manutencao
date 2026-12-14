using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace Genio.Services;

/// <summary>
/// Garante o motor (agy.exe) em Dados\motor. O build embute o agy comprimido (Brotli) no próprio .exe;
/// na 1ª abertura ele é extraído com progresso. Em desenvolvimento, procura o agy já instalado.
/// </summary>
public static class MotorService
{
    private const string ResBr = "motor.agy.br";
    private const string ResSha = "motor.agy.sha256";

    public static string TargetExe => Path.Combine(Paths.Motor, "agy.exe");
    private static string ShaFile => Path.Combine(Paths.Motor, "agy.sha256");

    public static bool HasEmbedded =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(ResBr) != null;

    /// <returns>Caminho do agy.exe ou null se não encontrado.</returns>
    public static async Task<string?> EnsureAsync(IProgress<(string text, double? pct)> progress, CancellationToken ct = default)
    {
        var asm = Assembly.GetExecutingAssembly();
        if (HasEmbedded)
        {
            string wanted;
            using (var s = asm.GetManifestResourceStream(ResSha)!)
            using (var r = new StreamReader(s)) wanted = (await r.ReadToEndAsync(ct)).Trim();

            bool ok = File.Exists(TargetExe) && File.Exists(ShaFile)
                      && File.ReadAllText(ShaFile).Trim() == wanted;
            if (ok) { progress.Report(("Motor de IA pronto.", null)); return TargetExe; }

            progress.Report(("Preparando o motor de IA (só na primeira vez)…", 0));
            await Task.Run(() => Extract(asm, wanted, progress, ct), ct);
            return TargetExe;
        }

        // Modo desenvolvimento / pasta "bin" ao lado do exe.
        string[] candidates =
        {
            TargetExe,
            Path.Combine(Paths.AppDir, "bin", "agy.exe"),
            Path.Combine(Paths.AppDir, "agy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe"),
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        return null;
    }

    private static void Extract(Assembly asm, string sha, IProgress<(string, double?)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Paths.Motor);
        string tmp = TargetExe + ".part";
        try
        {
            using var src = asm.GetManifestResourceStream(ResBr)!;
            long total = src.Length;
            using var br = new BrotliStream(src, CompressionMode.Decompress);
            using var dst = File.Create(tmp);
            byte[] buf = new byte[1 << 20];
            long written = 0, lastTick = 0;
            int n;
            while ((n = br.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                dst.Write(buf, 0, n);
                written += n;
                if (Environment.TickCount64 - lastTick > 80)
                {
                    lastTick = Environment.TickCount64;
                    double pct = total > 0 ? Math.Min(99, src.Position * 100.0 / total) : 0;
                    progress.Report(($"Preparando o motor de IA (só na primeira vez)… {written / 1048576} MB", pct));
                }
            }
            dst.Flush();
            dst.Close();
            File.Move(tmp, TargetExe, overwrite: true);
            File.WriteAllText(ShaFile, sha);
            progress.Report(("Motor de IA pronto.", 100));
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public static string Sha256Of(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
}
