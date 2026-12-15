using System;
using System.Text;

namespace Novellium.IO;

internal static class PipeText
{
    internal static long Chunks(BytePipe pipe, Func<string, bool> consume)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        byte[] bytes = new byte[4096];
        char[] chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        long total = 0;
        while (true)
        {
            int length = pipe.Read(bytes);
            total += length;
            int count = decoder.GetChars(bytes, 0, length, chars, 0, flush: length == 0);
            if (count != 0 && !consume(new string(chars, 0, count))) break;
            if (length == 0 || Output.PipeStopped) break;
        }
        return total;
    }

    internal static void Lines(BytePipe pipe, Func<string, bool> emit)
    {
        var pending = new StringBuilder();
        bool stopped = false;
        Chunks(pipe, chunk =>
        {
            int from = 0;
            for (int i = 0; i < chunk.Length; i++)
            {
                if (chunk[i] != '\n') continue;
                pending.Append(chunk, from, i - from);
                if (!emit(pending.ToString().TrimEnd('\r')))
                {
                    stopped = true;
                    return false;
                }
                pending.Clear();
                from = i + 1;
            }
            pending.Append(chunk, from, chunk.Length - from);
            return true;
        });
        if (!stopped && pending.Length != 0) emit(pending.ToString().TrimEnd('\r'));
    }
}

internal sealed class PipeTextWriter(BytePipe pipe)
{
    private readonly Encoder encoder = Encoding.UTF8.GetEncoder();
    private readonly byte[] buffer = new byte[4096];

    internal bool Stopped => pipe.IsWriteClosed;

    internal void Write(string text, bool line)
    {
        if (Stopped) return;
        if (Send(text, flush: false) && line) Send("\n", flush: false);
    }

    internal void Finish()
    {
        try { if (!Stopped) Send("", flush: true); }
        finally { pipe.CloseWriter(); }
    }

    internal void Close() => pipe.CloseWriter();

    private bool Send(ReadOnlySpan<char> text, bool flush)
    {
        bool completed;
        do
        {
            encoder.Convert(text, buffer, flush, out int used, out int length, out completed);
            if (length != 0 && pipe.Write(buffer.AsSpan(0, length)) != length) return false;
            text = text[used..];
        } while (!completed);
        return true;
    }
}
