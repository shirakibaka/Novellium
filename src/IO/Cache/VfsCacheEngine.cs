using System;
using Cosmos.Kernel.HAL.Vfs;
using Cosmos.Kernel.System.Vfs;
using Novellium.Commands;
using Novellium.Process;

namespace Novellium.IO.Cache;

public static class VfsCacheEngine
{
    internal const int PageSize = 4096;
    private static readonly BlockCacheEngine SystemEngine = new(32768, PageSize, new ClockPolicy());
    internal static readonly object FileAccessLock = new();
    public static bool Enabled { get; set; } = true;
    public static bool Verbose { get; set; }
    public static BlockCacheEngine Engine => SystemEngine;

    private static ulong PathHash(string path)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in CManager.NormalizePath(path))
            hash = (hash ^ c) * 1099511628211UL;
        return hash;
    }

    private static ulong Key(ulong hash, long index) => (hash ^ (ulong)index) * 1099511628211UL;
    public static ulong ComputeKey(string path, long blockIdx = 0) => Key(PathHash(path), blockIdx);

    // Keep stat, lazy open and all page lookups under the same VFS lock.
    internal static bool Read(string path, Func<Pages, bool> consume)
    {
        lock (FileAccessLock)
        {
            if (!VfsManager.TryStat(path, out var st) || st.IsDirectory || st.Size > long.MaxValue) return false;
            using var pages = new Pages(path, (long)st.Size);
            return consume(pages);
        }
    }

    internal sealed class Pages(string path, long length) : IDisposable
    {
        private readonly ulong hash = PathHash(path);
        private readonly bool cache = Enabled;
        private IVfsFileHandle? handle;
        private long position;
        private readonly int pid = PManager.CurrentPid;
        public long Length => length;
        public readonly byte[] Buffer = new byte[PageSize];

        public int Load(long index)
        {
            long offset = index * PageSize;
            if (offset < 0 || offset >= length || PManager.IsKillReq(pid)) return -1;
            int n = (int)Math.Min(PageSize, length - offset);
            ulong key = Key(hash, index);
            if (cache && SystemEngine.TryGet(key, out var page) && page != null)
            {
                page.AsSpan(0, n).CopyTo(Buffer);
                if (Verbose) Output.WriteTag("CACHE HIT", ConsoleColor.Green, $"{path} page {index}");
                return n;
            }
            if (handle == null && (!VfsManager.TryOpenFile(path, out handle) || handle == null)) return -1;
            if (position != offset && !handle.TrySeek(offset, SeekWhence.Set)) return -1;
            for (int used = 0; used < n;)
            {
                long read = handle.Read(Buffer.AsSpan(used, n - used));
                if (read <= 0 || read > n - used) return -1;
                used += (int)read;
            }
            position = offset + n;
            if (cache)
            {
                if (n < PageSize) Buffer.AsSpan(n).Clear();
                SystemEngine.Put(key, Buffer);
                if (Verbose) Output.WriteTag("CACHE MISS", ConsoleColor.Yellow, $"{path} page {index}");
            }
            return n;
        }

        public void Dispose() => handle?.Dispose();
    }

    public static bool TryReadFile(string path, out byte[]? data)
    {
        byte[]? result = null;
        bool ok = Enabled && Read(path, pages =>
        {
            if (pages.Length == 0 || pages.Length > Array.MaxLength) return false;
            result = new byte[pages.Length];
            for (long offset = 0; offset < pages.Length; offset += PageSize)
            {
                int n = pages.Load(offset / PageSize);
                if (n < 0) return false;
                pages.Buffer.AsSpan(0, n).CopyTo(result.AsSpan((int)offset));
            }
            return true;
        });
        data = ok ? result : null;
        return ok;
    }

    public static void Invalidate(string path)
    {
        ulong hash = PathHash(path);
        ulong size = VfsManager.TryStat(path, out var st) && !st.IsDirectory ? st.Size : 0;
        long last = size == 0 ? 0 : (long)((size - 1) / PageSize);
        for (long i = 0; i <= last; i++) SystemEngine.Invalidate(Key(hash, i));
    }

    public static void Clear()
    {
        lock (FileAccessLock) SystemEngine.Clear();
    }
}
