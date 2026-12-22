using System.Runtime.InteropServices;
using System.Text;

namespace Genio.Services;

/// <summary>Acesso ao Credential Manager do Windows (alvo usado pelo agy). A posse é decidida por <see cref="SessionGuard"/>.</summary>
public static class CredStore
{
    /// <summary>Alvo do agy. Só os testes automáticos trocam este valor.</summary>
    internal static string Target = DefaultTarget;
    private const string DefaultTarget = "gemini:antigravity";

    /// <summary>Nomes que o agy já usou (ele se atualiza e pode mudar o nome: 1.6 passou a usar "-unified").</summary>
    public static string[] KnownTargets => new[] { Target, Target + "-unified" };

    /// <summary>Entradas que podem ser do agy. Nos testes (alvo trocado) o escopo fica só no prefixo de teste, sem tocar em credencial real.</summary>
    private static bool InScope(string name) => Target == DefaultTarget
        ? !name.StartsWith("genio:", StringComparison.OrdinalIgnoreCase)
          && (name.Contains("antigravity", StringComparison.OrdinalIgnoreCase) || name.Contains("gemini", StringComparison.OrdinalIgnoreCase))
        : name.StartsWith(Target, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nomes das entradas no escopo, mesmo as que não guardam sessão legível.</summary>
    public static List<string> ListTargets()
    {
        var list = new List<string>();
        if (!CredEnumerate(null, 0, out int n, out IntPtr arr)) return list;
        try
        {
            for (int i = 0; i < n; i++)
            {
                var c = Marshal.PtrToStructure<CREDENTIAL>(Marshal.ReadIntPtr(arr, i * IntPtr.Size));
                if (c.Type == TypeGeneric && InScope(c.TargetName ?? "")) list.Add(c.TargetName!);
            }
        }
        finally { CredFree(arr); }
        return list;
    }
    private const int TypeGeneric = 1;
    private const int PersistLocalMachine = 2;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr ptr);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredWrite([In] ref CREDENTIAL cred, uint flags);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredEnumerate(string? filter, int flags, out int count, out IntPtr creds);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr ptr);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    public static (bool exists, string? json) Read() => Read(Target);

    public static (bool exists, string? json) Read(string target)
    {
        if (!CredRead(target, TypeGeneric, 0, out var ptr)) return (false, null);
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            byte[] bytes = new byte[c.CredentialBlobSize];
            if (c.CredentialBlobSize > 0) Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            return (true, Encoding.UTF8.GetString(bytes));
        }
        finally { CredFree(ptr); }
    }

    /// <summary>
    /// Procura no Credential Manager entradas do agy/Gemini (qualquer nome com "antigravity" ou "gemini") que guardem uma sessão JSON.
    /// Serve para achar a credencial logo depois do login, mesmo que o agy a grave com outro nome de alvo.
    /// </summary>
    public static List<(string target, string json)> FindSessions()
    {
        var list = new List<(string, string)>();
        if (!CredEnumerate(null, 0, out int n, out IntPtr arr)) return list;
        try
        {
            for (int i = 0; i < n; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                var c = Marshal.PtrToStructure<CREDENTIAL>(p);
                string name = c.TargetName ?? "";
                if (!InScope(name)) continue;
                if (c.CredentialBlobSize <= 0) continue;
                byte[] b = new byte[c.CredentialBlobSize];
                Marshal.Copy(c.CredentialBlob, b, 0, b.Length);
                string s = Encoding.UTF8.GetString(b);
                if (s.TrimStart().StartsWith('{')) list.Add((name, s));
            }
        }
        finally { CredFree(arr); }
        return list;
    }

    public static bool Write(string json) => Write(json, Target);

    public static bool Write(string json, string target)
    {
        byte[] blob = Encoding.UTF8.GetBytes(json);
        IntPtr p = Marshal.AllocHGlobal(Math.Max(1, blob.Length));
        try
        {
            Marshal.Copy(blob, 0, p, blob.Length);
            var cred = new CREDENTIAL
            {
                Type = TypeGeneric,
                TargetName = target,
                Comment = "Gênio da Manutenção",
                CredentialBlobSize = blob.Length,
                CredentialBlob = p,
                Persist = PersistLocalMachine,
                UserName = target.StartsWith("gemini:", StringComparison.Ordinal) ? target["gemini:".Length..] : "antigravity"
            };
            return CredWrite(ref cred, 0);
        }
        finally
        {
            Marshal.Copy(new byte[blob.Length], 0, p, blob.Length);
            Marshal.FreeHGlobal(p);
        }
    }

    private const string BackupPrefix = "genio:backup:";
    internal static string BackupName(string target) => BackupPrefix + target;

    /// <summary>Entradas guardadas de lado (nome original), só as que pertencem ao escopo atual.</summary>
    public static List<string> Backups()
    {
        var list = new List<string>();
        if (!CredEnumerate(null, 0, out int n, out IntPtr arr)) return list;
        try
        {
            for (int i = 0; i < n; i++)
            {
                var c = Marshal.PtrToStructure<CREDENTIAL>(Marshal.ReadIntPtr(arr, i * IntPtr.Size));
                string name = c.TargetName ?? "";
                if (c.Type == TypeGeneric && name.StartsWith(BackupPrefix, StringComparison.OrdinalIgnoreCase) && InScope(name[BackupPrefix.Length..]))
                    list.Add(name[BackupPrefix.Length..]);
            }
        }
        finally { CredFree(arr); }
        return list;
    }

    /// <summary>Copia uma entrada byte a byte (dados, usuário, comentário) para outro nome e confere o resultado.</summary>
    public static bool Copy(string from, string to)
    {
        if (!CredRead(from, TypeGeneric, 0, out var ptr)) return false;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            c.TargetName = to;
            if (!CredWrite(ref c, 0) || !CredRead(to, TypeGeneric, 0, out var check)) return false;
            try
            {
                var d = Marshal.PtrToStructure<CREDENTIAL>(check);
                return d.UserName == c.UserName && Blob(c).AsSpan().SequenceEqual(Blob(d));
            }
            finally { CredFree(check); }
        }
        finally { CredFree(ptr); }
    }

    private static byte[] Blob(CREDENTIAL c)
    {
        var b = new byte[c.CredentialBlobSize];
        if (b.Length > 0) Marshal.Copy(c.CredentialBlob, b, 0, b.Length);
        return b;
    }

    public static bool Delete() => CredDelete(Target, TypeGeneric, 0);
    public static bool Delete(string target) => CredDelete(target, TypeGeneric, 0);
}
