namespace Genio.Services;

/// <summary>
/// Controla a credencial injetada no PC do cliente. A posse NÃO é deduzida do conteúdo/comentário
/// (o agy reescreve a credencial ao renovar o token e apaga qualquer marca): vale o arquivo
/// <c>injetado.flag</c> gravado ANTES da injeção, na pasta deste PC. Linhas extras do arquivo
/// são nomes de outros alvos criados por um login nosso, que também devem ser removidos.
/// </summary>
public static class SessionGuard
{
    private static string Flag(string id) => Path.Combine(Paths.PcDir(id), "injetado.flag");

    public static bool IsInjected(string id) => File.Exists(Flag(id));

    /// <summary>Marca como nossa uma credencial criada por um login que fizemos (e o alvo em que o agy a gravou).</summary>
    public static void Adopt(string id, string? target = null)
    {
        Paths.EnsurePc(id);
        File.WriteAllText(Flag(id), DateTime.UtcNow.ToString("O") + (string.IsNullOrEmpty(target) ? "" : "\n" + target));
    }

    /// <summary>Injeta a sessão. Só deve ser chamado quando NÃO há credencial de terceiros no PC.</summary>
    public static bool Inject(string id, string json, string? target = null)
    {
        string t = string.IsNullOrEmpty(target) ? CredStore.Target : target;
        Adopt(id, t == CredStore.Target ? null : t);   // marca antes de escrever (e anota o alvo alternativo para a limpeza)
        if (CredStore.Write(json, t)) return true;
        try { File.Delete(Flag(id)); } catch { }
        return false;
    }

    /// <summary>
    /// Se a credencial foi injetada por nós: salva no cofre a versão atual (token renovado pelo agy),
    /// apaga a credencial do PC incondicionalmente e remove a marca. Sem marca, não toca em nada.
    /// </summary>
    public static bool Release(string id, string? password)
    {
        if (!IsInjected(id)) return false;
        string[] extra = Array.Empty<string>();
        try { extra = File.ReadAllLines(Flag(id)).Skip(1).Where(l => l.Length > 0).ToArray(); } catch { }
        try
        {
            var (exists, cur) = CredStore.Read();
            if (!exists && extra.Length > 0) (exists, cur) = CredStore.Read(extra[0]);
            if (exists && password != null && cur != null && cur.TrimStart().StartsWith('{')
                && Vault.TryOpen(password) is string old && old != cur)
                Vault.Save(cur, password);   // tokens renovados voltam para o pendrive
        }
        catch (Exception ex) { Paths.Log("resave: " + ex.Message); }
        try { CredStore.Delete(); } catch (Exception ex) { Paths.Log("delete cred: " + ex.Message); }
        foreach (var t in extra) { try { CredStore.Delete(t); } catch (Exception ex) { Paths.Log("delete cred extra: " + ex.Message); } }
        try { File.Delete(Flag(id)); } catch { }
        return true;
    }
}
