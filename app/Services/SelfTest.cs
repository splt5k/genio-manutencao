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
            // agy atualizado: nome novo de credencial surgindo durante a sessão
            string uni = "genio:selftest-unified", novo = "genio:selftest-nome-futuro", antes = "genio:selftest-do-cliente";
            string mine = "{\"id_token_email\":\"a@teste\",\"token\":\"1\"}";
            foreach (var t in CredStore.ListTargets()) CredStore.Delete(t);
            Check("guard: injeta nos dois nomes", SessionGuard.Inject(id, mine) && CredStore.Read().exists && CredStore.Read(uni).exists);
            CredStore.Write(mine.Replace("\"1\"", "\"2\""), novo);
            Check("guard: release apaga o nome novo criado pelo motor", SessionGuard.Release(id, null) && CredStore.ListTargets().Count == 0);
            CredStore.Write("{\"token\":\"cliente\"}", antes);
            SessionGuard.Inject(id, mine);
            SessionGuard.Release(id, null);
            Check("guard: entrada que já existia no PC fica intacta", CredStore.Read(antes).exists && CredStore.ListTargets().Count == 1);
            CredStore.Delete(antes);

            // marca de versão anterior (sem foto): a cópia migrada da nossa conta sai; a de outra conta fica
            CredStore.Write(mine); CredStore.Write(mine, uni); SessionGuard.Adopt(id);
            Check("guard: marca antiga também limpa a cópia migrada", SessionGuard.Release(id, null) && !CredStore.Read(uni).exists);
            CredStore.Write(mine); CredStore.Write(mine.Replace("a@teste", "b@teste"), uni); SessionGuard.Adopt(id);
            SessionGuard.Release(id, null);
            Check("guard: marca antiga preserva entrada de outra conta", CredStore.Read(uni).exists);
            CredStore.Delete(uni);

            // outra conta num PC que já tem sessão: guarda a do PC, usa a do Gênio e devolve
            foreach (var n in CredStore.ListTargets()) CredStore.Delete(n);
            string pc = "{\"id_token_email\":\"pc@teste\",\"token\":\"pc\"}";
            string g = "{\"id_token_email\":\"genio@teste\",\"token\":\"g\"}";
            bool PcBack() => CredStore.Read(uni).json == pc && CredStore.Backups().Count == 0 && CredStore.ListTargets().Count == 1;

            CredStore.Write(pc, uni); Vault.Save(g, "pw");
            Check("troca: guarda a sessão do PC", SessionGuard.Stash() && !CredStore.Read(uni).exists && CredStore.Backups().Count == 1);
            Check("troca: injeta a do Gênio", SessionGuard.Inject(id, g) && CredStore.Read(uni).json == g);
            Check("troca: ao sair a do PC volta idêntica", SessionGuard.Release(id, "pw") && PcBack() && Vault.TryOpen("pw") == g);

            SessionGuard.Stash(); SessionGuard.Adopt(id, null, CredStore.ListTargets());   // login que falhou
            SessionGuard.Release(id, null);
            Check("troca: login que falha devolve a sessão do PC", PcBack());

            SessionGuard.Stash(); SessionGuard.Inject(id, g);                             // queda: reabre sem senha
            SessionGuard.Release(id, null);
            Check("troca: depois de uma queda a sessão do PC volta", PcBack());

            SessionGuard.Stash();                                                          // queda antes da marca
            SessionGuard.Release(id, null);
            Check("troca: cópia sem marca é devolvida", PcBack());

            SessionGuard.Stash(); CredStore.Write(g, uni);                                 // outra instância usando
            Check("troca: sem marca não mexe na conta em uso", !SessionGuard.Release(id, null) && CredStore.Read(uni).json == g && CredStore.Backups().Count == 1);
            Check("troca: não sobrescreve o original guardado", !SessionGuard.Stash());
            CredStore.Delete(uni); SessionGuard.Release(id, null);

            Vault.Save(g, "pw");
            SessionGuard.Stash(); SessionGuard.Inject(id, g);
            string terceiro = "{\"id_token_email\":\"novo@teste\",\"token\":\"n\"}";
            CredStore.Write(terceiro, uni);                                                // dono do PC loga de novo durante o uso
            SessionGuard.Release(id, "pw");
            Check("troca: login novo durante o uso é preservado", CredStore.Read(uni).json == terceiro && CredStore.Backups().Count == 0 && Vault.TryOpen("pw") == g);
            CredStore.Delete(uni);
            File.Delete(Paths.VaultFile);
            // entrada ocupada por algo que não foi preservado de propósito: a cópia do PC não pode sumir
            CredStore.Write(pc, uni); SessionGuard.Stash();
            SessionGuard.Adopt(id, null, new[] { uni }, "genio@teste");
            CredStore.Write(g, uni);
            SessionGuard.Release(id, null);
            Check("troca: nome ocupado não apaga a cópia da sessão do PC", CredStore.Backups().Count == 1);
            CredStore.Delete(uni); SessionGuard.Release(id, null);
            Check("troca: e ela volta na próxima abertura", PcBack());
            CredStore.Delete(uni);

            string h = Path.Combine(Path.GetTempPath(), "genio_home_" + Guid.NewGuid().ToString("N")[..6]);
            string marker = Path.Combine(h, ".gemini", "antigravity-unified-session");
            AgyAuth.PrepareHome(h, h);
            Check("login: sem credencial unificada não cria marcador", !File.Exists(marker));
            CredStore.Write("{\"token\":\"u\"}", uni);
            AgyAuth.PrepareHome(h, h);
            Check("login: com credencial unificada cria o marcador na pasta do motor", File.Exists(marker));
            CredStore.Delete(uni);
            try { Directory.Delete(h, true); } catch { }
        }
        finally
        {
            foreach (var n in CredStore.Backups()) CredStore.Delete(CredStore.BackupName(n));
            foreach (var n in CredStore.ListTargets()) CredStore.Delete(n);
            CredStore.Target = old;
        }


        // Transcript ao vivo: raciocínio, comando exato e resultado, lidos enquanto o arquivo cresce
        try
        {
            string tf = Path.Combine(Path.GetTempPath(), "genio_tx_" + Guid.NewGuid().ToString("N")[..6] + ".jsonl");
            File.WriteAllText(tf, "{\"step_index\":0,\"type\":\"USER_INPUT\",\"content\":\"antigo\"}\n");
            var got = new List<string>();
            using (var tx = new LiveTranscript(tf))
            {
                tx.Entry += (k, t) => { lock (got) got.Add(k + ":" + t); };
                tx.Start();
                File.AppendAllText(tf, "{\"step_index\":1,\"type\":\"PLANNER_RESPONSE\",\"thinking\":\"Vou checar o disco.\",\"tool_calls\":[{\"name\":\"run_command\",\"args\":{\"CommandLine\":\"Get-PhysicalDisk | ft\"}}]}\n");
                System.Threading.Thread.Sleep(1200);
                File.AppendAllText(tf, "{\"step_index\":2,\"type\":\"GENERIC\",\"exit_code\":0,\"content\":\"x\"}\n{\"step_index\":3,\"type\":\"GENERIC\",\"exit_code\":2,\"content\":\"y\"}");   // a última ainda sem quebra de linha
                System.Threading.Thread.Sleep(1200);
                File.AppendAllText(tf, "\n");
                tx.Stop();
            }
            File.Delete(tf);
            string all = string.Join("|", got);
            Check("transcript: raciocínio, comando e resultados, sem repetir o passado (" + all + ")", all == "think:Vou checar o disco.|cmd:Get-PhysicalDisk | ft|ok:concluído|fail:falhou (código 2)");
        }
        catch (Exception ex) { Check("transcript: " + ex.Message, false); }

        // Job Object: o filho que se desliga do pai também morre ao parar o motor
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"ping -n 3 127.0.0.1 >nul & start \"\" /b ping -n 61 127.0.0.1 >nul & ping -n 61 127.0.0.1 >nul\"") { CreateNoWindow = true, UseShellExecute = false };
            using var job = ProcJob.Create();
            using var root = System.Diagnostics.Process.Start(psi)!;
            job!.Assign(root);
            System.Threading.Thread.Sleep(5000);
            int Alive() => System.Diagnostics.Process.GetProcessesByName("PING").Count(p => { try { return p.StartTime > DateTime.Now.AddSeconds(-15); } catch { return false; } });
            int before = Alive();
            job.Terminate();
            System.Threading.Thread.Sleep(1500);
            Check($"job: o filho desligado do pai existia ({before}) e morreu com o job", before > 0 && Alive() == 0);
        }
        catch (Exception ex) { Check("job: " + ex.Message, false); }
        // senhas escondidas na tela: o texto real nunca muda, só a exibição
        {
            string R(string s) => Genio.Ui.Secrets.Redact(s);
            Check("senha: 'senha: Casa@123' escondida", R("a senha: Casa@123 ok") == "a senha: •••••• ok");
            Check("senha: 'senha do wifi é X' escondida", R("senha do wifi é Zebra#9, certo") == "senha do wifi é ••••••, certo");
            Check("senha: markdown **Senha:** valor", R("**Senha:** Abc12345") == "**Senha:** ••••••");
            Check("senha: --password e /pass:", R("tool --password S3cret! /pass:Outra1") == "tool --password •••••• /pass:••••••");
            Check("senha: usuário:senha@ em URL", R("ftp://admin:Pa55w0rd@srv/x") == "ftp://admin:••••••@srv/x");
            Check("senha: ||manual||", R("anota ||12345|| ai") == "anota |||| ai".Replace("||||", "||••••••||") || R("anota ||12345|| ai") == "anota ||••••••|| ai");
            Check("senha: texto comum não muda", R("O PC está lento e a senha foi trocada ontem.") == "O PC está lento e a senha foi trocada ontem.");
            Check("senha: Mark/Unmark devolve o original", Genio.Ui.Secrets.Unmark(Genio.Ui.Secrets.Mark("senha: a*b`c9")) == "senha: a*b`c9");
        }
        // cartão de memória: só afirma o que está provado (regressão: 2x8 GB foi mostrado como "Single channel" por engano)
        {
            string Ch(string type, params (string, string)[] m) => HwSummary.Channels(m, type);
            Check("ram: um módulo = Single channel", Ch("DDR5", ("BANK 0", "DIMM 1")) == "Single channel");
            Check("ram: um módulo LPDDR não afirma canal", Ch("LPDDR5", ("BANK 0", "DIMM 1")) == "");
            Check("ram: ChannelA + ChannelB = Dual", Ch("DDR4", ("BANK 0", "ChannelA-DIMM0"), ("BANK 1", "ChannelB-DIMM0")) == "Dual channel");
            Check("ram: DIMM_A1 + DIMM_B1 = Dual", Ch("DDR4", ("", "DIMM_A1"), ("", "DIMM_B1")) == "Dual channel");
            Check("ram: Controller0-ChannelA + Controller1-ChannelA = Dual (controladores diferentes)", Ch("DDR5", ("", "Controller0-ChannelA-DIMM0"), ("", "Controller1-ChannelA-DIMM0")) == "Dual channel");
            Check("ram: dois módulos no mesmo rótulo NÃO afirma Single", Ch("DDR4", ("", "ChannelA-DIMM0"), ("", "ChannelA-DIMM1")) == "");
            Check("ram: rótulos ilegíveis não afirmam nada", Ch("DDR4", ("BANK 0", "DIMM 1"), ("BANK 1", "DIMM 3")) == "");
            Check("ram: 2x8 mostra o total", HwSummary.SizeText(new[] { 8.0, 8.0 }) == "2x8 GB (16 GB)");
            Check("ram: 8 + 4 mostra o total", HwSummary.SizeText(new[] { 8.0, 4.0 }) == "8 + 4 GB (12 GB)");
            Check("ram: um módulo sem total repetido", HwSummary.SizeText(new[] { 16.0 }) == "16 GB");
        }
        // uso de tokens informado pelo agy
        {
            using var d = System.Text.Json.JsonDocument.Parse("{\"status\":\"SUCCESS\",\"usage\":{\"input_tokens\":12845,\"output_tokens\":353,\"thinking_tokens\":262,\"cache_read_tokens\":8117,\"total_tokens\":13198}}");
            var u = TokenUsage.From(d.RootElement);
            Check("tokens: lê o usage do result", u != null && u.Input == 12845 && u.CacheRead == 8117 && u.Total == 13460);
            Check("tokens: rótulo legível", u?.Label() == "12,8 mil entrada (8,1 mil em cache) · 615 saída");
            using var e = System.Text.Json.JsonDocument.Parse("{\"status\":\"SUCCESS\"}");
            Check("tokens: sem usage não quebra", TokenUsage.From(e.RootElement) == null);
        }
        // subagentes: blocos ```tarefa
        {
            string t = "Delego.\n\n```tarefa rede\nVerifique DNS e gateway.\n```\n\n```tarefa disco\nVerifique o SMART.\n```\n\n```tarefa memoria\nainda escrevendo";
            var tasks = Genio.Ui.MainWindow.ExtractTasks(ref t);
            Check("tarefa: extrai só os blocos fechados", tasks.Count == 2 && tasks[0].name == "rede" && tasks[1].name == "disco");
            Check("tarefa: blocos saem do texto exibido (inclusive o incompleto)", t == "Delego.");
            string u = "Sem delegar."; Check("tarefa: texto sem bloco não muda", Genio.Ui.MainWindow.ExtractTasks(ref u).Count == 0 && u == "Sem delegar.");
        }
        foreach (var d in new[] { id, "PC_TEST0002" }) try { Directory.Delete(Paths.PcDir(d), true); } catch { }
        log.AppendLine(fails == 0 ? "\nTODOS OS TESTES PASSARAM" : $"\n{fails} TESTE(S) FALHARAM");
        File.WriteAllText(Path.Combine(Paths.Dados, "selftest.txt"), log.ToString());
        return fails;
    }
}
#endif
