using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Novellium.IO;

internal static class TestReport
{
#if TEST_REPORTING
    // Cosmos.Kernel.Core.X64 native port I/O. COM1 is initialized by Cosmos.
    [DllImport("libSystem.Native", EntryPoint = "_native_io_read_byte")]
    private static extern byte Read(ushort port);

    [DllImport("libSystem.Native", EntryPoint = "_native_io_write_byte")]
    private static extern void Write(ushort port, byte value);

    private static bool unavailable;
    private static readonly object OutputLock = new();
#endif

    [Conditional("TEST_REPORTING")]
    internal static void Emit(string message)
    {
#if TEST_REPORTING
        lock (OutputLock) WriteFrame(message);
#endif
    }

#if TEST_REPORTING
    private static void WriteFrame(string message)
    {
        if (unavailable) return;
        // Keep arbitrary exception text inside a single ASCII protocol record.
        string frame = "\nNV1 " + message + "\n";
        for (int i = 0; i < frame.Length; i++)
        {
            char c = frame[i];
            if (i != 0 && i != frame.Length - 1 && (c < ' ' || c > '~')) c = '?';
            int remaining = 10000;
            while ((Read(0x3fd) & 0x20) == 0)
            {
                if (--remaining == 0)
                {
                    unavailable = true;
                    return;
                }
            }
            // Cosmos writes ASCII concurrently. Tag every protocol byte.
            Write(0x3f8, (byte)(c | 0x80));
        }
    }
#endif
}
