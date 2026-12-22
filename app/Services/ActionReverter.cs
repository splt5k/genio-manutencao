using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Genio.Services;

public sealed record ServiceState(string Name, string StartType, string State);
public sealed record StartupState(string Scope, string Name, string Command, bool Enabled);
public sealed record RegistryState(string Hive, string SubKey, string ValueName, string ValueKind, string ValueHex, bool Exists, string BasicAclSddl = "");
public sealed record QuarantineState(string QuarantineId, string OriginalPath, bool Exists, string QuarantineHash, long QuarantineSize);

public interface ISystemStateAdapter
{
    ServiceState? ReadService(string name);
    bool ApplyService(ServiceState state);
    StartupState? ReadStartup(string scope, string name);
    bool ApplyStartup(StartupState state);
    RegistryState? ReadRegistry(string hive, string subKey, string valueName);
    bool ApplyRegistry(RegistryState state);
    QuarantineState? ReadQuarantine(string quarantineId, string originalPath);
    bool RestoreQuarantine(string quarantineId, string expectedMachineId, string originalPath);
}

public sealed record RevertBatchResult(
    bool AllSucceeded,
    List<string> RevertedActionIds,
    string? StoppedAtActionId,
    string? StopReason);

/// <summary>
/// Adaptador real de estado do Windows para servicos, inicializacao, registro e quarentena.
/// </summary>
public sealed class WindowsSystemStateAdapter : ISystemStateAdapter
{
    private const string RunSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly QuarantineManager _quarantine;

    public WindowsSystemStateAdapter(QuarantineManager? quarantine = null)
    {
        _quarantine = quarantine ?? new QuarantineManager();
    }

    #region Services (Win32 SCM, independente de idioma)
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_CONFIG = 0x0001;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_NO_CHANGE = 0xFFFFFFFF;
    private const int SC_STATUS_PROCESS_INFO = 0;
    private const int SERVICE_CONFIG_DELAYED_AUTO_START_INFO = 3;

