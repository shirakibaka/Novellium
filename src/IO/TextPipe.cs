using System;
using System.Text;

namespace Novellium.IO;

// Push chunks synchronously. A filter may stop its upstream without waiting
// for another Cosmos thread to run. Only the unfinished line is retained.
internal sealed class TextPipe(TextPipe? next)
{
    [ThreadStatic] internal static TextPipe? Input;
    [ThreadStatic] internal static TextPipe? Output;
    internal Action<string>? Consume;
    internal Action? Finish;
    internal bool Closed;
    internal int Status;
    internal bool Stopped => Closed || next?.Stopped == true;

    internal void Write(string text)
    {
        if (Stopped || Consume == null) return;
        var saved = Output;
        Output = next;
        try { Consume(text); }
        finally { Output = saved; }
    }

    internal void Complete()
    {
        var saved = Output;
        Output = next;
        try { Finish?.Invoke(); }
        finally { Output = saved; }
    }

    internal void Lines(Func<string, bool> emit, Action? end = null)
    {
        var pending = new StringBuilder();
        Consume = chunk =>
        {
            int from = 0;
            for (int i = 0; i < chunk.Length; i++)
            {
                if (chunk[i] != '\n') continue;
                pending.Append(chunk, from, i - from);
                if (!emit(pending.ToString().TrimEnd('\r'))) { Closed = true; return; }
                pending.Clear();
                if (Stopped) return;
                from = i + 1;
            }
            pending.Append(chunk, from, chunk.Length - from);
        };
        Finish = () =>
        {
            if (!Stopped && pending.Length > 0) emit(pending.ToString().TrimEnd('\r'));
            end?.Invoke();
        };
    }
}
