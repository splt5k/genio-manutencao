using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Genio.Services;

public sealed record QuarantineMeta(
    string ActionId,
    string MachineId,
    string OriginalPath,
    long SizeBytes,
    string Sha256,
    string CreatedUtc);

/// <summary>
/// Quarentena de arquivos com limite rigido de 500 MB (nunca apaga automaticamente).
/// </summary>
public sealed class QuarantineManager
{
    public const long MaxBytes = 500L * 1024 * 1024;

    private const string PayloadName = "payload.bin";
    private const string MetaName = "meta.json";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _rootDir;
    private readonly object _lock = new();

    public QuarantineManager(string? rootDir = null)
    {
        _rootDir = string.IsNullOrWhiteSpace(rootDir) ? Paths.Quarantine : rootDir;
    }

    public long TotalBytes()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_rootDir)) return 0;
            long total = 0;
            foreach (var dir in Directory.EnumerateDirectories(_rootDir))
            {
                string payload = Path.Combine(dir, PayloadName);
                try
                {
                    if (File.Exists(payload))
                        total += new FileInfo(payload).Length;
                }
                catch { }
            }
            return total;
        }
    }

    public bool CanFit(long fileSize)
    {
        if (fileSize < 0) return false;
        long current = TotalBytes();
        if (fileSize > MaxBytes - current) return false;
        return true;
    }

    public List<QuarantineMeta> ListItems(string? machineId = null)
    {
        lock (_lock)
        {
            var items = new List<QuarantineMeta>();
            if (!Directory.Exists(_rootDir)) return items;
            foreach (var dir in Directory.EnumerateDirectories(_rootDir))
            {
                var meta = ReadMetaInternal(dir);
                if (meta == null) continue;
                if (!string.IsNullOrWhiteSpace(machineId) &&
                    !string.Equals(meta.MachineId, machineId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                items.Add(meta);
            }
            items.Sort((a, b) => string.Compare(b.CreatedUtc, a.CreatedUtc, StringComparison.Ordinal));
            return items;
        }
    }

    public QuarantineMeta? GetItem(string actionId)
    {
        lock (_lock)
        {
            if (!TryGetItemDir(actionId, out var dir)) return null;
            return ReadMetaInternal(dir);
        }
    }

    public string ComputeFileSha256(string path) => ComputeSha256(path);

    public QuarantineMeta QuarantineFile(string actionId, string machineId, string sourcePath)
    {
        if (Paths.IsReadOnly)
            throw new InvalidOperationException("Modo somente leitura - quarentena bloqueada.");
        if (string.IsNullOrWhiteSpace(machineId))
            throw new ArgumentException("MachineId obrigatorio para quarentena.", nameof(machineId));
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Arquivo de origem nao encontrado para quarentena.", sourcePath);

        string safeId = ValidateActionId(actionId);
        lock (_lock)
        {
            var fi = new FileInfo(sourcePath);
            if (!CanFit(fi.Length))
            {
                throw new InvalidOperationException(
                    "Quarentena cheia (limite de 500 MB atingido). Exclua itens antigos manualmente antes de continuar.");
            }

            Directory.CreateDirectory(_rootDir);
            string itemDir = Path.Combine(_rootDir, safeId);
            if (Directory.Exists(itemDir))
                throw new InvalidOperationException($"Ja existe um item na quarentena com o id '{safeId}'.");

            string srcHash = ComputeSha256(sourcePath);
            string payloadPath = Path.Combine(itemDir, PayloadName);
            string metaPath = Path.Combine(itemDir, MetaName);
            string fullOriginalPath = Path.GetFullPath(sourcePath);

            Directory.CreateDirectory(itemDir);
            try
            {
                CopyWithFlush(sourcePath, payloadPath);
                string dstHash = ComputeSha256(payloadPath);
                if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Falha na verificacao SHA-256 ao copiar arquivo para a quarentena.");

                var meta = new QuarantineMeta(
                    ActionId: safeId,
                    MachineId: machineId,
                    OriginalPath: fullOriginalPath,
                    SizeBytes: fi.Length,
                    Sha256: srcHash,
                    CreatedUtc: DateTime.UtcNow.ToString("O"));

                WriteAllTextFlushed(metaPath, JsonSerializer.Serialize(meta, JsonOpts));
                File.Delete(fullOriginalPath);
                return meta;
            }
            catch
            {
                try { if (Directory.Exists(itemDir)) Directory.Delete(itemDir, recursive: true); } catch { }
                throw;
            }
        }
    }

    public bool RestoreFile(string actionId, string expectedMachineId)
    {
        if (Paths.IsReadOnly)
            throw new InvalidOperationException("Modo somente leitura - restauracao bloqueada.");

        string safeId = ValidateActionId(actionId);
        lock (_lock)
        {
            string itemDir = Path.Combine(_rootDir, safeId);
            var meta = ReadMetaInternal(itemDir)
                ?? throw new FileNotFoundException($"Item de quarentena '{safeId}' nao encontrado.");

            if (!string.Equals(meta.MachineId, expectedMachineId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Item de quarentena pertence a outra maquina - restauracao recusada.");

            string payloadPath = Path.Combine(itemDir, PayloadName);
            if (!File.Exists(payloadPath))
                throw new FileNotFoundException("Conteudo do item de quarentena nao encontrado.", payloadPath);

            string payloadHash = ComputeSha256(payloadPath);
            if (!string.Equals(payloadHash, meta.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Hash SHA-256 do arquivo em quarentena diverge do registrado.");

            string? parent = Path.GetDirectoryName(meta.OriginalPath);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            CopyWithFlush(payloadPath, meta.OriginalPath);
            string restoredHash = ComputeSha256(meta.OriginalPath);
            if (!string.Equals(restoredHash, meta.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Hash SHA-256 do arquivo restaurado diverge do esperado.");

            return true;
        }
    }

    public bool DeleteItem(string actionId)
    {
        if (Paths.IsReadOnly)
            throw new InvalidOperationException("Modo somente leitura - exclusao bloqueada.");

        string safeId = ValidateActionId(actionId);
        lock (_lock)
        {
            string itemDir = Path.Combine(_rootDir, safeId);
            if (!Directory.Exists(itemDir)) return false;
            Directory.Delete(itemDir, recursive: true);
            return true;
        }
    }

    private bool TryGetItemDir(string actionId, out string dir)
    {
        dir = string.Empty;
        if (string.IsNullOrWhiteSpace(actionId)) return false;
        try
        {
            string safeId = ValidateActionId(actionId);
            dir = Path.Combine(_rootDir, safeId);
            return Directory.Exists(dir);
        }
        catch
        {
            return false;
        }
    }

    private static QuarantineMeta? ReadMetaInternal(string itemDir)
    {
        string metaPath = Path.Combine(itemDir, MetaName);
        if (!File.Exists(metaPath)) return null;
        try
        {
            return JsonSerializer.Deserialize<QuarantineMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    private static string ValidateActionId(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId))
            throw new ArgumentException("ActionId invalido.", nameof(actionId));

        string trimmed = actionId.Trim();
        foreach (char c in trimmed)
        {
            bool ok = char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_';
            if (!ok)
                throw new ArgumentException("ActionId contem caracteres nao permitidos.", nameof(actionId));
        }
        return trimmed;
    }

    private static void CopyWithFlush(string sourcePath, string destPath)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
        dst.Flush(true);
    }

    private static void WriteAllTextFlushed(string path, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(true);
    }

    private static string ComputeSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
