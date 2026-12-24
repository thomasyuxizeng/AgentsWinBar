using System.Runtime.InteropServices;

namespace AgentsWinBar.Helpers;

/// <summary>
/// Power saving for the whole process (EcoQoS: efficient cores, low clock speeds) while only the small displays are up.
/// It leaves the priority class alone. H.NotifyIcon's own efficiency mode, on by default in its Hide, Show and
/// ForceCreate, also moves the process to the idle priority class: its UI thread then runs only when no other program wants
/// the processor, and on a busy PC the strip and overlay freeze for minutes. Always pass false to those and use this.
/// </summary>
internal static class EfficiencyMode
{
    private const int PowerThrottling = 4;      // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling
    private const uint ExecutionSpeed = 1;      // PROCESS_POWER_THROTTLING_EXECUTION_SPEED

    /// <summary>On: run as efficiency work. Off: Windows decides from what is on screen. False when Windows does not support it.</summary>
    public static bool Set(bool on)
    {
        var controlled = on ? ExecutionSpeed : 0;
        var state = new PowerThrottlingState { Version = 1, ControlMask = controlled, StateMask = controlled };
        return SetProcessInformation(GetCurrentProcess(), PowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
    }

    /// <summary>Whether the process runs as efficiency work now (tests read it back).</summary>
    internal static bool IsOn()
    {
        var state = new PowerThrottlingState { Version = 1 };
        return GetProcessInformation(GetCurrentProcess(), PowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>()) &&
            (state.ControlMask & state.StateMask & ExecutionSpeed) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        internal uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState state, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState state, int size);
}
