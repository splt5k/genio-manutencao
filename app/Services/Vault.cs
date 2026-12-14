using System.Security.Cryptography;
using System.Text;

namespace Genio.Services;

/// <summary>
/// Cofre da sessão Google: AES-256-GCM com chave derivada da senha mestra (PBKDF2-SHA256).
/// Formato: "GNV1" | salt(16) | nonce(12) | tag(16) | cifra.
/// </summary>
public static class Vault
{
    private const int Iterations = 300_000;
    private static readonly byte[] Magic = "GNV1"u8.ToArray();

    public static bool Exists => File.Exists(Paths.VaultFile);

    public static void Save(string sessionJson, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations,
            HashAlgorithmName.SHA256, 32);
        byte[] plain = Encoding.UTF8.GetBytes(sessionJson);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Magic);

        using var ms = new MemoryStream();
        ms.Write(Magic); ms.Write(salt); ms.Write(nonce); ms.Write(tag); ms.Write(cipher);

        string tmp = Paths.VaultFile + ".tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, Paths.VaultFile, overwrite: true);
        CryptographicOperations.ZeroMemory(key);
    }

    /// <summary>Retorna o JSON da sessão ou null se a senha estiver errada / arquivo inválido.</summary>
    public static string? TryOpen(string password)
    {
        try
        {
            byte[] all = File.ReadAllBytes(Paths.VaultFile);
            if (all.Length < 4 + 16 + 12 + 16 || !all.AsSpan(0, 4).SequenceEqual(Magic)) return null;
            byte[] salt = all[4..20];
            byte[] nonce = all[20..32];
            byte[] tag = all[32..48];
            byte[] cipher = all[48..];
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations,
                HashAlgorithmName.SHA256, 32);
            byte[] plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, cipher, tag, plain, Magic);
            CryptographicOperations.ZeroMemory(key);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException) { return null; }
        catch (IOException) { return null; }
    }
}

/// <summary>
/// Cache da senha mestra preso a ESTE PC (DPAPI CurrentUser + UUID como entropia).
/// Permite retomar após reboot sem redigitar. Copiado para outro PC, é inútil.
/// Expira em 24 h e é apagado ao encerrar o atendimento.
/// </summary>
public static class UnlockCache
{
    private static string FileFor(string machineId) => Path.Combine(Paths.PcDir(machineId), "unlock.dpapi");
    private static byte[] Entropy(string uuid) => SHA256.HashData(Encoding.UTF8.GetBytes("genio:" + uuid));

    public static void Save(string machineId, string uuid, string password)
    {
        string payload = DateTime.UtcNow.ToString("O") + "\n" + password;
        byte[] blob = System.Security.Cryptography.ProtectedData.Protect(
            Encoding.UTF8.GetBytes(payload), Entropy(uuid),
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(FileFor(machineId), blob);
    }

    public static string? TryLoad(string machineId, string uuid)
    {
        try
        {
            string f = FileFor(machineId);
            if (!File.Exists(f)) return null;
            byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(
                File.ReadAllBytes(f), Entropy(uuid),
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            string text = Encoding.UTF8.GetString(plain);
            int nl = text.IndexOf('\n');
            if (nl < 0) return null;
            if (!DateTime.TryParse(text[..nl], null, System.Globalization.DateTimeStyles.RoundtripKind, out var when)
                || DateTime.UtcNow - when > TimeSpan.FromHours(24))
            {
                Clear(machineId);
                return null;
            }
            return text[(nl + 1)..];
        }
        catch { return null; }
    }

    public static void Clear(string machineId)
    {
        try { File.Delete(FileFor(machineId)); } catch { }
    }
}
