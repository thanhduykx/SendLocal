using System.Runtime.InteropServices;

namespace SendLocal.App;

/// <summary>Keeps Windows awake while files are moving. Must always be called from the same (UI) thread.</summary>
internal static class SleepBlocker
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    public static void Set(bool active) => SetThreadExecutionState(active ? Continuous | SystemRequired : Continuous);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
