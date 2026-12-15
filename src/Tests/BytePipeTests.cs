using System;
using System.Threading;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Tests;

public static partial class MainTest
{
    private static TestBlock TestBytePipe()
    {
        var block = new TestBlock("Bounded Byte Pipe");
        CurBlock = block;
        Check("Byte pipe wraps and drains before EOF", CheckBytePipeDrain);
        Check("Byte pipe transfers binary data larger than capacity", CheckBytePipeTransfer);
        Check("Closing the writer wakes an empty reader with EOF", CheckBytePipeReaderWakeup);
        Check("Early reader close wakes a full writer with a short write", CheckBytePipeWriterWakeup);
        return block;
    }

    private static bool CheckBytePipeDrain()
    {
        var pipe = new BytePipe(5);
        Span<byte> data = stackalloc byte[5];
        if (pipe.Write([0, 1, 2, 3]) != 4 || pipe.Read(data[..3]) != 3 ||
            !data[..3].SequenceEqual(new byte[] { 0, 1, 2 }) ||
            pipe.Write([4, 5, 6, 255]) != 4) return false;

        pipe.CloseWriter();
        pipe.CloseWriter();
        bool drained = pipe.Read(data) == 5 && data.SequenceEqual(new byte[] { 3, 4, 5, 6, 255 });
        return drained && pipe.Read(data) == 0 && pipe.Read(data) == 0 && pipe.Write([1]) == 0;
    }

    private static bool CheckBytePipeTransfer()
    {
        const int capacity = 4096;
        var pipe = new BytePipe(capacity);
        var data = new byte[capacity * 3 + 17];
        for (int i = 0; i < data.Length; i++) data[i] = unchecked((byte)(i * 13 + i / 31));
        int parent = PManager.CurrentPid;

        int reader = PManager.Start("pipe-reader", [], (pid, _) =>
        {
            Span<byte> chunk = stackalloc byte[347];
            int received = 0;
            try
            {
                int length;
                while ((length = pipe.Read(chunk)) != 0)
                {
                    if (length > data.Length - received ||
                        !chunk[..length].SequenceEqual(data.AsSpan(received, length))) break;
                    received += length;
                }
                PManager.Exit(pid, length == 0 && received == data.Length ? ExitStatus.Success : ExitStatus.Failure);
            }
            finally { pipe.CloseReader(); }
        }, parent, isWaited: true);

        int writer = PManager.Start("pipe-writer", [], (pid, _) =>
        {
            try { PManager.Exit(pid, pipe.Write(data) == data.Length ? ExitStatus.Success : ExitStatus.Failure); }
            finally { pipe.CloseWriter(); }
        }, parent, isWaited: true);

        if (reader <= 0) pipe.CloseReader();
        if (writer <= 0) pipe.CloseWriter();
        bool finishedReading = PManager.Wait(parent, reader, out int readStatus, timeoutMs: 2000);
        if (!finishedReading)
        {
            pipe.CloseReader();
            pipe.CloseWriter();
            PManager.Wait(parent, reader, out _, timeoutMs: 2000);
        }
        bool finishedWriting = PManager.Wait(parent, writer, out int writeStatus, timeoutMs: 2000);
        return finishedReading && readStatus == 0 && finishedWriting && writeStatus == 0;
    }

    private static bool CheckBytePipeReaderWakeup()
    {
        var pipe = new BytePipe(7);
        int parent = PManager.CurrentPid;
        int started = 0;
        int reader = PManager.Start("pipe-eof-reader", [], (pid, _) =>
        {
            Volatile.Write(ref started, 1);
            PManager.Exit(pid, pipe.Read(stackalloc byte[1]) == 0 ? ExitStatus.Success : ExitStatus.Failure);
        }, parent, isWaited: true);
        bool waited = ObservePipeWait(parent, reader, ref started);
        pipe.CloseWriter();
        bool finished = PManager.Wait(parent, reader, out int status, timeoutMs: 2000);
        return waited && finished && status == 0;
    }

    private static bool CheckBytePipeWriterWakeup()
    {
        const int capacity = 7;
        var pipe = new BytePipe(capacity);
        // Consume one byte, then let the writer fill every remaining slot.
        if (pipe.Write([42, 43]) != 2 || pipe.Read(stackalloc byte[1]) != 1) return false;
        int parent = PManager.CurrentPid;
        int started = 0;
        int writer = PManager.Start("pipe-short-writer", [], (pid, _) =>
        {
            Volatile.Write(ref started, 1);
            int accepted = pipe.Write(new byte[capacity * 2]);
            PManager.Exit(pid, accepted == capacity - 1 ? ExitStatus.Success : ExitStatus.Failure);
        }, parent, isWaited: true);

        bool waited = ObservePipeWait(parent, writer, ref started);
        pipe.CloseReader();
        pipe.CloseReader();
        bool finished = PManager.Wait(parent, writer, out int status, timeoutMs: 2000);
        return waited && finished && status == 0 && pipe.Write([42]) == 0;
    }

    private static bool ObservePipeWait(int parent, int pid, ref int started)
    {
        if (pid <= 0) return false;
        long deadline = Environment.TickCount64 + 1000;
        while (Volatile.Read(ref started) == 0 && Environment.TickCount64 < deadline)
            Thread.Sleep(1);
        return Volatile.Read(ref started) != 0 && !PManager.Wait(parent, pid, out _, timeoutMs: 40);
    }
}
