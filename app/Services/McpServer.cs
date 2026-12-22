using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Genio.Services;

/// <summary>
/// Servidor MCP (stdio, JSON por linha) embutido no próprio exe: <c>GenioManutencao.exe --mcp</c>.
/// Ferramentas SOMENTE LEITURA de diagnóstico; cada uma devolve um resumo compacto numa chamada só,
/// com limite de tokens e paginação de logs completos via <c>genio_ler_log</c>.
/// </summary>
public static partial class McpServer
{
    private const string ReadLogToolName = "genio_ler_log";

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidLogIdRegex();

    private sealed record Tool(string Name, string Description, string Script);

    private static readonly Tool[] Tools =
    {
        new("genio_resumo_sistema", "Resumo do PC: SO, tempo ligado, CPU/RAM em uso, discos (livre/total), reinício pendente.",
            "$o=Get-CimInstance Win32_OperatingSystem;$cpu=(Get-CimInstance Win32_Processor|Measure-Object LoadPercentage -Average).Average;" +
            "[pscustomobject]@{SO=$o.Caption;Build=$o.BuildNumber;Ligado_desde=$o.LastBootUpTime;CPU_pct=$cpu;RAM_livre_GB=[math]::Round($o.FreePhysicalMemory/1MB,1);RAM_total_GB=[math]::Round($o.TotalVisibleMemorySize/1MB,1);" +
            "Reinicio_pendente=(Test-Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\WindowsUpdate\\Auto Update\\RebootRequired')}|ConvertTo-Json;" +
            "Get-PSDrive -PSProvider FileSystem|Where-Object Used -ne $null|Select-Object Name,@{n='Livre_GB';e={[math]::Round($_.Free/1GB,1)}},@{n='Total_GB';e={[math]::Round(($_.Free+$_.Used)/1GB,1)}}|ConvertTo-Json"),
        new("genio_saude_discos", "Saúde dos discos físicos (SMART via Windows): estado, tipo, tamanho e contadores de confiabilidade.",
            "Get-PhysicalDisk|ForEach-Object{$r=$_|Get-StorageReliabilityCounter -ErrorAction SilentlyContinue;[pscustomobject]@{Disco=$_.FriendlyName;Tipo=$_.MediaType;Saude=$_.HealthStatus;GB=[math]::Round($_.Size/1GB);Temp_C=$r.Temperature;Desgaste_pct=$r.Wear;Erros_leitura=$r.ReadErrorsTotal;Horas=$r.PowerOnHours}}|ConvertTo-Json"),
        new("genio_erros_recentes", "Até 25 erros/críticos recentes do Event Log (System e Application) nas últimas 24 h, agrupados por origem.",
            "$d=(Get-Date).AddHours(-24);Get-WinEvent -FilterHashtable @{LogName='System','Application';Level=1,2;StartTime=$d} -MaxEvents 300 -ErrorAction SilentlyContinue|Group-Object ProviderName|Sort-Object Count -Descending|Select-Object -First 25 Count,Name,@{n='Exemplo';e={($_.Group[0].Message -split \"`n\")[0]}}|ConvertTo-Json"),
        new("genio_servicos_falhos", "Serviços configurados como Automático que não estão em execução.",
            "Get-CimInstance Win32_Service -Filter \"StartMode='Auto' AND State<>'Running'\"|Select-Object Name,DisplayName,State,ExitCode|ConvertTo-Json"),
        new("genio_rede", "Adaptadores ativos, IP, gateway, DNS e teste de ping (gateway e 1.1.1.1) e de resolução DNS.",
            "Get-NetIPConfiguration|Where-Object NetAdapter.Status -eq 'Up'|Select-Object InterfaceAlias,@{n='IPv4';e={$_.IPv4Address.IPAddress}},@{n='Gateway';e={$_.IPv4DefaultGateway.NextHop}},@{n='DNS';e={$_.DNSServer.ServerAddresses -join ','}}|ConvertTo-Json;" +
            "$g=(Get-NetRoute -DestinationPrefix '0.0.0.0/0'|Sort-Object RouteMetric|Select-Object -First 1).NextHop;[pscustomobject]@{Ping_gateway=if($g){Test-Connection $g -Count 2 -Quiet}else{$null};Ping_1_1_1_1=Test-Connection 1.1.1.1 -Count 2 -Quiet;DNS_ok=[bool](Resolve-DnsName example.com -ErrorAction SilentlyContinue)}|ConvertTo-Json"),
        new("genio_maiores_consumidores", "Top 10 processos por CPU acumulada e top 10 por memória.",
            "$p=Get-Process;[pscustomobject]@{Por_memoria=@($p|Sort-Object WorkingSet64 -Descending|Select-Object -First 10 Name,Id,@{n='MB';e={[int]($_.WorkingSet64/1MB)}});Por_cpu=@($p|Sort-Object CPU -Descending|Select-Object -First 10 Name,Id,@{n='CPU_s';e={[int]$_.CPU}})}|ConvertTo-Json -Depth 4"),
        new("genio_windows_update", "Hotfixes mais recentes instalados e estado dos serviços wuauserv/bits.",
            "Get-HotFix|Sort-Object InstalledOn -Descending|Select-Object -First 10 HotFixID,Description,InstalledOn|ConvertTo-Json;Get-Service wuauserv,bits|Select-Object Name,Status,StartType|ConvertTo-Json"),
    };

