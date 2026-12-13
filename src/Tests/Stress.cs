using System;
using System.Threading;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.Commands;
using Novellium.IO;
using Novellium.IO.Cache;
using Novellium.Process;

namespace Novellium.Tests;

public static partial class MainTest
{
    private static void RunStress(int rounds)
    {
        TestReport.Emit($"stress {rounds}");
        for (int round = 1; round <= rounds; round++)
        {
            TestReport.Emit($"round {round}");
            CurBlock = null;
            RunBlock($"Stress {round}/{rounds}", () =>
            {
                TestBlock block = new($"Stress {round}/{rounds}");
                CurBlock = block;
                Check($"Round {round} process burst", StressProcesses);
                Check($"Round {round} cache churn", StressCache);
                Check($"Round {round} Ext2 rewrite", StressDisk);
                return block;
            });
            // Preserve the first failure without compounding a resource leak.
            if (Failed != 0) break;
        }
    }

    private static bool StressProcesses()
    {
        int parent = PManager.CurrentPid;
        int[] children = new int[8];
        bool ok = true;
        try
        {
            for (int i = 0; i < children.Length; i++)
            {
                children[i] = PManager.Start("stress-child", [], (pid, _) =>
                {
                    Thread.Sleep(10);
                    PManager.Exit(pid, pid + 10);
                }, parent, isWaited: true);
                if (children[i] <= 1) ok = false;
            }
        }
        finally
        {
            foreach (int child in children)
            {
                if (child <= 1) continue;
                if (!PManager.Wait(parent, child, out int code, timeoutMs: 4000))
                {
                    ok = false;
                    PManager.Kill(child);
                    PManager.Wait(parent, child, out _, timeoutMs: 4000);
                }
                else if (code != child + 10 || PManager.Get(child) != null) ok = false;
            }
        }
        return ok;
    }

    private static bool StressCache()
    {
        BlockCacheEngine cache = new(128, 4096);
        byte[] page = new byte[4096];
        for (int i = 0; i < 1024; i++)
        {
            page[0] = (byte)(i & 255);
            page[^1] = (byte)(i >> 8);
            cache.Put((ulong)i, page);
            if (!cache.TryGet((ulong)i, out var read) || read == null ||
                read[0] != page[0] || read[^1] != page[^1]) return false;
        }
        bool ok = cache.Count == 128 && cache.Evictions == 896;
        cache.Clear();
        return ok && cache.Count == 0 && !cache.ContainsKey(1023);
    }

    private static bool StressDisk()
    {
        string dir = "/tmp/stress-" + Guid.NewGuid().ToString("N");
        string path = dir + "/data";
        if (!VfsManager.TryCreateDirectory(dir, (VfsMode)448)) return false;
        bool ok = true;
        try
        {
            // Alternating lengths exercise truncation and stale cached pages.
            for (int i = 0; i < 4 && ok; i++)
            {
                string text = new string((char)('a' + i), i % 2 == 0 ? 32769 : 4095);
                ok = CManager.WriteFileText(path, text, false)
                    && CManager.ReadFileText(path) == text
                    && CManager.WriteFileText(path, "end", true);
                VfsCacheEngine.Invalidate(path);
                ok = ok && CManager.ReadFileText(path) == text + "end";
            }
        }
        finally
        {
            if (VfsManager.TryStat(path, out _) && !VfsIO.Remove(path)) ok = false;
            if (!VfsManager.TryRemoveDirectory(dir)) ok = false;
        }
        return ok;
    }
}
