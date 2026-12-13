using System;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.IO.Cache;

namespace Novellium.IO;

internal static class VfsIO
{
    internal static bool Replace(string path, Func<IVfsFileHandle, bool> write)
    {
        lock (VfsCacheEngine.FileAccessLock)
        {
            VfsMode mode = (VfsMode)420;
            if (VfsManager.TryStat(path, out var old))
            {
                if (old.IsDirectory) return false;
                mode = old.Mode;
            }
            string temp = path[..(path.LastIndexOf('/') + 1)] + ".write-" + Guid.NewGuid().ToString("N");
            if (!VfsManager.TryCreateFile(temp, mode)) return false;
            bool committed = false;
            try
            {
                if (!VfsManager.TryOpenFile(temp, out var h) || h == null) return false;
                using (h)
                {
                    if (!write(h) || !h.TryFlush()) return false;
                }
                VfsCacheEngine.Invalidate(path);
                committed = VfsManager.TryRename(temp, path);
                return committed;
            }
            finally
            {
                if (!committed) VfsManager.TryUnlink(temp);
            }
        }
    }

    internal static bool Remove(string path)
    {
        lock (VfsCacheEngine.FileAccessLock)
        {
            VfsCacheEngine.Invalidate(path);
            return VfsManager.TryUnlink(path);
        }
    }
}