    public static int Run()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        string? line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? req;
            try { req = JsonNode.Parse(line); } catch { continue; }
            if (req is null) continue;
            var id = req["id"]?.DeepClone();
            string method = req["method"]?.GetValue<string>() ?? "";
            if (id is null) continue;   // notificações (ex.: notifications/initialized) não têm resposta
            JsonNode result;
            try
            {
                result = method switch
                {
                    "initialize" => new JsonObject
                    {
                        ["protocolVersion"] = req["params"]?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "genio-diagnostico", ["version"] = AppInfo.Version },
                    },
                    "tools/list" => BuildToolsList(),
                    "tools/call" => Call(
                        req["params"]?["name"]?.GetValue<string>() ?? "",
                        req["params"]?["arguments"] as JsonObject),
                    "ping" => new JsonObject(),
                    _ => throw new InvalidOperationException("método não suportado: " + method),
                };
                stdout.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString());
            }
            catch (Exception ex)
            {
                stdout.WriteLine(new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = -32601, ["message"] = ex.Message },
                }.ToJsonString());
            }
        }
        return 0;
    }

    private static JsonObject BuildToolsList()
    {
        var arr = new JsonArray();
        foreach (var t in Tools)
        {
            arr.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description + " (somente leitura)",
                ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            });
        }

        arr.Add(new JsonObject
        {
            ["name"] = ReadLogToolName,
            ["description"] = "Lê fatia paginada de um log completo salvo por ferramentas anteriores. (somente leitura)",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["logId"] = new JsonObject { ["type"] = "string" },
                    ["offset"] = new JsonObject { ["type"] = "integer" },
                    ["limit"] = new JsonObject { ["type"] = "integer" },
                },
                ["required"] = new JsonArray("logId"),
            },
        });

        return new JsonObject { ["tools"] = arr };
    }

    private static JsonNode Call(string name, JsonObject? arguments)
    {
        if (string.Equals(name, ReadLogToolName, StringComparison.Ordinal))
        {
            var (logOk, logText) = ReadLogSlice(arguments);
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = logText }),
                ["isError"] = !logOk,
            };
        }

        var tool = Tools.FirstOrDefault(t => t.Name == name) ?? throw new InvalidOperationException("ferramenta desconhecida: " + name);
        var (ok, text) = RunPs(tool.Script, tool.Name);
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = !ok,
        };
    }

    private static (bool ok, string text) ReadLogSlice(JsonObject? arguments)
    {
        string logId = arguments?["logId"]?.GetValue<string>()?.Trim() ?? "";
        if (!ValidLogIdRegex().IsMatch(logId))
            return (false, "logId inválido: use apenas letras, números, '_' ou '-' (sem caminhos).");

        int offset = 0;
        int limit = 100;
        try { if (arguments?["offset"] != null) offset = Math.Max(0, arguments["offset"]!.GetValue<int>()); } catch { offset = 0; }
        try { if (arguments?["limit"] != null) limit = Math.Clamp(arguments["limit"]!.GetValue<int>(), 1, 500); } catch { limit = 100; }

        try
        {
            string logsRoot = Path.GetFullPath(Paths.Logs);
            if (!Directory.Exists(logsRoot))
                return (false, "diretório de logs não encontrado.");

            string targetName = logId + ".log";
            string? found = Directory.EnumerateFiles(logsRoot, targetName, SearchOption.AllDirectories).FirstOrDefault();
            if (found == null)
                return (false, $"log '{logId}' não encontrado.");

            string fullFound = Path.GetFullPath(found);
            string rootPrefix = logsRoot.EndsWith(Path.DirectorySeparatorChar) ? logsRoot : logsRoot + Path.DirectorySeparatorChar;
            if (!fullFound.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return (false, "acesso negado: caminho fora da pasta de logs.");

            string[] allLines = File.ReadAllLines(fullFound, Encoding.UTF8);
            int total = allLines.Length;
            if (offset >= total)
                return (true, $"(fim do log: offset {offset} >= total de {total} linhas)");

            var slice = allLines.Skip(offset).Take(limit).ToList();
            string header = $"[logId={logId} linhas {offset}..{offset + slice.Count - 1} de {total}]\n";
            string body = PrivacySanitizer.Sanitize(string.Join("\n", slice));
            int maxBody = Math.Max(200, ToolOutputFilter.MaxToolChars - header.Length);
            if (body.Length > maxBody)
                body = body[..maxBody] + "\n... [fatia cortada no limite de 1500 tokens]";

            return (true, header + body);
        }
        catch (Exception ex)
        {
            return (false, "erro ao ler log: " + ex.Message);
        }
    }

    private static (bool ok, string text) RunPs(string script, string toolName)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy"); psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding=[Text.Encoding]::UTF8;$ErrorActionPreference='SilentlyContinue';" + script)));
        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        var outTask = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(60000)) { try { p.Kill(true); } catch { } return (false, "tempo esgotado (60 s)"); }
        string o = outTask.Result.Trim();
        if (o.Length == 0) return (true, "(sem resultados)");

        var filtered = ToolOutputFilter.Filter(o, toolName);
        return (true, PrivacySanitizer.Sanitize(filtered.FilteredText));
    }
}
