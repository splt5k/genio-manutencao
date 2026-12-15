using Genio.Services;

namespace Genio.Ui;

public static class Prompts
{
    public sealed record QuickAction(string Label, string Prompt, bool Broad = false);

    public static readonly QuickAction[] Quick =
    {
        new("Diagnóstico geral", "Faça um diagnóstico geral deste PC: saúde do disco (SMART), uso de CPU/RAM, erros críticos recentes no Event Log, serviços com falha, atualizações pendentes e antivírus. Ao final, liste os problemas por prioridade e o que recomenda fazer.", true),
        new("PC lento", "O PC está lento. Descubra a causa: processos que mais consomem CPU/RAM/disco, programas na inicialização, espaço em disco e saúde do disco. Explique o que achou antes de mexer em qualquer coisa."),
        new("Internet / Rede", "Diagnostique problemas de rede e internet: adaptadores, IP/DNS/gateway, teste de conectividade e resolução de nomes, proxy e firewall. Explique o que achou."),
        new("Disco e SMART", "Verifique a saúde dos discos (SMART/estado físico), espaço livre, erros de sistema de arquivos nos logs e se há necessidade de chkdsk. Não rode reparos sem eu confirmar."),
        new("Erros recentes", "Liste e interprete os erros e críticos mais relevantes do Event Log nas últimas 24 horas, agrupando por causa provável."),
        new("Segurança", "Verifique o status do Windows Defender/antivírus, firewall, atualizações de segurança pendentes e sinais comuns de malware (processos e itens de inicialização suspeitos). Só leitura por enquanto."),
        new("Windows Update", "Verifique o estado do Windows Update: atualizações pendentes, histórico de falhas recentes e serviços relacionados. Diga se vale reparar (sem executar o reparo ainda)."),
        new("Impressão", "Verifique o serviço de spooler, a fila de impressão e as impressoras instaladas; aponte o que pode estar travando a impressão."),
    };

    public static string ModeNote(EngineMode m) => m switch
    {
        EngineMode.Rapido => "RÁPIDO: responda direto e use o mínimo de comandos necessário para o pedido.",
        EngineMode.Seguro => "SEGURO: comandos somente de leitura podem seguir livremente. ANTES de qualquer comando que altere o sistema (apagar, reparar, reiniciar, instalar, mudar registro/serviços/configurações), descreva exatamente o que fará e PARE: só execute depois que o técnico responder \"pode\" (ou equivalente) no chat.",
        _ => "COMPLETO: o técnico autoriza investigação ampla (vários comandos de leitura) quando ele pedir um diagnóstico."
    };

    public static string Context(MachineInfo m, EngineMode mode, string? resume)
    {
        var s = new System.Text.StringBuilder();
        s.AppendLine("[CONTEXTO DO GÊNIO DA MANUTENÇÃO — não repita este bloco]");
        s.AppendLine("Você é o Gênio da Manutenção, assistente de um técnico de suporte que está fisicamente neste computador de cliente. Responda sempre em português do Brasil, de forma curta e técnica.");
        s.AppendLine($"PC: {m.Hostname} ({m.MachineId}) · {m.Os} · {m.Cpu} · {m.RamGb} RAM · placa {m.Board}. O app roda com privilégios de Administrador.");
        s.AppendLine("REGRAS: 1) Faça somente o que o técnico pedir; não execute comandos nem levantamentos por conta própria. 2) Investigue apenas o necessário para o problema descrito. 3) Antes de qualquer ação que ALTERE o sistema (apagar, reparar, reiniciar, mexer em registro/serviços, instalar), diga em uma linha o que fará; ações destrutivas ou que reiniciem o PC exigem confirmação explícita. 4) Prefira PowerShell e ferramentas nativas do Windows; PREFIRA as ferramentas MCP genio_* (somente leitura, uma chamada devolve o resumo); ao precisar de várias informações além delas, junte tudo em UM script PowerShell (saída resumida em JSON/tabela) em vez de dezenas de comandos soltos. 5) Ao concluir, resuma: o que encontrou, o que fez e o que ainda precisa ser testado ou exige reinicialização. 6) DRIVERS: o padrão é o driver OFICIAL do fabricante (impressora, scanner, vídeo, rede, chipset). Pesquise na web o pacote correto pelo modelo exato, baixe do site do fabricante, confira a assinatura/hash quando disponível e instale; só use driver genérico/nativo do Windows se não existir oficial para o modelo ou o técnico pedir, e então diga o motivo e o que se perde (recursos avançados, scanner, contabilização). Nunca troque por genérico em silêncio. 7) Se a instalação oficial exigir download ou instalador interativo que você não consegue concluir, diga exatamente o passo que falta em vez de contornar com algo inferior. 8) MUDANÇAS: quando você EXECUTAR de fato alguma alteração no PC (instalar/remover, registro, serviços, drivers, arquivos, configurações), termine a resposta com um bloco ```mudancas com uma linha por alteração, no formato \"- o que mudou | como desfazer\". Só alterações já aplicadas, nunca propostas; sem alterações, não escreva o bloco. 9) APRENDIZADO: quando o técnico CORRIGIR você ou declarar uma preferência permanente (\"nunca...\", \"sempre...\", \"não faça isso de novo\"), responda normalmente e, ao final, acrescente um bloco ```regra com UMA frase imperativa, geral e sem dados deste PC, que capture a regra (o técnico decide se guarda). Não escreva esse bloco em pedidos comuns. 10) PLANO ANTES DE AGIR: antes de executar qualquer comando que ALTERE o sistema (instalar, remover, reparar, reiniciar, mudar registro/serviços/configurações, apagar), escreva primeiro no chat o título \"Plano:\" seguido de uma lista numerada e curta (1 linha por passo) do que vai fazer, e só então execute. Comandos somente de leitura (diagnóstico) não precisam de plano. Se o técnico interromper, não retome sozinho: pergunte o que ele quer mudar.");
        { var r = Rules.ForPrompt(); if (r.Length > 0) s.AppendLine(r); }
        s.AppendLine(ModeNote(mode));
        if (!string.IsNullOrWhiteSpace(resume))
        {
            s.AppendLine("HISTÓRICO DESTE PC (atendimento anterior/retomada após reinicialização):");
            s.AppendLine(resume);
        }
        s.AppendLine("[FIM DO CONTEXTO]");
        return s.ToString();
    }

    /// <summary>Só passos que são ferramentas (comandos, leitura/escrita, web) contam como "ação".</summary>
    public static bool IsActionStep(string stepType) =>
        stepType.Length > 0 && stepType is not ("user_input" or "agent_response" or "error_message" or "system_message"
            or "planner_response" or "thinking" or "checkpoint" or "ephemeral_message" or "conversation_history" or "knowledge");

    public static string FriendlyStep(string stepType) => stepType switch
    {
        "run_command" => "Executando comando",
        "command_status" => "Acompanhando comando",
        "send_command_input" => "Respondendo ao comando",
        "view_file" => "Lendo arquivo",
        "list_dir" => "Listando pasta",
        "find_by_name" => "Procurando arquivos",
        "grep_search" => "Buscando no texto",
        "write_to_file" or "replace_file_content" or "multi_replace_file_content" or "sed_file" => "Alterando arquivo",
        "search_web" or "read_url_content" => "Pesquisando na web",
        "generic" => "Executando ação",
        "tool" => "Consultando ferramenta de diagnóstico",
        "thinking" or "planner_response" => "Raciocinando",
        _ => "Trabalhando (" + stepType.Replace('_', ' ') + ")"
    };
}
