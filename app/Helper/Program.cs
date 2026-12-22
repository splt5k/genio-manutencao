using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Genio.Helper;

public sealed record HelperRequest(string ActionId, int SessionEpoch, string TurnId, string ToolName, string PayloadJson);
public sealed record HelperResponse(bool Ok, string StateAfterJson, string Output, int ExitCode, string? Error);

internal enum ActionClass
{
    Interruptible,
    LocalCritical,
    WindowsDelegated
}

internal static class Program
{
    private const int MaxOutputChars = 256 * 1024;
    private static readonly Regex PipeNameRx = new("^[A-Za-z0-9._-]{1,128}$", RegexOptions.Compiled);
    private static readonly Regex TokenRx = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
    private static readonly Regex ServiceNameRx = new("^[A-Za-z0-9_. -]{1,256}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static readonly Dictionary<string, ActionClass> AllowedTools = new(StringComparer.Ordinal)
    {
        ["genio_servico_alterar"] = ActionClass.LocalCritical,
        ["genio_inicializacao_alterar"] = ActionClass.LocalCritical,
        ["genio_registro_alterar"] = ActionClass.LocalCritical,
        ["genio_arquivo_quarentena"] = ActionClass.LocalCritical,
        ["genio_reparo_windows"] = ActionClass.WindowsDelegated,
        ["genio_comando_livre"] = ActionClass.LocalCritical,
    };

    private static readonly Regex WindowsDelegatedCmdRx = new(
        @"\b(dism|sfc|msiexec|pnputil|wusa|setup\.exe|tiworker)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static ActionClass ResolveEffectiveClass(string toolName, string payloadJson, ActionClass baseClass)
    {
        if (toolName != "genio_comando_livre") return baseClass;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.TryGetProperty("command", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String)
            {
                string cmd = cmdEl.GetString() ?? "";
                if (WindowsDelegatedCmdRx.IsMatch(cmd))
                    return ActionClass.WindowsDelegated;
            }
        }
        catch { }
        return ActionClass.LocalCritical;
    }

    private static readonly HashSet<string> AllowedStartupSubKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
    };

