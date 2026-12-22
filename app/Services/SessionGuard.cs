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

    /// <summary>
    /// Marca como nossa a sessão deste PC. <paramref name="pre"/> é a foto das entradas que já existiam: na saída, tudo o que
    /// surgiu depois é nosso, mesmo que o agy (atualizado) tenha regravado a sessão com um nome novo.
    /// </summary>
    public static void Adopt(string id, string? target = null, IEnumerable<string>? pre = null, string? owner = null)
    {
        Paths.EnsurePc(id);
        var lines = new List<string> { DateTime.UtcNow.ToString("O") };
        if (pre != null) { lines.Add("v2"); lines.AddRange(pre.Select(p => "pre:" + p)); }
        if (!string.IsNullOrEmpty(owner)) lines.Add("owner:" + owner);
        if (!string.IsNullOrEmpty(target)) lines.Add(target);
        File.WriteAllText(Flag(id), string.Join("\n", lines));
    }

    /// <summary>Injeta a sessão. Só deve ser chamado quando NÃO há sessão de terceiros no PC.</summary>
    public static bool Inject(string id, string json, string? target = null)
    {
        var pre = CredStore.ListTargets();
        var names = CredStore.KnownTargets.Append(string.IsNullOrEmpty(target) ? CredStore.Target : target)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !pre.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (names.Count == 0) return false;
        Paths.EnsurePc(id);
        Adopt(id, null, pre, AgyInfo.Account(json).email);        // marca antes de escrever
        File.AppendAllText(Flag(id), "\n" + string.Join("\n", names));
        bool any = false;
        foreach (var n in names) any |= CredStore.Write(json, n);   // os dois nomes: motor antigo ou novo encontra
        if (!any) { try { File.Delete(Flag(id)); } catch { } }
        return any;
    }

    private static bool IsName(string line) => line != "v2" && !line.StartsWith("pre:") && !line.StartsWith("owner:");

    /// <summary>
    /// Guarda de lado a sessão que já existe neste PC, para o Gênio usar outra conta. A cópia fica no próprio Credential
    /// Manager (nunca no pendrive) e o original só é apagado depois de a cópia ser conferida. <see cref="Release"/> devolve.
    /// </summary>
    public static bool Stash()
    {
        var names = CredStore.FindSessions().Select(s => s.target)
            .Concat(CredStore.KnownTargets.Where(n => CredStore.Read(n).exists))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) return true;
        // Já há cópia não devolvida (outra instância ou queda): não sobrescreve o original guardado.
        if (names.Any(n => CredStore.Read(CredStore.BackupName(n)).exists)) return false;
        foreach (var n in names)
            if (!CredStore.Copy(n, CredStore.BackupName(n)))
            {
                foreach (var b in names) CredStore.Delete(CredStore.BackupName(b));   // originais intactos
                return false;
            }
        foreach (var n in names)
            if (!CredStore.Delete(n)) { Restore(); return false; }
        return true;
    }

    /// <summary>
    /// Devolve ao PC o que foi guardado. Se o nome já está ocupado, a cópia só é descartada quando ele está em
    /// <paramref name="ownerLogins"/> (login novo do dono do PC, que prevalece); senão fica guardada.
    /// </summary>
    private static bool Restore(ISet<string>? ownerLogins = null)
    {
        bool any = false;
        foreach (var n in CredStore.Backups())
        {
            try
            {
                string backup = CredStore.BackupName(n);
                if (CredStore.Read(n).exists)
                {
                    if (ownerLogins?.Contains(n) == true) CredStore.Delete(backup);
                    else Paths.Log("sessão do PC segue guardada; o nome está em uso: " + n);
                }
                else if (CredStore.Copy(backup, n)) { CredStore.Delete(backup); any = true; }
                else Paths.Log("não consegui devolver a sessão do PC: " + n);
            }
            catch (Exception ex) { Paths.Log("restore cred: " + ex.Message); }
        }
        return any;
    }

    /// <summary>
    /// Confere com o motor se a sessão injetada foi aceita. Se não, tenta um nome de cada vez (motor antigo e novo esperam
    /// nomes diferentes). Só mexe em entradas que a marca diz serem nossas.
    /// </summary>
    public static async Task ConfirmAsync(string id, string json, string motor)
    {
        if (!IsInjected(id) || await AgyAuth.SignedInAsync(motor, id) != false) return;
        var written = File.ReadAllLines(Flag(id)).Skip(1).Where(l => l.Length > 0 && IsName(l)).ToList();
        string marker = Path.Combine(Paths.AgyHome(id), ".gemini", "antigravity-unified-session");
        foreach (var only in written)
        {
            foreach (var n in written) CredStore.Delete(n);
            try { File.Delete(marker); } catch { }
            CredStore.Write(json, only);
            if (await AgyAuth.SignedInAsync(motor, id) == true) { Paths.Log("sessão aceita pelo motor no alvo " + only); return; }
        }
        Paths.Log("o motor não aceitou a sessão injetada em nenhum alvo");
        foreach (var n in written) CredStore.Write(json, n);
    }

    /// <summary>
    /// Se a sessão é nossa: salva no cofre a versão atual (token renovado pelo agy), apaga do PC o que é nosso
    /// e remove a marca; depois devolve a sessão do PC, se estava guardada. Sem marca, só devolve o que estiver guardado.
    /// </summary>
    public static bool Release(string id, string? password)
    {
        if (!IsInjected(id)) return Restore();
        string[] lines = Array.Empty<string>();
        try { lines = File.ReadAllLines(Flag(id)).Skip(1).Where(l => l.Length > 0).ToArray(); } catch { }
        bool v2 = lines.Contains("v2");
        var pre = lines.Where(l => l.StartsWith("pre:")).Select(l => l[4..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var written = lines.Where(IsName).ToList();
        string? injected = lines.FirstOrDefault(l => l.StartsWith("owner:"))?[6..];
        var mine = written.Append(CredStore.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try { if (v2) mine.UnionWith(CredStore.ListTargets()); } catch (Exception ex) { Paths.Log("list cred: " + ex.Message); }
        mine.ExceptWith(pre);

        string? old = password != null ? Vault.TryOpen(password) : null;
        // Sem senha (sair da conta, encerrar à força) o dono vem da própria entrada que gravamos.
        string? owner = injected ?? AgyInfo.Account(old).email
            ?? (v2 ? written : written.Append(CredStore.Target)).Select(w => AgyInfo.Account(CredStore.Read(w).json).email).FirstOrDefault(e => e != null);
        // Marca de versão anterior: o motor atualizado pode ter copiado a nossa sessão para o nome novo. Só apaga se for a mesma conta.
        string migrated = CredStore.Target + "-unified";
        if (!v2 && owner != null && !mine.Contains(migrated) && AgyInfo.Account(CredStore.Read(migrated).json).email == owner) mine.Add(migrated);
        string? renewed = null;
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // logins do dono do PC feitos durante o uso
        foreach (var t in mine.ToList())
        {
            try
            {
                var (exists, cur) = CredStore.Read(t);
                if (!exists || cur == null || !cur.TrimStart().StartsWith('{')) continue;
                string? who = AgyInfo.Account(cur).email;
                // Comprovadamente de outra conta (alguém logou durante o atendimento): fica, e não vai para o cofre.
                if (owner != null && who != null && who != owner) { mine.Remove(t); kept.Add(t); continue; }
                if (old != null && cur != old && AgyInfo.Account(old).email == who) renewed = cur;
            }
            catch (Exception ex) { Paths.Log("read cred: " + ex.Message); }
        }
        try { if (renewed != null) Vault.Save(renewed, password!); }   // tokens renovados voltam para o pendrive
        catch (Exception ex) { Paths.Log("resave: " + ex.Message); }
        foreach (var t in mine) { try { CredStore.Delete(t); } catch (Exception ex) { Paths.Log("delete cred: " + ex.Message); } }
        // Sobrou algo nosso (o Windows recusou apagar ou o motor regravou): mantém a marca para a próxima abertura tentar de novo.
        var left = mine.Where(t => CredStore.Read(t).exists).ToList();
        if (left.Count == 0) { try { File.Delete(Flag(id)); } catch { } }
        else Paths.Log("credencial não removida: " + string.Join(", ", left));
        Restore(kept);
        return true;
    }
}
