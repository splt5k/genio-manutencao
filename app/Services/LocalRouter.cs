using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Genio.Services;

public enum RouteTarget { LocalAnswer, SendToAi }

public sealed record RouteDecision(
    RouteTarget Target,
    string? ShortcutId,
    string? LocalResponseMarkdown,
    string? LocalDetails,
    string? AttachedReading,
    string Reason,
    bool OfferAnalyzeWithAi = true);

/// <summary>
/// Roteador local conservador: responde imediatamente apenas os 4 atalhos e consultas
/// diretas e fechadas sem sintomas, negacoes, duvidas compostas ou anexos.
/// </summary>
public static partial class LocalRouter
{
    public static readonly (string Id, string Title, string Subtitle)[] Shortcuts =
    {
        ("pc_lento", "PC lento", "CPU, RAM e maiores consumidores agora"),
        ("limpar_espaco", "Limpar espaço", "Espaço livre por unidade e recomendações"),
        ("internet_ruim", "Internet ruim", "Rede, conectividade e adaptadores ativos"),
        ("verificacao_completa", "Verificação completa", "Saúde geral, discos, erros e serviços"),
    };

    // Negacoes e contrastes invalidam resposta local direta
    [GeneratedRegex(@"\b(?:não|nao|mas|porém|porem|embora|apesar|exceto|menos|sem)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NegationRegex();

    // Sintomas, causas e pedidos de acao sempre vao para a IA
    [GeneratedRegex(@"\b(?:travando|trava|lento|lentidão|lentidao|erro|falha|falhando|tela\s+azul|bsod|congelando|reiniciando|desligando|por\s+que|porque|como|resolver|corrigir|consertar|reparar|desativar|apagar|remover|instalar|atualizar|formatar|otimizar|driver|vírus|virus|malware|crash|problema|estranho|barulho|aquecendo|esquentando|quente\s+demais)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SymptomOrActionRegex();

    // Conectores compostos
    [GeneratedRegex(@"\b(?:e\s+também|e\s+tambem|e\s+depois|além\s+disso|alem\s+disso)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompoundConnectorRegex();

    // Dois temas distintos unidos por " e "
    [GeneratedRegex(@"\b(?:ram|memória|memoria|disco|hd|ssd|espaço|espaco|armazenamento|cpu|processador|temperatura|temp|graus|rede|internet|placa|windows|specs|gpu)\b.{0,40}\s+e\s+.{0,40}\b(?:ram|memória|memoria|disco|hd|ssd|espaço|espaco|armazenamento|cpu|processador|temperatura|temp|graus|rede|internet|placa|windows|specs|gpu)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompoundTopicPairRegex();

    // Consultas diretas e fechadas
    [GeneratedRegex(@"\b(?:espaço|espaco|hd|ssd|disco\s+livre|quanto\s+espaço|quanto\s+espaco|quanto\s+tem\s+de\s+espaço|quanto\s+tem\s+de\s+espaco|armazenamento|disco|discos)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiskQueryRegex();

    [GeneratedRegex(@"\b(?:ram|memória|memoria|quanto\s+de\s+ram|uso\s+de\s+memória|uso\s+de\s+memoria)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RamQueryRegex();

    [GeneratedRegex(@"\b(?:temperatura|temperaturas|graus|temp)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TempQueryRegex();

    [GeneratedRegex(@"\b(?:especificações|especificacoes|configuração|configuracao|hardware|qual\s+processador|qual\s+cpu|qual\s+placa|qual\s+windows|specs|ficha\s+técnica|ficha\s+tecnica)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecsQueryRegex();

    public static RouteDecision Route(
        string input,
        bool hasAttachments,
        string? shortcutId,
        MachineInfo? machine,
        Snapshot? snap,
        HealthReport? health)
    {
        // 1. Atalhos oficiais sempre geram leitura local imediata com oferta de analisar com IA
        if (!string.IsNullOrWhiteSpace(shortcutId))
        {
            string id = shortcutId.Trim().ToLowerInvariant();
            if (Shortcuts.Any(s => s.Id == id))
                return BuildShortcutDecision(id, machine, snap, health);
        }

        // 2. Anexos exigem IA
        if (hasAttachments)
            return new RouteDecision(RouteTarget.SendToAi, null, null, null, BuildBriefReading(snap, health), "anexos enviados para análise");

        string trimmed = (input ?? "").Trim();
        if (trimmed.Length == 0)
            return new RouteDecision(RouteTarget.SendToAi, null, null, null, null, "entrada vazia");

        // 3. Desqualificadores: qualquer duvida, negacao, sintoma ou pedido composto vai para a IA
        if (NegationRegex().IsMatch(trimmed))
            return SendToAi(trimmed, snap, health, "negacao ou contraste detectado");

        if (SymptomOrActionRegex().IsMatch(trimmed))
            return SendToAi(trimmed, snap, health, "sintoma, causa ou pedido de acao detectado");

        if (trimmed.Contains(';') || trimmed.Count(c => c == '?') >= 2 || CompoundConnectorRegex().IsMatch(trimmed) || CompoundTopicPairRegex().IsMatch(trimmed))
            return SendToAi(trimmed, snap, health, "pedido composto detectado");

        // 4. Consultas fechadas e diretas
        if (DiskQueryRegex().IsMatch(trimmed))
            return BuildDiskAnswer(snap);

        if (RamQueryRegex().IsMatch(trimmed))
            return BuildRamAnswer(snap, machine);

        if (TempQueryRegex().IsMatch(trimmed))
            return BuildTempAnswer(snap);

        if (SpecsQueryRegex().IsMatch(trimmed))
            return BuildSpecsAnswer(machine, snap);

        // 5. Padrao seguro: enviar para a IA com leitura concisa anexada
        return SendToAi(trimmed, snap, health, "consulta aberta encaminhada para IA");
    }

    private static RouteDecision SendToAi(string input, Snapshot? snap, HealthReport? health, string reason)
    {
        string? reading = BuildRelevantReading(input, snap, health);
        return new RouteDecision(RouteTarget.SendToAi, null, null, null, reading, reason);
    }

    private static RouteDecision BuildShortcutDecision(string id, MachineInfo? machine, Snapshot? snap, HealthReport? health)
    {
        return id switch
        {
            "pc_lento" => BuildPcLentoShortcut(snap, health),
            "limpar_espaco" => BuildLimparEspacoShortcut(snap),
            "internet_ruim" => BuildInternetRuimShortcut(snap),
            "verificacao_completa" => BuildVerificacaoCompletaShortcut(machine, snap, health),
            _ => new RouteDecision(RouteTarget.SendToAi, null, null, null, null, "atalho desconhecido"),
        };
    }

    private static RouteDecision BuildPcLentoShortcut(Snapshot? snap, HealthReport? health)
    {
        if (snap == null)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, "pc_lento",
                "**Diagnóstico:** Telemetria em tempo real indisponível no momento.\n**Causa:** A coleta de CPU/RAM ainda não concluiu o primeiro ciclo.\n**Ação:** Aguarde alguns segundos e repita o atalho ou clique em Analisar com IA.",
                null, null, "atalho local pc_lento");
        }

        var topMem = snap.Procs.OrderByDescending(p => p.MemMb).Take(3).ToList();
        var topCpu = snap.Procs.OrderByDescending(p => p.CpuPct).Take(3).ToList();
        string cpuTxt = FormatNum(snap.Cpu, "0");
        string ramPctTxt = FormatNum(snap.MemPct, "0");
        string ramUsedTxt = FormatNum(snap.MemUsedGb, "0.0");
        string ramTotTxt = FormatNum(snap.MemTotalGb, "0.0");

        string causa = snap.Cpu >= 80 || snap.MemPct >= 85
            ? "Carga elevada de processamento ou memória em uso."
            : "Uso atual dentro da faixa normal; pode haver picos pontuais ou lentidão de disco/inicialização.";

        var details = new StringBuilder();
        details.AppendLine($"Uptime: {FormatUptime(snap.Uptime)}");
        if (topCpu.Count > 0)
            details.AppendLine("Top CPU: " + string.Join(", ", topCpu.Select(p => $"{p.Name} ({FormatNum(p.CpuPct, "0.0")}%)")));
        if (topMem.Count > 0)
            details.AppendLine("Top RAM: " + string.Join(", ", topMem.Select(p => $"{p.Name} ({FormatNum(p.MemMb, "0")} MB)")));
        if (health != null && health.ErrorCount24h > 0)
            details.AppendLine($"Erros (24h): {health.ErrorCount24h}");

        string md = $"**Diagnóstico:** CPU em {cpuTxt}% e RAM em {ramPctTxt}% ({ramUsedTxt}/{ramTotTxt} GB).\n" +
                    $"**Causa:** {causa}\n" +
                    $"**Ação:** Feche os maiores consumidores listados abaixo se não estiver usando, ou peça análise completa à IA.";

        return new RouteDecision(RouteTarget.LocalAnswer, "pc_lento", md, details.ToString().Trim(), BuildBriefReading(snap, health), "atalho local pc_lento");
    }

    private static RouteDecision BuildLimparEspacoShortcut(Snapshot? snap)
    {
        if (snap == null || snap.Disks.Count == 0)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, "limpar_espaco",
                "**Diagnóstico:** Leituras de unidades ainda indisponíveis.\n**Causa:** A verificação de discos não retornou dados.\n**Ação:** Aguarde a coleta inicial ou clique em Analisar com IA.",
                null, null, "atalho local limpar_espaco");
        }

        var tight = snap.Disks.Where(d => d.UsedPct >= 85 || d.FreeGb < 20).ToList();
        string diag = tight.Count > 0
            ? $"Unidade(s) com pouco espaço: {string.Join(", ", tight.Select(d => $"{d.Name} ({FormatNum(d.FreeGb, "0.0")} GB livres)"))}."
            : $"Espaço livre adequado nas {snap.Disks.Count} unidade(s) verificada(s).";

        string causa = tight.Count > 0
            ? "Alta ocupação (acima de 85% ou menos de 20 GB livres)."
            : "Nenhuma unidade atingiu faixa crítica de ocupação.";

        var details = new StringBuilder();
        foreach (var d in snap.Disks)
            details.AppendLine($"{d.Name} ({(string.IsNullOrEmpty(d.Label) ? "Local" : d.Label)}): {FormatNum(d.FreeGb, "0.0")} GB livres de {FormatNum(d.TotalGb, "0.0")} GB ({FormatNum(d.UsedPct, "0")}% usado)");

        string md = $"**Diagnóstico:** {diag}\n" +
                    $"**Causa:** {causa}\n" +
                    $"**Ação:** Use a limpeza de temporários do Windows ou peça à IA para localizar pastas pesadas.";

        return new RouteDecision(RouteTarget.LocalAnswer, "limpar_espaco", md, details.ToString().Trim(), null, "atalho local limpar_espaco");
    }

    private static RouteDecision BuildInternetRuimShortcut(Snapshot? snap)
    {
        var details = new StringBuilder();
        string down = snap != null ? FormatNum(snap.NetDownKBs, "0.0") : "?";
        string up = snap != null ? FormatNum(snap.NetUpKBs, "0.0") : "?";
        details.AppendLine($"Tráfego atual: down {down} KB/s | up {up} KB/s");

        string? gateway = null;
        string nicDesc = "nenhum adaptador ativo";
        long linkMbps = 0;
        try
        {
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0 ? 1 : 0)
                .ThenByDescending(n => n.Speed)
                .FirstOrDefault();
            if (nic != null)
            {
                nicDesc = nic.Name;
                linkMbps = nic.Speed > 0 ? nic.Speed / 1_000_000 : 0;
                gateway = nic.GetIPProperties().GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString();
                details.AppendLine($"Adaptador: {nic.Name} ({nic.NetworkInterfaceType}{(linkMbps > 0 ? $", {linkMbps} Mbps" : "")})");
                if (gateway != null) details.AppendLine($"Gateway: {gateway}");
            }
        }
        catch { }

        static (int ok, int total, long avgMs) PingHost(string host)
        {
            int ok = 0, total = 2; long sum = 0;
            try
            {
                using var p = new System.Net.NetworkInformation.Ping();
                for (int i = 0; i < total; i++)
                {
                    var r = p.Send(host, 600);
                    if (r.Status == System.Net.NetworkInformation.IPStatus.Success) { ok++; sum += r.RoundtripTime; }
                }
            }
            catch { }
            return (ok, total, ok > 0 ? sum / ok : -1);
        }

        var gwPing = gateway != null ? PingHost(gateway) : (ok: 0, total: 0, avgMs: -1L);
        var extPing = PingHost("1.1.1.1");
        bool dnsOk = false;
        long dnsMs = -1;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ips = System.Net.Dns.GetHostAddresses("www.google.com");
            sw.Stop();
            dnsOk = ips.Length > 0;
            dnsMs = sw.ElapsedMilliseconds;
        }
        catch { }

        if (gwPing.total > 0) details.AppendLine($"Ping gateway ({gateway}): {gwPing.ok}/{gwPing.total}" + (gwPing.avgMs >= 0 ? $" ({gwPing.avgMs} ms)" : " (sem resposta)"));
        details.AppendLine($"Ping internet (1.1.1.1): {extPing.ok}/{extPing.total}" + (extPing.avgMs >= 0 ? $" ({extPing.avgMs} ms)" : " (sem resposta)"));
        details.AppendLine("DNS (www.google.com): " + (dnsOk ? $"OK ({dnsMs} ms)" : "FALHOU"));

        string diag;
        string causa;
        string acao;

        if (gateway == null)
        {
            diag = "Nenhum adaptador de rede com gateway ativo encontrado.";
            causa = "Cabo desconectado, Wi-Fi desligado ou adaptador sem IP do roteador.";
            acao = "Verifique a conexão física/Wi-Fi e o driver do adaptador, ou clique em Analisar com IA.";
        }
        else if (gwPing.ok == 0)
        {
            diag = $"Sem resposta do roteador ({gateway}) e tráfego em {down}/{up} KB/s.";
            causa = "Falha na rede local (cabo, Wi-Fi ou roteador travado).";
            acao = "Reinicie o roteador/Wi-Fi ou reconecte o cabo de rede; se persistir, clique em Analisar com IA.";
        }
        else if (extPing.ok == 0)
        {
            diag = $"Roteador responde ({gwPing.avgMs} ms), mas a internet (1.1.1.1) não respondeu.";
            causa = "Queda no provedor, modem sem sinal ou bloqueio de firewall.";
            acao = "Verifique o modem/provedor e teste outro aparelho na mesma rede, ou clique em Analisar com IA.";
        }
        else if (!dnsOk)
        {
            diag = $"Internet responde ({extPing.avgMs} ms em 1.1.1.1), mas a resolução DNS falhou.";
            causa = "Servidor DNS do roteador/provedor indisponível ou mal configurado.";
            acao = "Troque o DNS para 1.1.1.1 / 8.8.8.8 ou clique em Analisar com IA para limpar o cache DNS.";
        }
        else if (extPing.avgMs >= 120 || extPing.ok < extPing.total || gwPing.avgMs >= 40)
        {
            diag = $"Conexão instável em {nicDesc}: gateway {gwPing.avgMs} ms, internet {extPing.avgMs} ms ({extPing.ok}/{extPing.total}), DNS {dnsMs} ms.";
            causa = gwPing.avgMs >= 40
                ? "Oscilação local entre este PC e o roteador (sinal Wi-Fi fraco ou congestionamento)."
                : "Latência ou perda de pacotes após o roteador (rede externa/provedor).";
            acao = "Teste no cabo de rede e pause downloads pesados; clique em Analisar com IA para diagnóstico avançado.";
        }
        else
        {
            diag = $"Rede saudável em {nicDesc}{(linkMbps > 0 ? $" ({linkMbps} Mbps)" : "")}: gateway {gwPing.avgMs} ms, internet {extPing.avgMs} ms, DNS {dnsMs} ms.";
            causa = "Sem perda de pacotes nem latência alta nos testes rápidos.";
            acao = "Se um site ou app específico estiver lento, clique em Analisar com IA para investigar proxy, firewall ou driver.";
        }

        string md = $"**Diagnóstico:** {diag}\n**Causa:** {causa}\n**Ação:** {acao}";
        string brief = details.ToString().Trim();
        return new RouteDecision(RouteTarget.LocalAnswer, "internet_ruim", md, brief, brief, "atalho local internet_ruim com teste real");
    }

    private static RouteDecision BuildVerificacaoCompletaShortcut(MachineInfo? machine, Snapshot? snap, HealthReport? health)
    {
        if (snap == null && health == null)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, "verificacao_completa",
                "**Diagnóstico:** Varredura de saúde ainda em andamento.\n**Causa:** Coleta inicial não foi concluída.\n**Ação:** Aguarde alguns segundos e tente novamente ou clique em Analisar com IA.",
                null, null, "atalho local verificacao_completa");
        }

        int alertsBad = health?.Alerts.Count(a => a.Severity == Sev.Bad) ?? 0;
        int alertsWarn = health?.Alerts.Count(a => a.Severity == Sev.Warn) ?? 0;
        int err24 = health?.ErrorCount24h ?? 0;
        int failedSvc = health?.FailedServices.Count ?? 0;
        bool reboot = health?.PendingReboot ?? false;

        var parts = new List<string>();
        if (snap != null) parts.Add($"CPU {FormatNum(snap.Cpu, "0")}%, RAM {FormatNum(snap.MemPct, "0")}%");
        if (health != null)
        {
            parts.Add($"{err24} erro(s) em 24h");
            parts.Add($"{failedSvc} serviço(s) parado(s)");
            if (!string.IsNullOrWhiteSpace(health.DiskHealth)) parts.Add($"disco: {health.DiskHealth}");
            if (reboot) parts.Add("reinício pendente");
        }

        string causa = alertsBad > 0
            ? $"Há {alertsBad} alerta(s) crítico(s) e {alertsWarn} aviso(s) ativos."
            : alertsWarn > 0
                ? $"Há {alertsWarn} aviso(s) para revisar, sem alertas críticos."
                : "Indicadores principais sem anomalias graves.";

        var details = new StringBuilder();
        if (machine != null) details.AppendLine($"PC: {machine.Hostname} | {machine.Os}");
        if (health != null)
        {
            foreach (var a in health.Alerts.Take(6))
                details.AppendLine($"[{a.Severity}] {a.Title}: {a.Detail}");
            if (health.FailedServices.Count > 0)
                details.AppendLine("Serviços parados: " + string.Join(", ", health.FailedServices.Take(5)));
        }

        string md = $"**Diagnóstico:** {string.Join(" | ", parts)}.\n" +
                    $"**Causa:** {causa}\n" +
                    $"**Ação:** {(reboot ? "Reinicie o Windows para concluir atualizações pendentes e " : "")}clique em Analisar com IA se quiser investigar alertas e logs em detalhe.";

        return new RouteDecision(RouteTarget.LocalAnswer, "verificacao_completa", md, details.ToString().Trim(), BuildBriefReading(snap, health), "atalho local verificacao_completa");
    }

    private static RouteDecision BuildDiskAnswer(Snapshot? snap)
    {
        if (snap == null || snap.Disks.Count == 0)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, null,
                "**Diagnóstico:** Leituras de disco ainda indisponíveis.\n**Causa:** Coleta inicial em andamento.\n**Ação:** Aguarde alguns segundos e consulte novamente.",
                null, null, "consulta direta de disco");
        }

        var sb = new StringBuilder();
        sb.AppendLine("| Unidade | Livre | Total | Uso |");
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var d in snap.Disks)
            sb.AppendLine($"| {d.Name} | {FormatNum(d.FreeGb, "0.0")} GB | {FormatNum(d.TotalGb, "0.0")} GB | {FormatNum(d.UsedPct, "0")}% |");

        return new RouteDecision(RouteTarget.LocalAnswer, null, sb.ToString().Trim(), null, null, "consulta direta de espaco em disco");
    }

    private static RouteDecision BuildRamAnswer(Snapshot? snap, MachineInfo? machine)
    {
        if (snap == null)
        {
            string totalOnly = !string.IsNullOrWhiteSpace(machine?.RamGb) ? machine.RamGb : "indisponível";
            return new RouteDecision(
                RouteTarget.LocalAnswer, null,
                $"RAM instalada: {totalOnly} (uso em tempo real ainda indisponível).",
                null, null, "consulta direta de ram");
        }

        string md = $"RAM em uso: **{FormatNum(snap.MemUsedGb, "0.0")} GB de {FormatNum(snap.MemTotalGb, "0.0")} GB** ({FormatNum(snap.MemPct, "0")}%).";
        return new RouteDecision(RouteTarget.LocalAnswer, null, md, null, null, "consulta direta de ram");
    }

    private static RouteDecision BuildTempAnswer(Snapshot? snap)
    {
        if (snap == null)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, null,
                "Sensores de temperatura ainda indisponíveis (coleta inicial em andamento).",
                null, null, "consulta direta de temperatura");
        }

        var lines = new List<string>();
        foreach (var t in snap.Temps)
            lines.Add($"- {t.Group} ({t.Name}): **{FormatNum(t.Value, "0.0")} C**");

        if (snap.CpuTempUnavailable)
            lines.Add("- CPU: driver PawnIO ausente ou requer permissão de administrador.");
        if (snap.BoardTempUnavailable)
            lines.Add("- Placa-mãe: driver PawnIO ausente ou requer permissão de administrador.");

        if (lines.Count == 0)
            return new RouteDecision(
                RouteTarget.LocalAnswer, null,
                snap.SensorsOpened
                    ? "Nenhuma temperatura disponível (CPU/placa-mãe: driver PawnIO ausente)."
                    : "Leitor de temperatura indisponível (requer permissão de administrador ou driver PawnIO ausente).",
                null, null, "consulta direta de temperatura");

        return new RouteDecision(RouteTarget.LocalAnswer, null, string.Join("\n", lines), null, null, "consulta direta de temperatura");
    }

    private static RouteDecision BuildSpecsAnswer(MachineInfo? m, Snapshot? snap)
    {
        if (m == null)
        {
            return new RouteDecision(
                RouteTarget.LocalAnswer, null,
                "Ficha técnica da máquina ainda indisponível.",
                null, null, "consulta direta de especificacoes");
        }

        var lines = new List<string>
        {
            $"- **PC:** {m.Hostname}",
            $"- **Sistema:** {m.Os}",
            $"- **CPU:** {(!string.IsNullOrWhiteSpace(m.CpuLine) ? m.CpuLine : m.Cpu)}",
            $"- **RAM:** {(!string.IsNullOrWhiteSpace(m.RamLine) ? m.RamLine : m.RamGb)}",
        };
        if (!string.IsNullOrWhiteSpace(m.BoardLine) || !string.IsNullOrWhiteSpace(m.Board))
            lines.Add($"- **Placa-mãe:** {(!string.IsNullOrWhiteSpace(m.BoardLine) ? m.BoardLine : m.Board)}");
        if (m.Gpus.Count > 0)
            lines.Add($"- **GPU:** {string.Join(", ", m.Gpus)}");
        if (snap != null && snap.Disks.Count > 0)
            lines.Add($"- **Discos:** {string.Join(", ", snap.Disks.Select(d => $"{d.Name} {FormatNum(d.TotalGb, "0")} GB"))}");

        return new RouteDecision(RouteTarget.LocalAnswer, null, string.Join("\n", lines), null, null, "consulta direta de especificacoes");
    }

    private static string? BuildRelevantReading(string input, Snapshot? snap, HealthReport? health)
    {
        if (snap == null && health == null) return null;
        string lower = input.ToLowerInvariant();
        var parts = new List<string>();

        if (snap != null)
        {
            parts.Add($"CPU {FormatNum(snap.Cpu, "0")}%, RAM {FormatNum(snap.MemUsedGb, "0.0")}/{FormatNum(snap.MemTotalGb, "0.0")} GB ({FormatNum(snap.MemPct, "0")}%)");
            if (lower.Contains("disco") || lower.Contains("espa") || lower.Contains("hd") || lower.Contains("ssd"))
                parts.Add("Discos: " + string.Join(", ", snap.Disks.Select(d => $"{d.Name} {FormatNum(d.FreeGb, "0.0")}/{FormatNum(d.TotalGb, "0.0")} GB livre")));
            if (lower.Contains("rede") || lower.Contains("internet") || lower.Contains("wifi"))
                parts.Add($"Rede: down {FormatNum(snap.NetDownKBs, "0.0")} KB/s, up {FormatNum(snap.NetUpKBs, "0.0")} KB/s");
            if (lower.Contains("temp") || lower.Contains("quent") || lower.Contains("aquec"))
                parts.Add(snap.Temps.Count > 0
                    ? "Temps: " + string.Join(", ", snap.Temps.Take(4).Select(t => $"{t.Group} {FormatNum(t.Value, "0")}C"))
                    : "Temps: CPU indisponível");
        }

        if (health != null)
        {
            if (health.ErrorCount24h > 0) parts.Add($"Erros 24h: {health.ErrorCount24h}");
            if (health.FailedServices.Count > 0) parts.Add($"Serviços parados: {health.FailedServices.Count}");
            if (health.PendingReboot) parts.Add("Reinício pendente");
        }

        return parts.Count > 0 ? string.Join(" | ", parts) : null;
    }

    private static string? BuildBriefReading(Snapshot? snap, HealthReport? health)
    {
        if (snap == null && health == null) return null;
        var parts = new List<string>();
        if (snap != null)
            parts.Add($"CPU {FormatNum(snap.Cpu, "0")}%, RAM {FormatNum(snap.MemPct, "0")}%");
        if (health != null && health.ErrorCount24h > 0)
            parts.Add($"Erros 24h: {health.ErrorCount24h}");
        return parts.Count > 0 ? string.Join(" | ", parts) : null;
    }

    private static string FormatNum(double v, string fmt) =>
        v.ToString(fmt, CultureInfo.InvariantCulture).Replace('.', ',');

    private static string FormatUptime(TimeSpan ts)
    {
        if (ts.TotalDays >= 1) return $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}min";
        if (ts.TotalHours >= 1) return $"{ts.Hours}h {ts.Minutes}min";
        return $"{ts.Minutes}min";
    }
}
