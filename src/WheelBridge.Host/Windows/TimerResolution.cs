#if WB_WINDOWS
using System.Runtime.InteropServices;

namespace WheelBridge.Host;

/// <summary>
/// Asks Windows for a 1 ms timer tick so the polling loop can really run at hundreds of Hz.
/// Windows 11 ignores that request for window-less background processes unless they also opt out of
/// "timer resolution throttling", so do that as well.
/// </summary>
internal static class TimerResolution
{
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref ProcessPowerThrottlingState info, int size);

    private const int ProcessPowerThrottling = 4;
    private const uint PowerThrottlingCurrentVersion = 1;
    private const uint ExecutionSpeed = 0x1;
    private const uint IgnoreTimerResolution = 0x4;

    public static IDisposable Begin()
    {
        try
        {
            // ControlMask says which settings we are controlling; a zero StateMask turns those throttles off.
            var state = new ProcessPowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = ExecutionSpeed | IgnoreTimerResolution,
                StateMask = 0,
            };
            SetProcessInformation(System.Diagnostics.Process.GetCurrentProcess().Handle, ProcessPowerThrottling, ref state, Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        catch { /* older Windows: nothing to opt out of */ }

        try { timeBeginPeriod(1); } catch { }
        return new Releaser();
    }

    private sealed class Releaser : IDisposable
    {
        public void Dispose()
        {
            try { timeEndPeriod(1); } catch { }
        }
    }
}
#endif
