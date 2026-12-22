using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Genio.Services;

/// <summary>
/// Cofre portatil da sessao: AES-256-GCM com chave derivada por Argon2id (GNV2).
/// Formato: AAD[16] ("GNV2" | memKiB u32 LE | iter u32 LE | par u32 LE) | salt(16) | nonce(12) | tag(16) | cifra.
/// </summary>
public static class Vault
{
    public const int MinPasswordLength = 12;
    public const int DefaultMemoryKiB = 32768; // 32 MB
    public const int DefaultIterations = 3;
    public const int DefaultParallelism = 1;

    private const int HeaderSize = 16;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int MinVaultSize = HeaderSize + SaltSize + NonceSize + TagSize;

    private static readonly byte[] Magic = "GNV2"u8.ToArray();
    private static readonly byte[] BlobMagic = "GNVB"u8.ToArray();

    public static bool Exists => File.Exists(Paths.VaultFile);

    public static byte[] DeriveVaultKey(
        string password,
        byte[] salt,
        int memoryKiB = DefaultMemoryKiB,
        int iterations = DefaultIterations,
        int parallelism = DefaultParallelism)
    {
        byte[] pwBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            return Argon2id.DeriveKey(pwBytes, salt, memoryKiB, iterations, parallelism, outputLength: 32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pwBytes);
        }
    }

    public static bool Save(string sessionJson, string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            throw new ArgumentException($"A senha mestra deve ter pelo menos {MinPasswordLength} caracteres.", nameof(password));

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] aad = BuildHeader(DefaultMemoryKiB, DefaultIterations, DefaultParallelism);
        byte[] key = DeriveVaultKey(password, salt, DefaultMemoryKiB, DefaultIterations, DefaultParallelism);
        byte[] plain = Encoding.UTF8.GetBytes(sessionJson);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[TagSize];

        try
        {
            using (var aes = new AesGcm(key, TagSize))
                aes.Encrypt(nonce, plain, cipher, tag, aad);

            byte[] blob = new byte[MinVaultSize + cipher.Length];
            int pos = 0;
            aad.CopyTo(blob, pos); pos += HeaderSize;
            salt.CopyTo(blob, pos); pos += SaltSize;
            nonce.CopyTo(blob, pos); pos += NonceSize;
            tag.CopyTo(blob, pos); pos += TagSize;
            cipher.CopyTo(blob, pos);

            return Paths.TryAtomicWrite(Paths.VaultFile, blob, out _);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Retorna o JSON da sessao ou null se a senha estiver errada / arquivo invalido.</summary>
    public static string? TryOpen(string password)
    {
        var (json, key) = TryOpenWithKey(password);
        if (key != null)
            CryptographicOperations.ZeroMemory(key);
        return json;
    }

    /// <summary>Abre o cofre e devolve tambem a chave derivada em memoria para criptografia auxiliar na sessao.</summary>
    public static (string? json, byte[]? key) TryOpenWithKey(string password)
    {
        if (string.IsNullOrEmpty(password))
            return (null, null);

        byte[]? key = null;
        byte[]? plain = null;
        try
        {
            byte[]? all = Paths.ReadWithBackupFallback(Paths.VaultFile);
            if (all == null || all.Length < MinVaultSize || !all.AsSpan(0, 4).SequenceEqual(Magic))
                return (null, null);

            uint memKiB = BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(4, 4));
            uint iters = BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(8, 4));
            uint par = BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(12, 4));

            if (par < 1 || par > 16 || iters < 1 || iters > 64 || memKiB < 8 * par || memKiB > 1_048_576)
                return (null, null);

            byte[] aad = all[0..HeaderSize];
            byte[] salt = all[HeaderSize..(HeaderSize + SaltSize)];
            byte[] nonce = all[(HeaderSize + SaltSize)..(HeaderSize + SaltSize + NonceSize)];
            byte[] tag = all[(HeaderSize + SaltSize + NonceSize)..MinVaultSize];
            byte[] cipher = all[MinVaultSize..];

            key = DeriveVaultKey(password, salt, (int)memKiB, (int)iters, (int)par);
            plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, TagSize))
                aes.Decrypt(nonce, cipher, tag, plain, aad);

            return (Encoding.UTF8.GetString(plain), key);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException)
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            return (null, null);
        }
        finally
        {
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Criptografa bytes arbitrarios com AES-256-GCM (formato "GNVB" | nonce(12) | tag(16) | cifra).</summary>
    public static byte[] EncryptBytes(byte[] plain, byte[] key)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] tag = new byte[TagSize];
        byte[] cipher = new byte[plain.Length];

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plain, cipher, tag, BlobMagic);

        byte[] output = new byte[4 + NonceSize + TagSize + cipher.Length];
        int pos = 0;
        BlobMagic.CopyTo(output, pos); pos += 4;
        nonce.CopyTo(output, pos); pos += NonceSize;
        tag.CopyTo(output, pos); pos += TagSize;
        cipher.CopyTo(output, pos);
        return output;
    }

    /// <summary>Descriptografa bytes no formato "GNVB"; retorna null se invalido ou adulterado.</summary>
    public static byte[]? DecryptBytes(byte[] data, byte[] key)
    {
        try
        {
            int headerLen = 4 + NonceSize + TagSize;
            if (data.Length < headerLen || !data.AsSpan(0, 4).SequenceEqual(BlobMagic))
                return null;

            ReadOnlySpan<byte> nonce = data.AsSpan(4, NonceSize);
            ReadOnlySpan<byte> tag = data.AsSpan(4 + NonceSize, TagSize);
            ReadOnlySpan<byte> cipher = data.AsSpan(headerLen);
            byte[] plain = new byte[cipher.Length];

            using (var aes = new AesGcm(key, TagSize))
                aes.Decrypt(nonce, cipher, tag, plain, BlobMagic);

            return plain;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] BuildHeader(int memoryKiB, int iterations, int parallelism)
    {
        byte[] header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), (uint)memoryKiB);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)iterations);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)parallelism);
        return header;
    }
}

/// <summary>
/// Obsoleto: DPAPI foi removido por portabilidade e seguranca. Mantido apenas como no-op seguro.
/// </summary>
public static class UnlockCache
{
    private static string FileFor(string machineId) => Path.Combine(Paths.PcDir(machineId), "unlock.dpapi");

    public static void Save(string machineId, string uuid, string password)
    {
        // No-op intencional: senha mestra nao e gravada em DPAPI do Windows.
    }

    public static string? TryLoad(string machineId, string uuid) => null;

    public static void Clear(string machineId)
    {
        try
        {
            string f = FileFor(machineId);
            if (File.Exists(f)) File.Delete(f);
        }
        catch { }
    }
}
