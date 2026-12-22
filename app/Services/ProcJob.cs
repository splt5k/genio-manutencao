using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Genio.Services;

/// <summary>
/// Job Object do Windows: todo processo que o motor (e a IA) disparar entra no job automaticamente, mesmo que se desligue do pai
/// (instaladores, Start-Process). Encerrar o job mata tudo de uma vez, o que o "matar árvore" por PID não garante.
/// </summary>
public sealed class ProcJob : IDisposable
{
    private const int JobObjectBasicProcessIdList = 3;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const int ErrorMoreData = 234;

    private readonly object _sync = new();
    private IntPtr _h;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size, out uint returnLength);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinWS, MaxWS;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic; public IoCounters Io; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    public bool HasActiveProcesses => ActiveProcessCount() > 0;

    public static ProcJob? Create()
    {
        try
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return null;
            var info = new ExtendedLimit();
            info.Basic.LimitFlags = JobObjectLimitKillOnJobClose;
            int size = Marshal.SizeOf<ExtendedLimit>();
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, p, false);
                if (!SetInformationJobObject(h, JobObjectExtendedLimitInformation, p, (uint)size)) { CloseHandle(h); return null; }
            }
            finally { Marshal.FreeHGlobal(p); }
            return new ProcJob { _h = h };
        }
        catch (Exception ex) { Paths.Log("job: " + ex.Message); return null; }
    }

    public bool Assign(Process proc)
    {
        if (proc == null) return false;
        lock (_sync)
        {
            if (_h == IntPtr.Zero) return false;
            try { return AssignProcessToJobObject(_h, proc.Handle); }
            catch (Exception ex) { Paths.Log("job assign: " + ex.Message); return false; }
        }
    }

    /// <summary>Retorna a quantidade de processos ativos associados ao job.</summary>
    public int ActiveProcessCount()
    {
        lock (_sync)
        {
            if (_h == IntPtr.Zero) return 0;
            // Layout de JOBOBJECT_BASIC_PROCESS_ID_LIST:
            // uint NumberOfAssignedProcesses (0), uint NumberOfProcessIdsInList (4), nuint[] ProcessIdList (8).
            int size = 8 + (IntPtr.Size * 128);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(buffer, 0, 0);
                Marshal.WriteInt32(buffer, 4, 0);
                bool ok = QueryInformationJobObject(_h, JobObjectBasicProcessIdList, buffer, (uint)size, out _);
                if (!ok && Marshal.GetLastWin32Error() != ErrorMoreData) return 0;
                int assigned = Marshal.ReadInt32(buffer, 0);
                return assigned < 0 ? 0 : assigned;
            }
            catch (Exception ex)
            {
                Paths.Log("job query: " + ex.Message);
                return 0;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>Mata todos os processos do job (o motor e tudo que ele iniciou).</summary>
    public void Terminate()
    {
        lock (_sync)
        {
            if (_h != IntPtr.Zero) TerminateJobObject(_h, 1);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_h != IntPtr.Zero) { CloseHandle(_h); _h = IntPtr.Zero; }
        }
    }
}
