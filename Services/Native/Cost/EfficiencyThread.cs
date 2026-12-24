using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AgentsWinBar.Services.Native.Cost;

/// <summary>
/// Marks the current thread as efficiency work (EcoQoS) until disposed: Windows runs it on efficient cores at low clock
/// speeds, but still schedules it like any other thread. Do not lower the thread's priority or put it in background mode
/// (THREAD_MODE_BACKGROUND_BEGIN) instead. On a busy PC such a thread can go without the processor or its page reads for a
/// long time, and the UI thread then waits with it: a garbage collection has to stop every managed thread first.
/// </summary>
internal readonly struct EfficiencyThread : IDisposable
{
    private const int PowerThrottling = 3;              // THREAD_INFORMATION_CLASS.ThreadPowerThrottling
    private const uint ExecutionSpeed = 1;              // THREAD_POWER_THROTTLING_EXECUTION_SPEED
    private const int IoPriorityHintInfo = 12;          // FILE_INFO_BY_HANDLE_CLASS.FileIoPriorityHintInfo
    private const long IoPriorityVeryLow = 0;           // PRIORITY_HINT.IoPriorityHintVeryLow, padded to the struct's 8 bytes

    /// <summary>A nested scope (the calling thread is also one of the parallel readers) must not end the outer one.</summary>
    [ThreadStatic] private static bool s_active;

    private readonly bool _entered;

    public EfficiencyThread()
    {
        if (s_active) return;
        s_active = _entered = Set(ExecutionSpeed);
    }

    /// <summary>True while the current thread runs as efficiency work (tests watch this).</summary>
    internal static bool IsActive => s_active;

    public void Dispose()
    {
        if (!_entered) return;
        s_active = false;
        Set(0);   // nothing controlled: the system decides again
    }

    /// <summary>
    /// Lets every other program's disk use go first for reads through this handle only. The thread's own page reads keep
    /// their normal priority. Best effort: without it the reads are simply not deferred.
    /// </summary>
    internal static bool DeferReads(SafeFileHandle handle)
    {
        var hint = IoPriorityVeryLow;
        return SetFileInformationByHandle(handle, IoPriorityHintInfo, ref hint, sizeof(long));
    }

    private static bool Set(uint controlled)
    {
        var state = new PowerThrottlingState { Version = 1, ControlMask = controlled, StateMask = controlled };
        return SetThreadInformation(GetCurrentThread(), PowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        internal uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadInformation(IntPtr thread, int informationClass, ref PowerThrottlingState state, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref long information, int size);
}
