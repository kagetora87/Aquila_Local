using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AquilaHelper;

/// <summary>
/// Every program the helper starts (the chores model, the picture engine, the pool server, the voice worker) is tied
/// to the helper with a Windows job object, so Windows ends them the moment the helper ends, however it ends: the
/// window's X, Ctrl+C, a crash, or Task Manager. Without it, closing the window left the chores model holding the
/// graphics card's memory.
/// </summary>
internal static class ChildProcesses
{
    private const int JobObjectExtendedLimitInformation = 9;

    private const uint KillOnJobClose = 0x2000;

    private static readonly object gate = new();

    private static IntPtr job;

    /// <summary>Ties a started program to the helper. Call it right after Start.</summary>
    public static void Tie(Process p)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            IntPtr j = Job();
            if (j != IntPtr.Zero && !AssignProcessToJobObject(j, p.Handle))
            {
                Trace.WriteLine("AssignProcessToJobObject failed: " + Marshal.GetLastWin32Error());
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    /// <summary>
    /// Ends programs left running from the helper's own folders by an earlier helper that was closed before this fix
    /// (only programs inside the helper's folder, never anything else on the PC). Returns how many were ended.
    /// </summary>
    public static int EndLeftovers(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }
        string folder = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int me = Environment.ProcessId;
        int ended = 0;
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == me)
                    {
                        continue;
                    }
                    string? path = p.MainModule?.FileName;
                    if (path == null || !Path.GetFullPath(path).StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(path).StartsWith("AquilaHelper", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                    ended++;
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is NotSupportedException)
                {
                    // Not ours to read (system processes), or already gone.
                }
            }
        }
        return ended;
    }

    private static IntPtr Job()
    {
        lock (gate)
        {
            if (job != IntPtr.Zero)
            {
                return job;
            }
            IntPtr j = CreateJobObject(IntPtr.Zero, null);
            if (j == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = KillOnJobClose;
            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!SetInformationJobObject(j, JobObjectExtendedLimitInformation, buffer, (uint)size))
                {
                    CloseHandle(j);
                    return IntPtr.Zero;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            // The handle is deliberately never closed: Windows closes it when the helper ends, and that ends the job.
            job = j;
            return job;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
