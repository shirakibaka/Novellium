using System;
using System.Threading;

namespace Novellium.IO;

internal sealed class BytePipe
{
    private readonly object gate = new();
    private readonly byte[] buffer;
    private int head;
    private int tail;
    private int count;
    private volatile bool readerClosed;
    private volatile bool writerClosed;
    private bool readerWaiting;
    private bool writerWaiting;

    internal BytePipe(int capacity = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        buffer = new byte[capacity];
    }

    internal bool IsWriteClosed => readerClosed || writerClosed;
    internal bool IsReaderWaiting => Volatile.Read(ref readerWaiting);
    internal bool IsWriterWaiting => Volatile.Read(ref writerWaiting);

    // A nonempty read returns zero after EOF or cancellation of the read end.
    internal int Read(Span<byte> destination)
    {
        lock (gate)
        {
            if (destination.IsEmpty) return 0;
            while (count == 0 && !writerClosed && !readerClosed)
                WaitForPeer(ref readerWaiting);
            if (count == 0) return 0;

            int length = Math.Min(destination.Length, count);
            int first = Math.Min(length, buffer.Length - head);
            buffer.AsSpan(head, first).CopyTo(destination);
            buffer.AsSpan(0, length - first).CopyTo(destination[first..]);
            head = (int)(((long)head + length) % buffer.Length);
            bool wasFull = count == buffer.Length;
            count -= length;
            if (wasFull) Monitor.PulseAll(gate);
            return length;
        }
    }

    // A short write reports how many bytes were accepted before an end closed.
    internal int Write(ReadOnlySpan<byte> source)
    {
        int written = 0;
        lock (gate)
        {
            while (written < source.Length)
            {
                while (count == buffer.Length && !readerClosed && !writerClosed)
                    WaitForPeer(ref writerWaiting);
                if (readerClosed || writerClosed) break;

                int length = Math.Min(source.Length - written, buffer.Length - count);
                int first = Math.Min(length, buffer.Length - tail);
                source.Slice(written, first).CopyTo(buffer.AsSpan(tail));
                source.Slice(written + first, length - first).CopyTo(buffer);
                tail = (int)(((long)tail + length) % buffer.Length);
                bool wasEmpty = count == 0;
                count += length;
                written += length;
                if (wasEmpty) Monitor.PulseAll(gate);
            }
        }
        return written;
    }

    private void WaitForPeer(ref bool waiting)
    {
        Volatile.Write(ref waiting, true);
        try { Monitor.Wait(gate); }
        finally { Volatile.Write(ref waiting, false); }
    }

    internal void CloseReader()
    {
        lock (gate)
        {
            readerClosed = true;
            count = 0;
            Monitor.PulseAll(gate);
        }
    }

    internal void CloseWriter()
    {
        lock (gate)
        {
            writerClosed = true;
            Monitor.PulseAll(gate);
        }
    }
}
