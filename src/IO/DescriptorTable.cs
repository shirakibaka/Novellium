using System;
using System.Text;
using Novellium.Process;

namespace Novellium.IO;

internal sealed class DescriptorTable
{
    private const int StandardInput = 0;
    internal const int StandardOutput = 1;
    internal const int StandardError = 2;

    private struct TextEndpoint
    {
        internal string? Input;
        internal StringBuilder? Capture;
        internal BytePipe? Reader;
        internal PipeTextWriter? Writer;
    }

    private readonly TextEndpoint[] entries = new TextEndpoint[StandardError + 1];

    internal static DescriptorTable? Current => PManager.Get(PManager.CurrentPid)?.Descriptors;

    internal string ReadInput() => entries[StandardInput].Input ?? "";

    internal StringBuilder? OutputCapture => entries[StandardOutput].Capture;

    internal StringBuilder? GetCapture(int descriptor) => entries[descriptor].Capture;

    internal PipeTextWriter? GetWriter(int descriptor) => entries[descriptor].Writer;

    internal void SetCapture(int descriptor, StringBuilder capture) =>
        entries[descriptor] = new TextEndpoint { Capture = capture };

    internal void DuplicateOutputToError() => entries[StandardError] = entries[StandardOutput];

    internal BytePipe? InputPipe => entries[StandardInput].Reader;

    internal void BindPipes(BytePipe? input, BytePipe? output)
    {
        entries[StandardInput].Reader = input;
        if (output != null) entries[StandardOutput].Writer = new PipeTextWriter(output);
    }

    internal void ClosePipes()
    {
        InputPipe?.CloseReader();
        GetWriter(StandardOutput)?.Close();
        GetWriter(StandardError)?.Close();
    }

    internal void BindText(string? input, bool captureOutput)
    {
        entries[StandardInput].Input = input;
        entries[StandardOutput].Capture = captureOutput ? new StringBuilder() : null;
    }

    internal void Clear() => Array.Clear(entries);
}