    private static async Task<int> Main(string[] args)
    {
        // Aceita estritamente: --pipe <pipeName> --token <token>
        if (args.Length != 4 || args[0] != "--pipe" || args[2] != "--token")
            return 2;

        string pipeName = args[1];
        string token = args[3];
        if (!PipeNameRx.IsMatch(pipeName) || !TokenRx.IsMatch(token))
            return 2;

        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(10_000).ConfigureAwait(false);

            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

            // Autentica imediatamente enviando o token CSPRNG.
            await writer.WriteLineAsync(token).ConfigureAwait(false);

            string? reqLine = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(reqLine))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, "", "", 3, "Requisição vazia."))).ConfigureAwait(false);
                return 3;
            }

            HelperRequest? req;
            try { req = JsonSerializer.Deserialize<HelperRequest>(reqLine, JsonOpts); }
            catch (JsonException ex)
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, "", "", 2, "JSON inválido: " + ex.Message))).ConfigureAwait(false);
                return 2;
            }

            if (req == null || string.IsNullOrWhiteSpace(req.ToolName))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, "", "", 2, "Requisição incompleta."))).ConfigureAwait(false);
                return 2;
            }

            if (!AllowedTools.TryGetValue(req.ToolName, out ActionClass actionClass))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new HelperResponse(false, "", "", 2, "Ferramenta não permitida no auxiliar elevado: " + req.ToolName))).ConfigureAwait(false);
                return 2;
            }
            actionClass = ResolveEffectiveClass(req.ToolName, req.PayloadJson, actionClass);

            using var job = HelperJob.Create();
            using var controlCts = new CancellationTokenSource();
            int cancelRequested = 0;
            int forceRequested = 0;

            // Monitora comandos CANCEL / FORCE vindos do processo principal.
            var controlTask = Task.Run(async () =>
            {
                try
                {
                    while (!controlCts.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(controlCts.Token).ConfigureAwait(false);
                        if (line == null) break;
                        string cmd = line.Trim().ToUpperInvariant();
                        if (cmd == "CANCEL")
                        {
                            Interlocked.Exchange(ref cancelRequested, 1);
                            if (actionClass == ActionClass.Interruptible)
                                job?.Terminate();
                        }
                        else if (cmd == "FORCE")
                        {
                            Interlocked.Exchange(ref cancelRequested, 1);
                            Interlocked.Exchange(ref forceRequested, 1);
                            // Reparos delegados ao Windows nunca sao mortos a forca.
                            if (actionClass != ActionClass.WindowsDelegated)
                                job?.Terminate();
                        }
                    }
                }
                catch { /* pipe encerrado ou cancelamento local */ }
            });

            HelperResponse resp;
            try
            {
                resp = await DispatchAsync(
                    req,
                    actionClass,
                    job,
                    () => Volatile.Read(ref cancelRequested) == 1,
                    () => Volatile.Read(ref forceRequested) == 1).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                resp = new HelperResponse(false, "", "", 1, ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { controlCts.Cancel(); } catch { }
                try { await Task.WhenAny(controlTask, Task.Delay(250)).ConfigureAwait(false); } catch { }
            }

            await writer.WriteLineAsync(JsonSerializer.Serialize(resp)).ConfigureAwait(false);
            return 0;
        }
        catch
        {
            return 3;
        }
    }

    private static async Task<HelperResponse> DispatchAsync(
        HelperRequest req,
        ActionClass actionClass,
        HelperJob? job,
        Func<bool> isCancelled,
        Func<bool> isForced)
    {
        if (actionClass == ActionClass.Interruptible && isCancelled())
            return new HelperResponse(false, "", "", -1, "Cancelado antes da execução.");

        using var payloadDoc = string.IsNullOrWhiteSpace(req.PayloadJson)
            ? JsonDocument.Parse("{}")
            : JsonDocument.Parse(req.PayloadJson);
        var p = payloadDoc.RootElement;

        return req.ToolName switch
        {
            "genio_servico_alterar" => await HandleServiceAsync(p, job).ConfigureAwait(false),
            "genio_inicializacao_alterar" => HandleStartup(p),
            "genio_registro_alterar" => HandleRegistry(p),
            "genio_arquivo_quarentena" => HandleQuarantine(p),
            "genio_reparo_windows" => await HandleWindowsRepairAsync(p, job, isCancelled).ConfigureAwait(false),
            "genio_comando_livre" => await HandleFreeCommandAsync(p, job, isCancelled, isForced).ConfigureAwait(false),
            _ => new HelperResponse(false, "", "", 2, "Ferramenta não permitida.")
        };
    }

    private static async Task<HelperResponse> HandleServiceAsync(JsonElement p, HelperJob? job)
    {
        string serviceName = GetStr(p, "serviceName", "name", "servico").Trim();
        string operation = GetStr(p, "operation", "action", "acao").Trim().ToLowerInvariant();

        if (!ServiceNameRx.IsMatch(serviceName))
            return new HelperResponse(false, "", "", 2, "Nome de serviço inválido.");

        var output = new StringBuilder();
        int exitCode = 0;

        async Task<bool> RunScAsync(params string[] scArgs)
        {
            var r = await RunProcessAsync("sc.exe", scArgs, job).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(r.Output)) output.AppendLine(r.Output.TrimEnd());
            exitCode = r.ExitCode;
            return r.ExitCode == 0;
        }

        bool ok = operation switch
        {
            "start" => await RunScAsync("start", serviceName).ConfigureAwait(false),
            "stop" => await RunScAsync("stop", serviceName).ConfigureAwait(false),
            "restart" => await RunScAsync("stop", serviceName).ConfigureAwait(false)
                && await WaitAndStartAsync(serviceName, job, output, c => exitCode = c).ConfigureAwait(false),
            "auto" or "enable" => await RunScAsync("config", serviceName, "start=", "auto").ConfigureAwait(false),
            "manual" or "demand" => await RunScAsync("config", serviceName, "start=", "demand").ConfigureAwait(false),
            "disable" or "disabled" => await RunScAsync("config", serviceName, "start=", "disabled").ConfigureAwait(false),
            _ => false
        };

        if (operation is not ("start" or "stop" or "restart" or "auto" or "enable" or "manual" or "demand" or "disable" or "disabled"))
            return new HelperResponse(false, "", "", 2, "Operação de serviço inválida: " + operation);

        var query = await RunProcessAsync("sc.exe", new[] { "query", serviceName }, job).ConfigureAwait(false);
        string stateAfter = JsonSerializer.Serialize(new
        {
            serviceName,
            operation,
            queryExitCode = query.ExitCode,
            queryOutput = query.Output.Trim()
        });

        return new HelperResponse(ok, stateAfter, output.ToString().Trim(), exitCode, ok ? null : "Falha ao alterar serviço.");
    }

    private static async Task<bool> WaitAndStartAsync(string serviceName, HelperJob? job, StringBuilder output, Action<int> setExit)
    {
        await Task.Delay(1200).ConfigureAwait(false);
        var r = await RunProcessAsync("sc.exe", new[] { "start", serviceName }, job).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(r.Output)) output.AppendLine(r.Output.TrimEnd());
        setExit(r.ExitCode);
        return r.ExitCode == 0;
    }

    private static HelperResponse HandleStartup(JsonElement p)
    {
        string hiveName = GetStr(p, "hive").Trim().ToUpperInvariant();
        string subKey = GetStr(p, "subKey", "key").Trim().TrimStart('\\');
        string name = GetStr(p, "name", "valueName").Trim();
        string operation = GetStr(p, "operation", "action", "acao").Trim().ToLowerInvariant();
        string value = GetStr(p, "value", "data");

        if (string.IsNullOrEmpty(hiveName)) hiveName = "HKCU";
        if (string.IsNullOrEmpty(subKey)) subKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        if (!AllowedStartupSubKeys.Contains(subKey))
            return new HelperResponse(false, "", "", 2, "Subchave de inicialização não permitida.");
        if (string.IsNullOrWhiteSpace(name))
            return new HelperResponse(false, "", "", 2, "Nome da entrada de inicialização ausente.");

        using var root = OpenHive(hiveName, allowAll: false);
        if (root == null) return new HelperResponse(false, "", "", 2, "Hive inválida para inicialização.");

        using var key = root.OpenSubKey(subKey, writable: true) ?? root.CreateSubKey(subKey, writable: true);
        if (key == null) return new HelperResponse(false, "", "", 1, "Não foi possível abrir a chave de inicialização.");

        switch (operation)
        {
            case "set":
                key.SetValue(name, value, RegistryValueKind.String);
                break;
            case "delete":
                key.DeleteValue(name, throwOnMissingValue: false);
                break;
            case "enable":
                if (subKey.Contains("StartupApproved", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(name, new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                else if (!string.IsNullOrEmpty(value))
                    key.SetValue(name, value, RegistryValueKind.String);
                break;
            case "disable":
                if (subKey.Contains("StartupApproved", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(name, new byte[] { 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                else
                    key.DeleteValue(name, throwOnMissingValue: false);
                break;
            default:
                return new HelperResponse(false, "", "", 2, "Operação de inicialização inválida: " + operation);
        }

        object? afterVal = key.GetValue(name);
        string stateAfter = JsonSerializer.Serialize(new
        {
            hive = hiveName,
            subKey,
            name,
            exists = afterVal != null,
            value = afterVal?.ToString() ?? ""
        });

        return new HelperResponse(true, stateAfter, "Entrada de inicialização atualizada.", 0, null);
    }

    private static HelperResponse HandleRegistry(JsonElement p)
    {
        string hiveName = GetStr(p, "hive").Trim().ToUpperInvariant();
        string subKey = GetStr(p, "subKey", "key").Trim().TrimStart('\\');
        string name = GetStr(p, "name", "valueName");
        string operation = GetStr(p, "operation", "action", "acao").Trim().ToLowerInvariant();
        string valueKindStr = GetStr(p, "valueKind", "kind", "type").Trim();

        if (string.IsNullOrWhiteSpace(subKey))
            return new HelperResponse(false, "", "", 2, "Subchave de registro ausente.");

        using var root = OpenHive(hiveName, allowAll: true);
        if (root == null) return new HelperResponse(false, "", "", 2, "Hive de registro inválida.");

        if (operation == "delete_key")
        {
            root.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            string afterDelKey = JsonSerializer.Serialize(new { hive = hiveName, subKey, exists = false });
            return new HelperResponse(true, afterDelKey, "Subchave removida.", 0, null);
        }

        using var key = operation == "delete"
            ? root.OpenSubKey(subKey, writable: true)
            : (root.OpenSubKey(subKey, writable: true) ?? root.CreateSubKey(subKey, writable: true));

        if (key == null)
        {
            string missing = JsonSerializer.Serialize(new { hive = hiveName, subKey, name, exists = false });
            return new HelperResponse(operation == "delete", missing, "Subchave não encontrada.", operation == "delete" ? 0 : 1, operation == "delete" ? null : "Subchave não encontrada.");
        }

        switch (operation)
        {
            case "delete":
                key.DeleteValue(name, throwOnMissingValue: false);
                break;
            case "set":
                var kind = string.IsNullOrEmpty(valueKindStr) ? RegistryValueKind.String : valueKindStr.ToLowerInvariant() switch
                {
                    "string" or "reg_sz" => RegistryValueKind.String,
                    "expandstring" or "reg_expand_sz" => RegistryValueKind.ExpandString,
                    "dword" or "reg_dword" => RegistryValueKind.DWord,
                    "qword" or "reg_qword" => RegistryValueKind.QWord,
                    "multistring" or "reg_multi_sz" => RegistryValueKind.MultiString,
                    _ => RegistryValueKind.Unknown
                };
                if (kind == RegistryValueKind.Unknown)
                    return new HelperResponse(false, "", "", 2, "Tipo de valor de registro não suportado: " + valueKindStr);

                object regVal = kind switch
                {
                    RegistryValueKind.DWord => int.Parse(GetRawValue(p)),
                    RegistryValueKind.QWord => long.Parse(GetRawValue(p)),
                    RegistryValueKind.MultiString => p.TryGetProperty("value", out var mv) && mv.ValueKind == JsonValueKind.Array
                        ? mv.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()
                        : new[] { GetRawValue(p) },
                    _ => GetRawValue(p)
                };
                key.SetValue(name, regVal, kind);
                break;
            default:
                return new HelperResponse(false, "", "", 2, "Operação de registro inválida: " + operation);
        }

        object? afterVal = key.GetValue(name);
        string stateAfter = JsonSerializer.Serialize(new
        {
            hive = hiveName,
            subKey,
            name,
            exists = afterVal != null,
            value = afterVal is string[] arr ? string.Join("\n", arr) : afterVal?.ToString() ?? ""
        });
        return new HelperResponse(true, stateAfter, "Registro atualizado.", 0, null);
    }

    private static HelperResponse HandleQuarantine(JsonElement p)
    {
        string operation = GetStr(p, "operation", "action", "acao").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(operation)) operation = "quarantine";

        string sourcePath = GetStr(p, "sourcePath", "path", "arquivo").Trim();
        string destPath = GetStr(p, "destinationPath", "restorePath").Trim();
        string destDir = GetStr(p, "destinationDir", "quarentenaDir").Trim();

        if (string.IsNullOrWhiteSpace(sourcePath) || !Path.IsPathRooted(sourcePath))
            return new HelperResponse(false, "", "", 2, "Caminho de origem inválido.");
        if (!File.Exists(sourcePath))
            return new HelperResponse(false, "", "", 1, "Arquivo de origem não encontrado.");

        string targetFile;
        if (operation == "restore")
        {
            if (string.IsNullOrWhiteSpace(destPath) || !Path.IsPathRooted(destPath))
                return new HelperResponse(false, "", "", 2, "Caminho de restauração inválido.");
            targetFile = Path.GetFullPath(destPath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(destPath) && Path.IsPathRooted(destPath))
            {
                targetFile = Path.GetFullPath(destPath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            }
            else if (!string.IsNullOrWhiteSpace(destDir) && Path.IsPathRooted(destDir))
            {
                string fullDir = Path.GetFullPath(destDir);
                Directory.CreateDirectory(fullDir);
                string fileName = Path.GetFileName(sourcePath);
                targetFile = Path.Combine(fullDir, $"{DateTime.UtcNow:yyyyMMddHHmmss}_{fileName}.quarantine");
            }
            else
            {
                return new HelperResponse(false, "", "", 2, "Destino de quarentena inválido ou ausente.");
            }
        }

        string fullSource = Path.GetFullPath(sourcePath);
        if (fullSource.Equals(targetFile, StringComparison.OrdinalIgnoreCase))
            return new HelperResponse(false, "", "", 2, "Origem e destino são iguais.");

        string sha256;
        using (var fs = File.OpenRead(fullSource))
            sha256 = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();

        File.Move(fullSource, targetFile, overwrite: false);

        string stateAfter = JsonSerializer.Serialize(new
        {
            operation,
            sourcePath = fullSource,
            targetPath = targetFile,
            sha256,
            sourceExists = File.Exists(fullSource),
            targetExists = File.Exists(targetFile)
        });
        return new HelperResponse(true, stateAfter, "Arquivo movido com sucesso.", 0, null);
    }

    private static async Task<HelperResponse> HandleWindowsRepairAsync(JsonElement p, HelperJob? job, Func<bool> isCancelled)
    {
        string repair = GetStr(p, "repair", "action", "acao", "tipo").Trim().ToLowerInvariant();
        string drive = GetStr(p, "drive", "unidade").Trim();

        (string exe, string[] args) spec = repair switch
        {
            "sfc_scannow" => ("sfc.exe", new[] { "/scannow" }),
            "dism_checkhealth" => ("dism.exe", new[] { "/online", "/cleanup-image", "/checkhealth" }),
            "dism_scanhealth" => ("dism.exe", new[] { "/online", "/cleanup-image", "/scanhealth" }),
            "dism_restorehealth" => ("dism.exe", new[] { "/online", "/cleanup-image", "/restorehealth" }),
            "netsh_winsock_reset" => ("netsh.exe", new[] { "winsock", "reset" }),
            "ipconfig_flushdns" => ("ipconfig.exe", new[] { "/flushdns" }),
            "chkdsk_scan" => ("chkdsk.exe", new[] { ValidateDrive(drive), "/scan" }),
            _ => ("", Array.Empty<string>())
        };

        if (string.IsNullOrEmpty(spec.exe))
            return new HelperResponse(false, "", "", 2, "Reparo Windows não permitido: " + repair);

        var r = await RunProcessAsync(spec.exe, spec.args, job).ConfigureAwait(false);
        string stateAfter = JsonSerializer.Serialize(new
        {
            repair,
            exitCode = r.ExitCode,
            cancelRequestedDuringRepair = isCancelled()
        });
        bool ok = r.ExitCode == 0;
        return new HelperResponse(ok, stateAfter, r.Output, r.ExitCode, ok ? null : "Reparo retornou código " + r.ExitCode);
    }

    private static string ValidateDrive(string drive)
    {
        if (drive.Length == 2 && char.IsLetter(drive[0]) && drive[1] == ':')
            return drive.ToUpperInvariant();
        return "C:";
    }

    private static async Task<HelperResponse> HandleFreeCommandAsync(JsonElement p, HelperJob? job, Func<bool> isCancelled, Func<bool> isForced)
    {
        string command = GetStr(p, "command", "comando", "script");
        if (string.IsNullOrWhiteSpace(command))
            return new HelperResponse(false, "", "", 2, "Comando vazio.");

        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        var r = await RunProcessAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded },
            job).ConfigureAwait(false);

        bool cancelled = isCancelled() || isForced();
        string stateAfter = JsonSerializer.Serialize(new { exitCode = r.ExitCode, cancelled });
        bool ok = !cancelled && r.ExitCode == 0;
        string? err = cancelled ? "Comando interrompido." : (ok ? null : "Comando saiu com código " + r.ExitCode);
        return new HelperResponse(ok, stateAfter, r.Output, r.ExitCode, err);
    }

    private static RegistryKey? OpenHive(string hive, bool allowAll) => hive switch
    {
        "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
        "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
        "HKCR" or "HKEY_CLASSES_ROOT" when allowAll => Registry.ClassesRoot,
        "HKU" or "HKEY_USERS" when allowAll => Registry.Users,
        _ => null
    };

    private static string GetStr(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var name in names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                    return prop.Value.GetString() ?? "";
            }
        }
        return "";
    }

    private static string GetRawValue(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals("value", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("data", StringComparison.OrdinalIgnoreCase))
                return prop.Value.ValueKind == JsonValueKind.String ? (prop.Value.GetString() ?? "") : prop.Value.ToString();
        }
        return "";
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, IEnumerable<string> args, HelperJob? job)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
            return (-1, "Não foi possível iniciar " + fileName);

        job?.Assign(proc);

        var sb = new StringBuilder();
        var sbLock = new object();

        void Append(string? line)
        {
            if (line == null) return;
            lock (sbLock)
            {
                if (sb.Length < MaxOutputChars)
                    sb.AppendLine(line);
            }
        }

        Task outTask = ReadLinesAsync(proc.StandardOutput, Append);
        Task errTask = ReadLinesAsync(proc.StandardError, Append);

        await proc.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);

        string text;
        lock (sbLock) text = sb.ToString();
        return (proc.ExitCode, text);
    }

    private static async Task ReadLinesAsync(StreamReader sr, Action<string?> onLine)
    {
        while (true)
        {
            string? line = await sr.ReadLineAsync().ConfigureAwait(false);
            if (line == null) break;
            onLine(line);
        }
    }
}

/// <summary>Job Object próprio do auxiliar elevado (KILL_ON_JOB_CLOSE).</summary>
internal sealed class HelperJob : IDisposable
{
    private IntPtr _h;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinWS, MaxWS;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    public static HelperJob? Create()
    {
        try
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return null;
            var info = new ExtendedLimit();
            info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            int size = Marshal.SizeOf<ExtendedLimit>();
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, p, false);
                if (!SetInformationJobObject(h, 9, p, (uint)size))
                {
                    CloseHandle(h);
                    return null;
                }
            }
            finally { Marshal.FreeHGlobal(p); }
            return new HelperJob { _h = h };
        }
        catch { return null; }
    }

    public bool Assign(Process proc)
    {
        try { return _h != IntPtr.Zero && AssignProcessToJobObject(_h, proc.Handle); }
        catch { return false; }
    }

    public void Terminate()
    {
        if (_h != IntPtr.Zero)
            TerminateJobObject(_h, 1);
    }

    public void Dispose()
    {
        if (_h != IntPtr.Zero)
        {
            CloseHandle(_h);
            _h = IntPtr.Zero;
        }
    }
}