    private const uint SERVICE_BOOT_START = 0;
    private const uint SERVICE_SYSTEM_START = 1;
    private const uint SERVICE_AUTO_START = 2;
    private const uint SERVICE_DEMAND_START = 3;
    private const uint SERVICE_DISABLED = 4;

    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;
    private const uint SERVICE_PAUSED = 7;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryServiceConfigW(IntPtr service, IntPtr serviceConfig, uint bufSize, out uint bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceConfig2W(IntPtr service, int infoLevel, IntPtr buffer, uint bufSize, out uint bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, IntPtr buffer, uint bufSize, out uint bytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(
        IntPtr service, uint serviceType, uint startType, uint errorControl,
        string? binaryPathName, string? loadOrderGroup, IntPtr tagId,
        string? dependencies, string? serviceStartName, string? password, string? displayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(IntPtr service, int infoLevel, ref ServiceDelayedAutoStartInfo info);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr service, uint numServiceArgs, string[]? serviceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus serviceStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceDelayedAutoStartInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool DelayedAutostart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    public ServiceState? ReadService(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return null;
        try
        {
            IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return null;
            try
            {
                string startType = ReadServiceStartType(svc);
                string state = ReadServiceCurrentState(svc);
                return new ServiceState(name, startType, state);
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public bool ApplyService(ServiceState state)
    {
        if (string.IsNullOrWhiteSpace(state.Name)) return false;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr svc = OpenServiceW(scm, state.Name, SERVICE_QUERY_CONFIG | SERVICE_CHANGE_CONFIG | SERVICE_QUERY_STATUS | SERVICE_START | SERVICE_STOP);
            if (svc == IntPtr.Zero) return false;
            try
            {
                if (!TryMapStartType(state.StartType, out uint nativeStartType, out bool delayedAuto))
                    return false;

                if (!ChangeServiceConfigW(svc, SERVICE_NO_CHANGE, nativeStartType, SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                    return false;

                if (nativeStartType == SERVICE_AUTO_START)
                {
                    var delayedInfo = new ServiceDelayedAutoStartInfo { DelayedAutostart = delayedAuto };
                    ChangeServiceConfig2W(svc, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref delayedInfo);
                }

                string current = ReadServiceCurrentState(svc);
                if (string.Equals(state.State, "Running", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(current, "Running", StringComparison.OrdinalIgnoreCase))
                {
                    StartServiceW(svc, 0, null);
                    WaitForServiceState(svc, "Running", TimeSpan.FromSeconds(10));
                }
                else if (string.Equals(state.State, "Stopped", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(current, "Stopped", StringComparison.OrdinalIgnoreCase))
                {
                    ControlService(svc, SERVICE_CONTROL_STOP, out _);
                    WaitForServiceState(svc, "Stopped", TimeSpan.FromSeconds(10));
                }

                var after = new ServiceState(state.Name, ReadServiceStartType(svc), ReadServiceCurrentState(svc));
                return string.Equals(after.StartType, state.StartType, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(after.State, state.State, StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private static string ReadServiceStartType(IntPtr svc)
    {
        QueryServiceConfigW(svc, IntPtr.Zero, 0, out uint needed);
        if (needed == 0) return "Unknown";
        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!QueryServiceConfigW(svc, buf, needed, out _)) return "Unknown";
            uint startType = (uint)Marshal.ReadInt32(buf, 4);
            if (startType == SERVICE_AUTO_START && IsDelayedAutoStart(svc))
                return "AutomaticDelayed";
            return startType switch
            {
                SERVICE_BOOT_START => "Boot",
                SERVICE_SYSTEM_START => "System",
                SERVICE_AUTO_START => "Automatic",
                SERVICE_DEMAND_START => "Manual",
                SERVICE_DISABLED => "Disabled",
                _ => "Unknown"
            };
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool IsDelayedAutoStart(IntPtr svc)
    {
        int size = Marshal.SizeOf<ServiceDelayedAutoStartInfo>();
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryServiceConfig2W(svc, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, buf, (uint)size, out _))
                return false;
            var info = Marshal.PtrToStructure<ServiceDelayedAutoStartInfo>(buf);
            return info.DelayedAutostart;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static string ReadServiceCurrentState(IntPtr svc)
    {
        int size = Marshal.SizeOf<ServiceStatusProcess>();
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, buf, (uint)size, out _))
                return "Unknown";
            var st = Marshal.PtrToStructure<ServiceStatusProcess>(buf);
            return st.CurrentState switch
            {
                SERVICE_STOPPED => "Stopped",
                SERVICE_START_PENDING => "StartPending",
                SERVICE_STOP_PENDING => "StopPending",
                SERVICE_RUNNING => "Running",
                SERVICE_PAUSED => "Paused",
                _ => "Unknown"
            };
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void WaitForServiceState(IntPtr svc, string target, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (string.Equals(ReadServiceCurrentState(svc), target, StringComparison.OrdinalIgnoreCase))
                return;
            Thread.Sleep(250);
        }
    }

    private static bool TryMapStartType(string startType, out uint nativeType, out bool delayed)
    {
        delayed = false;
        nativeType = SERVICE_NO_CHANGE;
        switch ((startType ?? "").Trim().ToLowerInvariant())
        {
            case "automatic":
            case "auto":
                nativeType = SERVICE_AUTO_START;
                return true;
            case "automaticdelayed":
            case "delayed-auto":
                nativeType = SERVICE_AUTO_START;
                delayed = true;
                return true;
            case "manual":
            case "demand":
                nativeType = SERVICE_DEMAND_START;
                return true;
            case "disabled":
                nativeType = SERVICE_DISABLED;
                return true;
            case "boot":
                nativeType = SERVICE_BOOT_START;
                return true;
            case "system":
                nativeType = SERVICE_SYSTEM_START;
                return true;
            default:
                return false;
        }
    }
    #endregion

    #region Startup items
    public StartupState? ReadStartup(string scope, string name)
    {
        try
        {
            var root = ResolveHive(scope);
            if (root == null || string.IsNullOrWhiteSpace(name)) return null;
            string normScope = NormalizeHiveName(scope);

            using var runKey = root.OpenSubKey(RunSubKey, writable: false);
            string command = runKey?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";

            bool enabled = true;
            using var approvedKey = root.OpenSubKey(StartupApprovedRunSubKey, writable: false);
            if (approvedKey?.GetValue(name) is byte[] bytes && bytes.Length > 0)
            {
                // 0x02 = habilitado, 0x03 = desabilitado
                enabled = bytes[0] == 0x02 || bytes[0] == 0x06;
            }

            return new StartupState(normScope, name, command, enabled);
        }
        catch (Exception ex)
        {
            Paths.Log($"ReadStartup failed ({scope}\\{name}): {ex.Message}");
            return null;
        }
    }

    public bool ApplyStartup(StartupState state)
    {
        try
        {
            var root = ResolveHive(state.Scope);
            if (root == null || string.IsNullOrWhiteSpace(state.Name)) return false;

            using (var runKey = root.CreateSubKey(RunSubKey, writable: true))
            {
                if (runKey == null) return false;
                if (string.IsNullOrEmpty(state.Command))
                    runKey.DeleteValue(state.Name, throwOnMissingValue: false);
                else
                    runKey.SetValue(state.Name, state.Command, RegistryValueKind.String);
            }

            using (var approvedKey = root.CreateSubKey(StartupApprovedRunSubKey, writable: true))
            {
                if (approvedKey != null)
                {
                    byte[] flag = new byte[12];
                    flag[0] = state.Enabled ? (byte)0x02 : (byte)0x03;
                    approvedKey.SetValue(state.Name, flag, RegistryValueKind.Binary);
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            Paths.Log($"ApplyStartup failed ({state.Scope}\\{state.Name}): {ex.Message}");
            return false;
        }
    }
    #endregion

    #region Registry
    public RegistryState? ReadRegistry(string hive, string subKey, string valueName)
    {
        try
        {
            var root = ResolveHive(hive);
            if (root == null || string.IsNullOrWhiteSpace(subKey)) return null;
            string normHive = NormalizeHiveName(hive);

            using var key = root.OpenSubKey(subKey, writable: false);
            if (key == null)
                return new RegistryState(normHive, subKey, valueName, "None", "", Exists: false, BasicAclSddl: "");

            string acl = "";
            try
            {
                acl = key.GetAccessControl(AccessControlSections.Access)
                    .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            }
            catch { }

            object? val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (val == null)
                return new RegistryState(normHive, subKey, valueName, "None", "", Exists: false, BasicAclSddl: acl);

            var kind = key.GetValueKind(valueName);
            string hex = EncodeRegistryValueHex(val, kind);
            return new RegistryState(normHive, subKey, valueName, kind.ToString(), hex, Exists: true, BasicAclSddl: acl);
        }
        catch (Exception ex)
        {
            Paths.Log($"ReadRegistry failed ({hive}\\{subKey}\\{valueName}): {ex.Message}");
            return null;
        }
    }

    public bool ApplyRegistry(RegistryState state)
    {
        try
        {
            var root = ResolveHive(state.Hive);
            if (root == null || string.IsNullOrWhiteSpace(state.SubKey)) return false;

            if (!state.Exists)
            {
                using var existing = root.OpenSubKey(state.SubKey, writable: true);
                existing?.DeleteValue(state.ValueName, throwOnMissingValue: false);
                return true;
            }

            if (!Enum.TryParse<RegistryValueKind>(state.ValueKind, ignoreCase: true, out var kind))
                return false;

            object decoded = DecodeRegistryValueHex(state.ValueHex, kind);
            using var key = root.CreateSubKey(state.SubKey, writable: true);
            if (key == null) return false;
            key.SetValue(state.ValueName, decoded, kind);

            if (!string.IsNullOrWhiteSpace(state.BasicAclSddl))
            {
                try
                {
                    var currentAcl = key.GetAccessControl(AccessControlSections.Access)
                        .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                    if (!string.Equals(currentAcl, state.BasicAclSddl, StringComparison.Ordinal))
                    {
                        var rs = new RegistrySecurity();
                        rs.SetSecurityDescriptorSddlForm(state.BasicAclSddl, AccessControlSections.Access);
                        key.SetAccessControl(rs);
                    }
                }
                catch { }
            }
            return true;
        }
        catch (Exception ex)
        {
            Paths.Log($"ApplyRegistry failed ({state.Hive}\\{state.SubKey}\\{state.ValueName}): {ex.Message}");
            return false;
        }
    }

    private static string EncodeRegistryValueHex(object value, RegistryValueKind kind)
    {
        byte[] bytes = kind switch
        {
            RegistryValueKind.Binary => value as byte[] ?? [],
            RegistryValueKind.DWord => BitConverter.GetBytes(Convert.ToInt32(value)),
            RegistryValueKind.QWord => BitConverter.GetBytes(Convert.ToInt64(value)),
            RegistryValueKind.MultiString => Encoding.Unicode.GetBytes(string.Join("\0", value as string[] ?? [])),
            RegistryValueKind.String or RegistryValueKind.ExpandString => Encoding.Unicode.GetBytes(value.ToString() ?? ""),
            _ => Encoding.UTF8.GetBytes(value.ToString() ?? "")
        };
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static object DecodeRegistryValueHex(string hex, RegistryValueKind kind)
    {
        byte[] bytes = string.IsNullOrEmpty(hex) ? [] : Convert.FromHexString(hex);
        return kind switch
        {
            RegistryValueKind.Binary => bytes,
            RegistryValueKind.DWord => bytes.Length >= 4 ? BitConverter.ToInt32(bytes, 0) : 0,
            RegistryValueKind.QWord => bytes.Length >= 8 ? BitConverter.ToInt64(bytes, 0) : 0L,
            RegistryValueKind.MultiString => bytes.Length == 0
                ? Array.Empty<string>()
                : Encoding.Unicode.GetString(bytes).Split('\0'),
            RegistryValueKind.String or RegistryValueKind.ExpandString => Encoding.Unicode.GetString(bytes),
            _ => bytes
        };
    }

    private static RegistryKey? ResolveHive(string hive)
    {
        return NormalizeHiveName(hive) switch
        {
            "HKCU" => Registry.CurrentUser,
            "HKLM" => Registry.LocalMachine,
            "HKCR" => Registry.ClassesRoot,
            "HKU" => Registry.Users,
            _ => null
        };
    }

    private static string NormalizeHiveName(string hive)
    {
        return (hive ?? "").Trim().ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => "HKCU",
            "HKLM" or "HKEY_LOCAL_MACHINE" => "HKLM",
            "HKCR" or "HKEY_CLASSES_ROOT" => "HKCR",
            "HKU" or "HKEY_USERS" => "HKU",
            var other => other
        };
    }
    #endregion

    #region Quarantine
    public QuarantineState? ReadQuarantine(string quarantineId, string originalPath)
    {
        try
        {
            bool exists = !string.IsNullOrWhiteSpace(originalPath) && File.Exists(originalPath);
            var meta = _quarantine.GetItem(quarantineId);
            string hash = meta?.Sha256 ?? "";
            long size = meta?.SizeBytes ?? 0;

            if (exists && string.IsNullOrEmpty(hash))
            {
                hash = _quarantine.ComputeFileSha256(originalPath);
                size = new FileInfo(originalPath).Length;
            }
            return new QuarantineState(quarantineId, originalPath, exists, hash, size);
        }
        catch (Exception ex)
        {
            Paths.Log($"ReadQuarantine failed ({quarantineId}): {ex.Message}");
            return null;
        }
    }

    public bool RestoreQuarantine(string quarantineId, string expectedMachineId, string originalPath)
    {
        try
        {
            return _quarantine.RestoreFile(quarantineId, expectedMachineId);
        }
        catch (Exception ex)
        {
            Paths.Log($"RestoreQuarantine failed ({quarantineId}): {ex.Message}");
            return false;
        }
    }
    #endregion
}

/// <summary>
/// Reverte acoes aplicadas do mais recente para o mais antigo, comparando o estado real
/// campo a campo com o esperado apos a acao e parando imediatamente na primeira divergencia.
/// </summary>
public sealed class ActionReverter
{
    private readonly ActionJournal _journal;
    private readonly ISystemStateAdapter _adapter;

    public ActionReverter(ActionJournal journal, ISystemStateAdapter adapter)
    {
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    }

    public Task<RevertBatchResult> RevertBatchAsync(
        IEnumerable<string> actionIds,
        string currentMachineId,
        long sessionEpoch,
        long turnId)
    {
        return Task.Run(() => RevertBatchCore(actionIds, currentMachineId, sessionEpoch, turnId));
    }

    private RevertBatchResult RevertBatchCore(
        IEnumerable<string> actionIds,
        string currentMachineId,
        long sessionEpoch,
        long turnId)
    {
        var requested = new HashSet<string>(
            actionIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var reverted = new List<string>();
        if (requested.Count == 0)
            return new RevertBatchResult(true, reverted, null, null);

        var activeAll = _journal.GetActiveAppliedActions();
        var toRevert = activeAll
            .Where(r => requested.Contains(r.ActionId))
            .OrderByDescending(r => r.Seq)
            .ToList();

        if (toRevert.Count < requested.Count)
        {
            var found = new HashSet<string>(toRevert.Select(r => r.ActionId), StringComparer.OrdinalIgnoreCase);
            string missing = requested.First(id => !found.Contains(id));
            return new RevertBatchResult(
                false,
                reverted,
                missing,
                $"Ação '{missing}' não está ativa ou já foi revertida.");
        }

        foreach (var action in toRevert)
        {
            if (!string.Equals(action.MachineId, currentMachineId, StringComparison.OrdinalIgnoreCase))
            {
                return new RevertBatchResult(
                    false,
                    reverted,
                    action.ActionId,
                    $"Ação '{action.ActionId}' pertence a outra máquina - reversão recusada.");
            }

            if (action.ReversibleKind == ReversibleKind.None)
            {
                return new RevertBatchResult(
                    false,
                    reverted,
                    action.ActionId,
                    $"Ação '{action.ActionId}' não possui reversão automática suportada.");
            }

            if (string.IsNullOrWhiteSpace(action.StateBeforeJson) || string.IsNullOrWhiteSpace(action.StateAfterJson))
            {
                return new RevertBatchResult(
                    false,
                    reverted,
                    action.ActionId,
                    $"Estado registrado incompleto para reverter '{action.ActionId}' com segurança.");
            }

            var (ok, actualAfterRevertJson, reason) = RevertSingle(action, currentMachineId);
            if (!ok)
            {
                return new RevertBatchResult(false, reverted, action.ActionId, reason);
            }

            _journal.WriteRevert(
                sessionEpoch,
                turnId,
                action.ActionId,
                action.ToolName,
                action.ReversibleKind,
                action.TargetKey,
                actualAfterRevertJson,
                "reverted");

            reverted.Add(action.ActionId);
        }

        return new RevertBatchResult(true, reverted, null, null);
    }

    private (bool ok, string afterRevertJson, string? reason) RevertSingle(JournalRecord action, string currentMachineId)
    {
        return action.ReversibleKind switch
        {
            ReversibleKind.Service => RevertService(action),
            ReversibleKind.StartupItem => RevertStartup(action),
            ReversibleKind.RegistryKey => RevertRegistry(action),
            ReversibleKind.QuarantineFile => RevertQuarantine(action, currentMachineId),
            _ => (false, "", "Tipo de reversão não suportado.")
        };
    }

    private (bool, string, string?) RevertService(JournalRecord action)
    {
        var before = Deserialize<ServiceState>(action.StateBeforeJson);
        var expectedAfter = Deserialize<ServiceState>(action.StateAfterJson);
        if (before == null || expectedAfter == null)
            return (false, "", "Snapshot de serviço inválido.");

        var current = _adapter.ReadService(expectedAfter.Name);
        if (current == null)
            return (false, "", $"Serviço '{expectedAfter.Name}' não encontrado para verificação.");

        if (!ServicesEqual(current, expectedAfter))
            return (false, "", $"Estado atual do serviço '{expectedAfter.Name}' diverge do registrado após a ação.");

        if (!_adapter.ApplyService(before))
            return (false, "", $"Falha ao restaurar serviço '{before.Name}'.");

        var verified = _adapter.ReadService(before.Name);
        if (verified == null || !ServicesEqual(verified, before))
            return (false, "", $"Verificação pós-reversão do serviço '{before.Name}' falhou.");

        return (true, JsonSerializer.Serialize(verified), null);
    }

    private (bool, string, string?) RevertStartup(JournalRecord action)
    {
        var before = Deserialize<StartupState>(action.StateBeforeJson);
        var expectedAfter = Deserialize<StartupState>(action.StateAfterJson);
        if (before == null || expectedAfter == null)
            return (false, "", "Snapshot de inicialização inválido.");

        var current = _adapter.ReadStartup(expectedAfter.Scope, expectedAfter.Name);
        if (current == null)
            return (false, "", $"Item de inicialização '{expectedAfter.Name}' não encontrado para verificação.");

        if (!StartupsEqual(current, expectedAfter))
            return (false, "", $"Estado atual do item de inicialização '{expectedAfter.Name}' diverge do registrado após a ação.");

        if (!_adapter.ApplyStartup(before))
            return (false, "", $"Falha ao restaurar item de inicialização '{before.Name}'.");

        var verified = _adapter.ReadStartup(before.Scope, before.Name);
        if (verified == null || !StartupsEqual(verified, before))
            return (false, "", $"Verificação pós-reversão do item '{before.Name}' falhou.");

        return (true, JsonSerializer.Serialize(verified), null);
    }

    private (bool, string, string?) RevertRegistry(JournalRecord action)
    {
        var before = Deserialize<RegistryState>(action.StateBeforeJson);
        var expectedAfter = Deserialize<RegistryState>(action.StateAfterJson);
        if (before == null || expectedAfter == null)
            return (false, "", "Snapshot de registro inválido.");

        var current = _adapter.ReadRegistry(expectedAfter.Hive, expectedAfter.SubKey, expectedAfter.ValueName);
        if (current == null)
            return (false, "", $"Chave de registro '{expectedAfter.SubKey}' não acessível para verificação.");

        if (!RegistryEqual(current, expectedAfter))
            return (false, "", $"Valor atual do registro '{expectedAfter.SubKey}\\{expectedAfter.ValueName}' diverge do registrado após a ação.");

        if (!_adapter.ApplyRegistry(before))
            return (false, "", $"Falha ao restaurar registro '{before.SubKey}\\{before.ValueName}'.");

        var verified = _adapter.ReadRegistry(before.Hive, before.SubKey, before.ValueName);
        if (verified == null || !RegistryEqual(verified, before))
            return (false, "", $"Verificação pós-reversão do registro '{before.SubKey}\\{before.ValueName}' falhou.");

        return (true, JsonSerializer.Serialize(verified), null);
    }

    private (bool, string, string?) RevertQuarantine(JournalRecord action, string currentMachineId)
    {
        var before = Deserialize<QuarantineState>(action.StateBeforeJson);
        var expectedAfter = Deserialize<QuarantineState>(action.StateAfterJson);
        if (before == null || expectedAfter == null)
            return (false, "", "Snapshot de quarentena inválido.");

        var current = _adapter.ReadQuarantine(expectedAfter.QuarantineId, expectedAfter.OriginalPath);
        if (current == null)
            return (false, "", $"Item de quarentena '{expectedAfter.QuarantineId}' não acessível para verificação.");

        if (!QuarantineEqual(current, expectedAfter))
            return (false, "", $"Estado atual do arquivo '{expectedAfter.OriginalPath}' diverge do registrado após a quarentena.");

        if (!_adapter.RestoreQuarantine(before.QuarantineId, currentMachineId, before.OriginalPath))
            return (false, "", $"Falha ao restaurar arquivo '{before.OriginalPath}' da quarentena.");

        var verified = _adapter.ReadQuarantine(before.QuarantineId, before.OriginalPath);
        if (verified == null || !verified.Exists ||
            (!string.IsNullOrEmpty(before.QuarantineHash) &&
             !string.Equals(verified.QuarantineHash, before.QuarantineHash, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, "", $"Verificação pós-restauração do arquivo '{before.OriginalPath}' falhou.");
        }

        return (true, JsonSerializer.Serialize(verified), null);
    }

    private static bool ServicesEqual(ServiceState a, ServiceState b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.StartType, b.StartType, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.State, b.State, StringComparison.OrdinalIgnoreCase);

    private static bool StartupsEqual(StartupState a, StartupState b) =>
        string.Equals(a.Scope, b.Scope, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Command, b.Command, StringComparison.Ordinal) &&
        a.Enabled == b.Enabled;

    private static bool RegistryEqual(RegistryState a, RegistryState b) =>
        string.Equals(a.Hive, b.Hive, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.SubKey, b.SubKey, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.ValueName, b.ValueName, StringComparison.OrdinalIgnoreCase) &&
        a.Exists == b.Exists &&
        string.Equals(a.ValueKind, b.ValueKind, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.ValueHex, b.ValueHex, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.BasicAclSddl, b.BasicAclSddl, StringComparison.Ordinal);

    private static bool QuarantineEqual(QuarantineState a, QuarantineState b) =>
        string.Equals(a.QuarantineId, b.QuarantineId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.OriginalPath, b.OriginalPath, StringComparison.OrdinalIgnoreCase) &&
        a.Exists == b.Exists &&
        string.Equals(a.QuarantineHash, b.QuarantineHash, StringComparison.OrdinalIgnoreCase) &&
        a.QuarantineSize == b.QuarantineSize;

    private static T? Deserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch { return null; }
    }
}
