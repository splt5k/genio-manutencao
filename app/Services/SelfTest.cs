#if DEBUG
using System.Text;

namespace Genio.Services;

/// <summary>Autoteste (só Debug): roda com --selftest e grava o resultado em Dados\selftest.txt. Não toca na sessão real.</summary>
public static class SelfTest
{
    public static int Run()
    {
        var log = new StringBuilder();
        int fails = 0;
        void Check(string name, bool ok) { log.AppendLine((ok ? "OK    " : "FALHOU ") + name); if (!ok) fails++; }

        if (Vault.Exists) { File.WriteAllText(Path.Combine(Paths.Dados, "selftest.txt"), "ABORTADO: esta pasta tem um cofre real (sessao.enc). Rode o autoteste em uma pasta sem Dados."); return 2; }
        Paths.EnsureBase();

        // --- Vault ---
        const string json = "{\"token\":\"SEGREDO-123\"}";
        Vault.Save(json, "senha-certa");
        Check("vault: abre com a senha certa", Vault.TryOpen("senha-certa") == json);
        Check("vault: recusa senha errada", Vault.TryOpen("senha-errada") == null);
        Check("vault: arquivo não contém o segredo em claro", !Encoding.UTF8.GetString(File.ReadAllBytes(Paths.VaultFile)).Contains("SEGREDO"));
        var bytes = File.ReadAllBytes(Paths.VaultFile); bytes[^1] ^= 0xFF; File.WriteAllBytes(Paths.VaultFile, bytes);
        Check("vault: detecta arquivo adulterado", Vault.TryOpen("senha-certa") == null);
        File.Delete(Paths.VaultFile);

        // --- PcStore: chegada / reboot ---
        string id = "PC_TEST0001";
        try { Directory.Delete(Paths.PcDir(id), true); } catch { }
        var now = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var m = new MachineInfo { MachineId = id, Uuid = "UUID-TESTE", Hostname = "TESTE", BootTime = now };
        var s1 = PcStore.Open(m);
        Check("pc: primeira abertura = PC novo", s1.Arrival == Arrival.NewPc);
        s1.Log("usuario", "pedido de teste");
        var s2 = PcStore.Open(m);
        Check("pc: reabrir no mesmo boot = retomada sem reboot", s2.Arrival == Arrival.SameBootResume);
        s2.State.LastBoot = now - TimeSpan.FromDays(1); s2.Save();
        var s3 = PcStore.Open(m);
        Check("pc: boot diferente com atendimento aberto = reboot real", s3.Arrival == Arrival.RebootResume);
        Check("pc: resumo contém o histórico", s3.BuildResumeSummary().Contains("pedido de teste"));
        s3.EndEngagement();
        var s4 = PcStore.Open(m);
        Check("pc: após encerrar, volta como PC conhecido (sem falso reboot)", s4.Arrival == Arrival.KnownPc);
        var other = new MachineInfo { MachineId = "PC_TEST0002", Uuid = "OUTRO", Hostname = "OUTRO", BootTime = now };
        var s5 = PcStore.Open(other);
        Check("pc: outro PC não herda o histórico", s5.Arrival == Arrival.NewPc && !s5.BuildResumeSummary().Contains("pedido de teste"));

        // --- cache de senha preso ao PC ---
        UnlockCache.Save(id, "UUID-TESTE", "minha-senha");
        Check("cache: recupera no mesmo PC", UnlockCache.TryLoad(id, "UUID-TESTE") == "minha-senha");
        Check("cache: inútil com outro UUID", UnlockCache.TryLoad(id, "OUTRO-UUID") == null);
        UnlockCache.Clear(id);
        Check("cache: apagado ao limpar", UnlockCache.TryLoad(id, "UUID-TESTE") == null);

        // --- credencial: posse por arquivo de marca (nunca pelo conteúdo/comentário), alvo de teste ---
        string old = CredStore.Target; CredStore.Target = "genio:selftest";
        try
        {
            CredStore.Delete();
            Check("cred: alvo de teste começa vazio", !CredStore.Read().exists);

            // sessão nossa: injetada, depois o agy "renova" o token reescrevendo a credencial (sem comentário/marca)
            Vault.Save("{\"token\":\"antigo\"}", "pw");
            Check("guard: injeta e marca", SessionGuard.Inject(id, "{\"token\":\"antigo\"}") && SessionGuard.IsInjected(id));
            CredStore.Delete(); CredStore.Write("{\"token\":\"renovado\"}");   // simula o agy reescrevendo
            Check("guard: release remove a credencial mesmo reescrita", SessionGuard.Release(id, "pw") && !CredStore.Read().exists);
            Check("guard: token renovado voltou para o cofre", Vault.TryOpen("pw") == "{\"token\":\"renovado\"}");
            Check("guard: marca removida", !SessionGuard.IsInjected(id));

            // credencial de terceiros (sem marca): nunca tocada
            CredStore.Write("{\"token\":\"de-outro\"}");
            Check("guard: sem marca, release não faz nada", !SessionGuard.Release(id, "pw") && CredStore.Read().exists);

            // login em PC novo: o agy grava a sessão num alvo com outro nome; a posse registra os dois e a limpeza remove ambos
            string alt = "genio:selftest-alt";
            CredStore.Write("{\"token\":\"x\"}");                                      // alvo padrão

            CredStore.Target = alt; CredStore.Write("{\"token\":\"y\"}"); CredStore.Target = "genio:selftest";
            SessionGuard.Adopt(id, alt);
            Check("guard: varredura acha sessão fora do alvo padrão", CredStore.Read(alt).exists);
            Check("guard: release remove alvo padrão e alternativo", SessionGuard.Release(id, null) && !CredStore.Read().exists && !CredStore.Read(alt).exists);
            CredStore.Delete();
            File.Delete(Paths.VaultFile);
        }
        finally { CredStore.Delete(); CredStore.Target = old; }

        foreach (var d in new[] { id, "PC_TEST0002" }) try { Directory.Delete(Paths.PcDir(d), true); } catch { }
        log.AppendLine(fails == 0 ? "\nTODOS OS TESTES PASSARAM" : $"\n{fails} TESTE(S) FALHARAM");
        File.WriteAllText(Path.Combine(Paths.Dados, "selftest.txt"), log.ToString());
        return fails;
    }
}
#endif
