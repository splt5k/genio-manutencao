using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Genio.Services;

public sealed record AppConfig(string Theme = "dark", bool ShowLeftPanel = true);

/// <summary>Todos os caminhos ficam ao lado do executavel em .\data (100% portatil).</summary>
public static class Paths
{
    private const long MinFreeBytes = 10L * 1024 * 1024; // 10 MB

    private static string? _testRootOverride;
    private static Mutex? _instanceMutex;
    private static bool _ownsMutex;
    private static readonly object MutexLock = new();
    private static readonly object ConfigLock = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] ExcludedLegacyNames =
    {
        "sessao.enc",
        "sessao.target",
        "unlock.dpapi",
        "injetado.flag"
    };

    public static string BinDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    public static string AppDir =>
        ResolveAppDir();

    private static string ResolveAppDir() =>
        ResolveAppDirForTest(BinDir, Environment.GetEnvironmentVariable("GENIO_ROOT_DIR"));

    /// <summary>Resolve a raiz portatil considerando GENIO_ROOT_DIR, subpasta app\ e fallback para binDir.</summary>
    public static string ResolveAppDirForTest(string binDir, string? envRootDir)
    {
        if (!string.IsNullOrWhiteSpace(envRootDir))
        {
            string trimmed = envRootDir.Trim();
            if (Directory.Exists(trimmed))
                return Path.GetFullPath(trimmed);
        }

        if (!string.IsNullOrWhiteSpace(binDir))
        {
            string normalized = binDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(Path.GetFileName(normalized), "app", StringComparison.OrdinalIgnoreCase))
            {
                DirectoryInfo? parent = Directory.GetParent(normalized);
                if (parent != null && parent.Exists && HasPortableRootSibling(parent.FullName))
                    return parent.FullName;
            }
        }

        return binDir;
    }

    private static bool HasPortableRootSibling(string parentDir) =>
        Directory.Exists(Path.Combine(parentDir, "motor")) ||
        Directory.Exists(Path.Combine(parentDir, "voz")) ||
        Directory.Exists(Path.Combine(parentDir, "data")) ||
        File.Exists(Path.Combine(parentDir, "GenioManutencao.exe"));

    public static string Data => _testRootOverride ?? Path.Combine(AppDir, "data");

    /// <summary>Alias legado de compatibilidade para <see cref="Data"/>.</summary>
    public static string Dados => Data;

    public static string LegacyDados => Path.Combine(AppDir, "Dados");

    public static string Motor => Path.Combine(Data, "motor");
    public static string Pcs => Path.Combine(Data, "pcs");
    public static string Logs => Path.Combine(Data, "logs");
    public static string Quarantine => Path.Combine(Data, "quarantine");
    public static string Tmp => Path.Combine(Data, "tmp");
    public static string VoiceData => Path.Combine(Data, "voz");
    public static string VaultFile => Path.Combine(Data, "vault.enc");
    /// <summary>Nome do alvo do Credential Manager onde o agy deste motor le a sessao (nao e segredo).</summary>
    public static string TargetFile => Path.Combine(Data, "session.target");
    public static string ConfigFile => Path.Combine(Data, "config.json");
    public static string MigratedMarker => Path.Combine(Data, ".migrated");
    public static string BaselineMetricsFile => Path.Combine(Data, "baseline-metrics.json");

    public static string PcDir(string machineId) => Path.Combine(Pcs, machineId);
    public static string AgyHome(string machineId) => Path.Combine(PcDir(machineId), "agyhome");
    public static string Workspace(string machineId) => Path.Combine(PcDir(machineId), "workspace");
    public static string JournalFile(string machineId) => Path.Combine(PcDir(machineId), "journal.jsonl");
    public static string BranchesFile(string machineId) => Path.Combine(PcDir(machineId), "branches.json");
    public static string ToolLogsDir(string machineId) => Path.Combine(Logs, machineId);

    public static bool IsReadOnly { get; private set; }
    public static bool SecondInstance { get; private set; }
    public static string? ReadOnlyReason { get; private set; }
    public static bool LegacyDadosPendingCleanup { get; private set; }
    public static int LegacyMigratedCount { get; private set; }
    public static string? MigrationWarning { get; private set; }

    public static string? ThemePreference
    {
        get => LoadConfig().Theme;
        set
        {
            var cfg = LoadConfig();
            SaveConfig(cfg with { Theme = string.IsNullOrWhiteSpace(value) ? "dark" : value.Trim() });
        }
    }

    /// <summary>Redireciona a raiz de dados para testes isolados sem fechar o mutex de producao.</summary>
    public static void OverrideRootForTest(string? root)
    {
        _testRootOverride = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
        IsReadOnly = false;
        SecondInstance = false;
        ReadOnlyReason = null;
        LegacyDadosPendingCleanup = false;
        LegacyMigratedCount = 0;
        MigrationWarning = null;
    }

    /// <summary>Inicializa o ambiente portatil: trava de instancia unica, probe de escrita/espaco, migracao legada e limpeza de logs.</summary>
    public static void InitializePortableEnvironment(bool acquireMutex = true)
    {
        IsReadOnly = false;
        SecondInstance = false;
        ReadOnlyReason = null;
        MigrationWarning = null;

        if (acquireMutex)
            AcquireInstanceLock();

        if (!IsReadOnly)
            ProbeWritableAndSpace();

        if (!IsReadOnly)
            EnsureBase();

        MigrateLegacyDadosIfNeeded();
        PruneOldLogs(7);
    }

    private static void AcquireInstanceLock()
    {
        lock (MutexLock)
        {
            if (_instanceMutex != null) return;

            try
            {
                string norm = Path.GetFullPath(Data).ToLowerInvariant();
                string hash16 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)))[..16];
                string mutexName = $"Local\\GenioManutencao_{hash16}";

                bool createdNew;
                var mutex = new Mutex(initiallyOwned: true, mutexName, out createdNew);
                _instanceMutex = mutex;
                _ownsMutex = createdNew;

                if (!createdNew)
                {
                    SecondInstance = true;
                    IsReadOnly = true;
                    ReadOnlyReason = "Outra instancia ja esta usando esta pasta. Modo somente leitura ativo.";
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                // Falha no mutex nao deve impedir inicializacao; o probe de escrita ainda valida o disco.
                ReadOnlyReason = null;
            }
        }
    }

    private static void ProbeWritableAndSpace()
    {
        try
        {
            Directory.CreateDirectory(Data);

            string? root = Path.GetPathRoot(Path.GetFullPath(Data));
            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace < MinFreeBytes)
                    {
                        IsReadOnly = true;
                        ReadOnlyReason = "Espaco insuficiente na unidade (minimo 10 MB). Modo somente leitura ativo.";
                        return;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    // Caminhos UNC ou virtuais podem nao suportar DriveInfo; segue para o probe de escrita.
                }
            }

            string probe = Path.Combine(Data, $".writeprobe_{Guid.NewGuid():N}");
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64, FileOptions.WriteThrough))
            {
                fs.WriteByte(0x47);
                fs.Flush(flushToDisk: true);
            }
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            IsReadOnly = true;
            ReadOnlyReason = $"Pasta somente leitura ou sem permissao de escrita: {ex.Message}";
        }
    }

    /// <summary>Libera e descarta o mutex de instancia unica com seguranca.</summary>
    public static void ReleaseInstanceLock()
    {
        lock (MutexLock)
        {
            if (_instanceMutex == null) return;
            try
            {
                if (_ownsMutex)
                    _instanceMutex.ReleaseMutex();
            }
            catch (ApplicationException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                try { _instanceMutex.Dispose(); } catch { }
                _instanceMutex = null;
                _ownsMutex = false;
            }
        }
    }

    public static void EnsureBase()
    {
        if (IsReadOnly) return;
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Motor);
        Directory.CreateDirectory(Pcs);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Quarantine);
        Directory.CreateDirectory(Tmp);
        Directory.CreateDirectory(VoiceData);
    }

    public static void EnsurePc(string machineId)
    {
        if (IsReadOnly) return;
        Directory.CreateDirectory(PcDir(machineId));
        Directory.CreateDirectory(AgyHome(machineId));
        Directory.CreateDirectory(Workspace(machineId));
        Directory.CreateDirectory(ToolLogsDir(machineId));
    }

    /// <summary>
    /// Migra dados nao secretos da pasta legada Dados\ para .\data\ apenas uma vez.
    /// Nunca apaga a pasta legada automaticamente.
    /// </summary>
    public static bool MigrateLegacyDadosIfNeeded()
    {
        if (IsReadOnly || _testRootOverride != null) return false;
        if (!Directory.Exists(LegacyDados)) return false;

        string legacyFull = Path.GetFullPath(LegacyDados);
        string dataFull = Path.GetFullPath(Data);
        if (string.Equals(legacyFull, dataFull, StringComparison.OrdinalIgnoreCase))
            return false;

        if (File.Exists(MigratedMarker))
        {
            LegacyDadosPendingCleanup = true;
            return false;
        }

        var (ok, count, error) = MigrateFrom(legacyFull, dataFull);
        LegacyMigratedCount = count;
        if (ok)
        {
            LegacyDadosPendingCleanup = true;
            MigrationWarning = null;
            return true;
        }

        MigrationWarning = error;
        Log("migracao legada: " + error);
        return false;
    }

    /// <summary>
    /// Copia arquivos nao secretos de <paramref name="legacyDir"/> para <paramref name="targetDataDir"/>,
    /// valida SHA-256 e contagem, e grava o manifesto .migrated no destino.
    /// </summary>
    public static (bool ok, int count, string? error) MigrateFrom(string legacyDir, string targetDataDir)
    {
        int copiedCount = 0;
        try
        {
            if (IsReadOnly)
                return (false, 0, ReadOnlyReason ?? "Pasta somente leitura.");

            if (!Directory.Exists(legacyDir))
                return (false, 0, "Pasta legada nao encontrada.");

            Directory.CreateDirectory(targetDataDir);

            string legacyRoot = Path.GetFullPath(legacyDir);
            string[] allFiles = Directory.GetFiles(legacyRoot, "*", SearchOption.AllDirectories);

            var entries = new List<MigrationFileEntry>();
            int expectedCount = 0;

            foreach (string src in allFiles)
            {
                string fileName = Path.GetFileName(src);
                if (IsExcludedLegacyFile(fileName))
                    continue;

                expectedCount++;
                string rel = Path.GetRelativePath(legacyRoot, src);
                string dst = Path.Combine(targetDataDir, rel);
                string? dstDir = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dstDir))
                    Directory.CreateDirectory(dstDir);

                string srcHash = ComputeFileSha256(src);
                File.Copy(src, dst, overwrite: true);
                string dstHash = ComputeFileSha256(dst);

                if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                    return (false, copiedCount, $"Divergencia SHA-256 ao migrar '{rel}'.");

                long size = new FileInfo(dst).Length;
                entries.Add(new MigrationFileEntry(rel, size, dstHash));
                copiedCount++;
            }

            if (copiedCount != expectedCount || entries.Count != expectedCount)
                return (false, copiedCount, "Contagem de arquivos migrados diverge da origem.");

            var manifest = new MigrationManifest(
                DateTime.UtcNow.ToString("O"),
                legacyRoot,
                Path.GetFullPath(targetDataDir),
                copiedCount,
                entries);

            string markerPath = Path.Combine(targetDataDir, ".migrated");
            string json = JsonSerializer.Serialize(manifest, JsonOpts);
            AtomicWriteCore(markerPath, Encoding.UTF8.GetBytes(json));

            return (true, copiedCount, null);
        }
        catch (Exception ex)
        {
            return (false, copiedCount, ex.Message);
        }
    }

    private static bool IsExcludedLegacyFile(string fileName)
    {
        if (fileName.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".enc", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (string excluded in ExcludedLegacyNames)
        {
            if (string.Equals(fileName, excluded, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>Remove a pasta legada Dados\ somente apos confirmacao explicita do usuario.</summary>
    public static (bool ok, string? error) DeleteLegacyDados()
    {
        if (IsReadOnly)
            return (false, ReadOnlyReason ?? "Pasta somente leitura.");

        try
        {
            if (Directory.Exists(LegacyDados))
                Directory.Delete(LegacyDados, recursive: true);

            LegacyDadosPendingCleanup = false;
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static void AtomicWrite(string path, byte[] data)
    {
        if (IsReadOnly)
            throw new InvalidOperationException(ReadOnlyReason ?? "Pasta somente leitura.");

        AtomicWriteCore(path, data);
    }

    public static void AtomicWriteText(string path, string text) =>
        AtomicWrite(path, Encoding.UTF8.GetBytes(text));

    public static bool TryAtomicWrite(string path, byte[] data, out string? error)
    {
        if (IsReadOnly)
        {
            error = ReadOnlyReason ?? "Pasta somente leitura.";
            return false;
        }

        try
        {
            AtomicWriteCore(path, data);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void AtomicWriteCore(string path, byte[] data)
    {
        string fullPath = Path.GetFullPath(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        string tmp = fullPath + ".tmp";
        string bak = fullPath + ".bak";

        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(data, 0, data.Length);
            fs.Flush(flushToDisk: true);
        }

        int[] delaysMs = { 50, 100, 150, 200 };
        Exception? lastError = null;

        for (int attempt = 0; attempt < delaysMs.Length; attempt++)
        {
            try
            {
                if (File.Exists(fullPath))
                {
                    try
                    {
                        File.Replace(tmp, fullPath, bak, ignoreMetadataErrors: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(fullPath, bak, overwrite: true);
                        File.Move(tmp, fullPath, overwrite: true);
                    }
                }
                else
                {
                    File.Move(tmp, fullPath, overwrite: true);
                }
                return;
            }
            catch (IOException ex)
            {
                lastError = ex;
                Thread.Sleep(delaysMs[attempt]);
            }
            catch (UnauthorizedAccessException ex)
            {
                lastError = ex;
                Thread.Sleep(delaysMs[attempt]);
            }
        }

        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        throw lastError ?? new IOException($"Falha ao gravar atomicamente '{fullPath}'.");
    }

    /// <summary>Le o arquivo principal; se ausente ou inacessivel, tenta o backup .bak.</summary>
    public static byte[]? ReadWithBackupFallback(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        string bak = path + ".bak";
        if (File.Exists(bak))
        {
            try
            {
                return File.ReadAllBytes(bak);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return null;
    }

    public static void PruneOldLogs(int maxDays = 7)
    {
        if (IsReadOnly || !Directory.Exists(Logs)) return;
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, maxDays));
            foreach (string file in Directory.EnumerateFiles(Logs, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                        File.Delete(file);
                }
                catch { }
            }
        }
        catch { }
    }

    public static void DeletePcData(string machineId)
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(machineId)) return;

        TryDeleteDirectory(PcDir(machineId));
        TryDeleteDirectory(ToolLogsDir(machineId));

        if (!Directory.Exists(Quarantine)) return;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(Quarantine))
            {
                string metaPath = Path.Combine(dir, "meta.json");
                if (!File.Exists(metaPath)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (string.Equals(prop.Name, "machineId", StringComparison.OrdinalIgnoreCase) &&
                            prop.Value.ValueKind == JsonValueKind.String &&
                            string.Equals(prop.Value.GetString(), machineId, StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteDirectory(dir);
                            break;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    /// <summary>Redireciona todas as variaveis de perfil/temp do motor para dentro de .\data.</summary>
    public static Dictionary<string, string> BuildMotorEnvironment(string machineId)
    {
        string home = AgyHome(machineId);
        string appData = Path.Combine(home, "AppData", "Roaming");
        string localAppData = Path.Combine(home, "AppData", "Local");
        string xdgConfig = Path.Combine(home, ".config");
        string xdgCache = Path.Combine(home, ".cache");
        string xdgData = Path.Combine(home, ".local", "share");
        string dotnetExtract = Path.Combine(Tmp, "dotnet");
        string tmpDir = Tmp;

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = home,
            ["HOME"] = home,
            ["APPDATA"] = appData,
            ["LOCALAPPDATA"] = localAppData,
            ["TEMP"] = tmpDir,
            ["TMP"] = tmpDir,
            ["XDG_CONFIG_HOME"] = xdgConfig,
            ["XDG_CACHE_HOME"] = xdgCache,
            ["XDG_DATA_HOME"] = xdgData,
            ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = dotnetExtract,
            ["GENIO_ROOT_DIR"] = AppDir
        };

        if (!IsReadOnly)
        {
            foreach (var (key, dir) in env)
            {
                if (string.Equals(key, "GENIO_ROOT_DIR", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { Directory.CreateDirectory(dir); } catch { }
            }
        }

        return env;
    }

    public static void CleanTmp()
    {
        if (IsReadOnly || !Directory.Exists(Tmp)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(Tmp))
            {
                try { File.Delete(file); } catch { }
            }
            foreach (string dir in Directory.EnumerateDirectories(Tmp))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        catch { }
    }

    public static AppConfig LoadConfig()
    {
        lock (ConfigLock)
        {
            try
            {
                byte[]? raw = ReadWithBackupFallback(ConfigFile);
                if (raw == null || raw.Length == 0) return new AppConfig();
                return JsonSerializer.Deserialize<AppConfig>(raw, JsonOpts) ?? new AppConfig();
            }
            catch
            {
                return new AppConfig();
            }
        }
    }

    public static void SaveConfig(AppConfig cfg)
    {
        if (IsReadOnly) return;
        lock (ConfigLock)
        {
            byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(cfg, JsonOpts));
            TryAtomicWrite(ConfigFile, data, out _);
        }
    }

    public static void Log(string text)
    {
        if (IsReadOnly) return;
        try
        {
            Directory.CreateDirectory(Logs);
            File.AppendAllText(
                Path.Combine(Logs, $"genio-{DateTime.Now:yyyyMMdd}.log"),
                $"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch { /* log nunca derruba o app */ }
    }

    private sealed record MigrationFileEntry(string RelativePath, long Size, string Sha256);
    private sealed record MigrationManifest(string MigratedAtUtc, string Source, string Destination, int FileCount, List<MigrationFileEntry> Files);
}
