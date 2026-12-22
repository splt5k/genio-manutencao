using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace Genio.Services;

/// <summary>
/// Garante o motor (agy.exe) em .\data\motor (ou .\motor). O build pode embutir o agy comprimido (Brotli)
/// no proprio .exe; na 1a abertura ele e extraido com progresso. Em desenvolvimento, procura o agy instalado.
/// </summary>
public static class MotorService
{
    private const string ResBr = "motor.agy.br";
    private const string ResSha = "motor.agy.sha256";

    public static string TargetExe => Path.Combine(Paths.Motor, "agy.exe");
    private static string ShaFile => Path.Combine(Paths.Motor, "agy.sha256");

    public static bool HasEmbedded =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(ResBr) != null;

    /// <summary>Busca sincrona rapida pelo motor portatil disponivel.</summary>
    public static string? FindPortableMotor()
    {
        string[] candidates =
        {
            Path.Combine(Paths.AppDir, "motor", "agy.exe"),
            TargetExe,
            Path.Combine(Paths.AppDir, "agy.exe"),
#if DEBUG
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe"),
#endif
        };

        foreach (string c in candidates)
        {
            if (File.Exists(c) && LooksLikeExe(c))
                return c;
        }
        return null;
    }

    /// <returns>Caminho do agy.exe ou null se nao encontrado.</returns>
    public static async Task<string?> EnsureAsync(IProgress<(string text, double? pct)> progress, CancellationToken ct = default)
    {
        var asm = Assembly.GetExecutingAssembly();
        if (HasEmbedded)
        {
            if (Paths.IsReadOnly)
            {
                string? existing = FindPortableMotor();
                if (existing != null)
                {
                    progress.Report(("Motor de IA pronto (somente leitura).", null));
                    return existing;
                }
                return null;
            }

            string wanted;
            using (var s = asm.GetManifestResourceStream(ResSha)!)
            using (var r = new StreamReader(s)) wanted = (await r.ReadToEndAsync(ct)).Trim();

            bool ok = LooksLikeExe(TargetExe) && File.Exists(ShaFile)
                      && File.ReadAllText(ShaFile).Trim() == wanted;
            if (ok) { progress.Report(("Motor de IA pronto.", null)); return TargetExe; }

            progress.Report(("Preparando o motor de IA (so na primeira vez)...", 0));
            await Task.Run(() =>
            {
                // O agy se atualiza sozinho: um Genio novo nunca troca um motor por outro mais antigo.
                string candidate = Path.Combine(Paths.Motor, "agy.new.exe");
                try
                {
                    Extract(asm, candidate, progress, ct);
                    var have = File.Exists(TargetExe) ? VersionOf(TargetExe) : null;
                    var offered = VersionOf(candidate);
                    if (have == null || (offered != null && offered > have)) File.Move(candidate, TargetExe, overwrite: true);
                    Paths.AtomicWriteText(ShaFile, wanted);
                    progress.Report(("Motor de IA pronto.", 100));
                }
                finally { try { if (File.Exists(candidate)) File.Delete(candidate); } catch { } }
            }, ct);
            return TargetExe;
        }

        return FindPortableMotor();
    }

    /// <summary>Programa do Windows inteiro o bastante para ser o motor (cabecalho MZ e mais de 1 MB).</summary>
    public static bool LooksLikeExe(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            return f.Length > 1_000_000 && f.ReadByte() == 'M' && f.ReadByte() == 'Z';
        }
        catch { return false; }
    }

    /// <summary>Versao informada por "agy --version"; null se o executavel nao roda (ex.: atualizacao incompleta).</summary>
    private static Version? VersionOf(string exe)
    {
        try
        {
            if (!LooksLikeExe(exe)) return null;
            var psi = new ProcessStartInfo(exe, "--version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "1";

            string baseDir = Path.Combine(Paths.Tmp, "motor_ver");
            string appData = Path.Combine(baseDir, "AppData", "Roaming");
            string localAppData = Path.Combine(baseDir, "AppData", "Local");
            string xdgConfig = Path.Combine(baseDir, ".config");
            string xdgCache = Path.Combine(baseDir, ".cache");
            string xdgData = Path.Combine(baseDir, ".local", "share");
            string dotnetExtract = Path.Combine(baseDir, "dotnet");

            psi.Environment["USERPROFILE"] = baseDir;
            psi.Environment["HOME"] = baseDir;
            psi.Environment["APPDATA"] = appData;
            psi.Environment["LOCALAPPDATA"] = localAppData;
            psi.Environment["TEMP"] = baseDir;
            psi.Environment["TMP"] = baseDir;
            psi.Environment["XDG_CONFIG_HOME"] = xdgConfig;
            psi.Environment["XDG_CACHE_HOME"] = xdgCache;
            psi.Environment["XDG_DATA_HOME"] = xdgData;
            psi.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = dotnetExtract;

            if (!Paths.IsReadOnly)
            {
                foreach (string d in new[] { baseDir, appData, localAppData, xdgConfig, xdgCache, xdgData, dotnetExtract })
                {
                    try { Directory.CreateDirectory(d); } catch { }
                }
            }

            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(60_000)) { try { p.Kill(true); } catch { } return null; }
            return Version.TryParse(read.Result.Trim(), out var v) ? v : null;
        }
        catch { return null; }
    }

    private static void Extract(Assembly asm, string dest, IProgress<(string, double?)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Paths.Motor);
        string tmp = dest + ".part";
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
                    progress.Report(($"Preparando o motor de IA (so na primeira vez)... {written / 1048576} MB", pct));
                }
            }
            dst.Flush(flushToDisk: true);
            dst.Close();
            File.Move(tmp, dest, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public static string Sha256Of(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
}
