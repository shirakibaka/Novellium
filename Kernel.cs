// Kernel.cs — Novellium OS kernel entry point (lifecycle and initialization)
using System;
using Sys = Cosmos.Kernel.System;
using Novellium.IO;
using Novellium.System;
using Novellium.Process;
using Novellium.Commands;

namespace Novellium;

public class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        try
        {
            Init.Start();
            Init.ShowMotd();
            if (PManager.Start("novsh", [], Novsh.Run, PManager.KernelPid) <= 0)
                throw new InvalidOperationException("Cannot start novsh");
        }
        catch (Exception ex)
        {
            Panic("boot", ex);
            throw;
        }
    }

    protected override void Run()
    {
        try
        {
            PManager.ReapOrphans();
            Sys.Power.Halt();
        }
        catch (Exception ex)
        {
            Panic("run", ex);
            throw;
        }
    }

    protected override void AfterRun()
    {
        try
        {
            Output.WriteLine();
            OutputInfo.Info("Novellium stopped.");
        }
        catch (Exception ex)
        {
            Panic("shutdown", ex);
            throw;
        }
    }

    // Keep fatal diagnostics independent of the filesystem, syslogd and shell capture.
    private static void Panic(string phase, Exception error)
    {
        try
        {
            TestReport.Emit($"panic {phase} {error.Message}");
            Output.WriteDirectLine($"KERNEL PANIC [{phase}] {error.Message}", ConsoleColor.Red);
        }
        catch
        {
            // The caller rethrows the original exception into Cosmos.
        }
    }
}
