using System.Runtime.InteropServices;

namespace MyDitto.Native;

/// <summary>
/// Windows 11 puts background processes without a visible window into "Efficiency mode" (EcoQoS):
/// they run on efficiency cores at low clock speed and their timers are coalesced. For a hotkey-driven
/// app that sits idle in the tray this shows up as a lag when the popup opens or an item is pasted.
/// </summary>
public static class PowerThrottling
{
    private const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS
    private const uint Version = 1;
    private const uint ExecutionSpeed = 0x1;
    private const uint IgnoreTimerResolution = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref State info, int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>Opts the current process out of execution-speed and timer throttling. Returns false if unsupported.</summary>
    public static bool Disable()
    {
        var state = new State
        {
            Version = Version,
            ControlMask = ExecutionSpeed | IgnoreTimerResolution, // take control of these policies...
            StateMask = 0,                                        // ...and turn them off
        };
        try
        {
            return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<State>());
        }
        catch (EntryPointNotFoundException)
        {
            return false; // Windows 7 and older
        }
    }
}
