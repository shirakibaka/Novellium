using System;
using System.Text;
using Novellium.IO.Cache;

namespace Novellium.IO;

internal static class FileText
{
    private const int Size = VfsCacheEngine.PageSize;

    internal static bool Chunks(string path, Action<string> consume) =>
        VfsCacheEngine.Read(path, pages => Decode(pages, 0, chunk => { consume(chunk); return true; }));

    private static bool Decode(VfsCacheEngine.Pages pages, long start, Func<string, bool> consume)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        char[] chars = new char[Encoding.UTF8.GetMaxCharCount(Size)];
        for (long offset = start; offset < pages.Length;)
        {
            if (Output.PipeStopped) break;
            int n = pages.Load(offset / Size);
            if (n < 0) return false;
            int skip = (int)(offset % Size);
            offset += n - skip;
            int used = decoder.GetChars(pages.Buffer, skip, n - skip, chars, 0, offset == pages.Length);
            if (used > 0 && !consume(new string(chars, 0, used))) break;
        }
        return true;
    }

    internal static bool Lines(string path, int limit, Action<string> emit, bool tail = false) =>
        VfsCacheEngine.Read(path, pages =>
        {
            if (limit <= 0 || pages.Length == 0) return true;
            long start = 0;
            if (tail)
            {
                int remaining = limit;
                for (long i = (pages.Length - 1) / Size; i >= 0 && remaining > 0; i--)
                {
                    if (Output.PipeStopped) return true;
                    int n = pages.Load(i);
                    if (n < 0) return false;
                    for (int j = n - 1; j >= 0; j--)
                    {
                        if (pages.Buffer[j] != 10 || i * Size + j == pages.Length - 1) continue;
                        if (--remaining == 0) { start = i * Size + j + 1; break; }
                    }
                }
            }

            var pending = new StringBuilder();
            bool ok = Decode(pages, start, chunk =>
            {
                int from = 0;
                for (int j = 0; j < chunk.Length; j++)
                {
                    if (chunk[j] != '\n') continue;
                    pending.Append(chunk, from, j - from);
                    emit(pending.ToString().TrimEnd('\r'));
                    pending.Clear();
                    if (--limit == 0 || Output.PipeStopped) return false;
                    from = j + 1;
                }
                pending.Append(chunk, from, chunk.Length - from);
                return true;
            });
            if (ok && pending.Length > 0) emit(pending.ToString().TrimEnd('\r'));
            return ok;
        });
}
