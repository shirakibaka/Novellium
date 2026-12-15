// Output.cs — Thread-safe console I/O and formatted diagnostic logging
using System;
using System.Text;
using Novellium.Services;
using Novellium.Tui;

namespace Novellium.IO;

public static class Output
{
    private static readonly object Lock = new();
    private static bool IsCapturing = false;
    private static readonly StringBuilder CapturedBuffer = new();

    [ThreadStatic]
    private static CommandReport? report;

    internal static bool HasCommandReport => report != null;

    internal static void BeginReport(string title)
    {
        int width = Console.WindowWidth - 1;
        int height = Console.WindowHeight;
        if (width >= 28 && height >= 9) report = new CommandReport(title, width, height);
    }

    internal static void EndReport()
    {
        CommandReport? completed = report;
        report = null;
        completed?.Finish();
    }

    internal static void WriteReportPart(string text, bool line, ConsoleColor? color) =>
        WriteConsole(text, line, color, direct: false);

    public static string GetStdin() => DescriptorTable.Current?.ReadInput() ?? string.Empty;

    public static void StartCapture()
    {
        lock (Lock)
        {
            CapturedBuffer.Clear();
            IsCapturing = true;
        }
    }

    public static string StopCapture()
    {
        lock (Lock)
        {
            IsCapturing = false;
            string text = CapturedBuffer.ToString();
            CapturedBuffer.Clear();
            return text;
        }
    }

    public static bool IsCaptureActive
    {
        get { lock (Lock) return IsCapturing; }
    }

    private static int fullscreenOwner;
    private static readonly char[] Deferred = new char[4096];
    private static int deferredStart, deferredCount;
    private static bool deferredOverflow;

    internal static bool TryBeginFullscreen(int pid)
    {
        lock (Lock)
        {
            if (fullscreenOwner != 0 || IsCapturing || pid <= 0) return false;
            fullscreenOwner = pid;
            return true;
        }
    }

    internal static void EndFullscreen(int pid)
    {
        lock (Lock)
        {
            if (fullscreenOwner != pid) return;
            fullscreenOwner = 0;
            try
            {
                if (deferredOverflow)
                    Console.WriteLine("[WARN] Some background output was omitted.");
                if (deferredCount == 0) return;
                int first = Math.Min(deferredCount, Deferred.Length - deferredStart);
                Console.Write(new string(Deferred, deferredStart, first));
                if (first < deferredCount)
                    Console.Write(new string(Deferred, 0, deferredCount - first));
                if (Deferred[(deferredStart + deferredCount - 1) % Deferred.Length] != '\n')
                    Console.WriteLine();
            }
            finally
            {
                deferredStart = deferredCount = 0;
                deferredOverflow = false;
            }
        }
    }

    private static void Defer(char value)
    {
        if (deferredCount == Deferred.Length)
        {
            deferredStart = (deferredStart + 1) % Deferred.Length;
            deferredCount--;
            deferredOverflow = true;
        }
        Deferred[(deferredStart + deferredCount++) % Deferred.Length] = value;
    }

    internal static void WritePanic(string text)
    {
        lock (Lock)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine(text);
        }
    }

    private static bool HasBoundOutput
    {
        get
        {
            var descriptors = DescriptorTable.Current;
            return descriptors?.GetWriter(DescriptorTable.StandardOutput) != null || descriptors?.OutputCapture != null;
        }
    }

    internal static bool HasPlainOutput => HasBoundOutput || IsCaptureActive;

    internal static bool PipeStopped =>
        DescriptorTable.Current?.GetWriter(DescriptorTable.StandardOutput)?.Stopped == true;

    public static void WriteDirect(string text, ConsoleColor? color = null) =>
        WriteConsole(text, false, color, direct: true);

    public static void WriteDirectLine(string text = "", ConsoleColor? color = null) =>
        WriteConsole(text, true, color, direct: true);

    public static void Write(string text) => WriteRouted(text, false);
    public static void WriteLine(string text) => WriteRouted(text, true);
    public static void WriteLine() => WriteRouted("", true);
    public static void Write(string text, ConsoleColor color) => WriteRouted(text, false, color);
    public static void WriteLine(string text, ConsoleColor color) => WriteRouted(text, true, color);

    public static void WriteErrorLine(string text, ConsoleColor color = ConsoleColor.Red) =>
        WriteRouted(text, true, color, DescriptorTable.StandardError);

    private static void WriteRouted(string text, bool line, ConsoleColor? color = null,
        int descriptor = DescriptorTable.StandardOutput)
    {
        var descriptors = DescriptorTable.Current;
        if (descriptors?.GetWriter(descriptor) is { } writer)
        {
            writer.Write(text, line);
            return;
        }
        if (descriptors?.GetCapture(descriptor) is { } buffer)
        {
            lock (buffer)
            {
                buffer.Append(text);
                if (line) buffer.AppendLine();
            }
            return;
        }
        if (report != null) report.Write(text, line, color);
        else WriteConsole(text, line, color, direct: false);
    }

    private static void WriteConsole(string text, bool line, ConsoleColor? color, bool direct)
    {
        lock (Lock)
        {
            if (!direct && IsCapturing)
            {
                CapturedBuffer.Append(text);
                if (line) CapturedBuffer.AppendLine();
                return;
            }
            if (fullscreenOwner != 0)
            {
                foreach (char value in text) Defer(value);
                if (line) Defer('\n');
                return;
            }
            if (!color.HasValue)
            {
                if (line) Console.WriteLine(text);
                else Console.Write(text);
                return;
            }
            ConsoleColor previous = Console.ForegroundColor;
            try
            {
                Console.ForegroundColor = color.Value;
                if (line) Console.WriteLine(text);
                else Console.Write(text);
            }
            finally { Console.ForegroundColor = previous; }
        }
    }

    public static void ResetColor()
    {
        lock (Lock) { if (fullscreenOwner == 0) Console.ResetColor(); }
    }

    public static void Clear()
    {
        if (HasBoundOutput) return;

        lock (Lock)
        {
            if (!IsCapturing && fullscreenOwner == 0) Console.Clear();
        }
    }

    public static void WriteTag(string tag, ConsoleColor tagColor, string text, ConsoleColor? textColor = null)
        => WriteTag(tag, tagColor, text, textColor, DescriptorTable.StandardOutput);

    internal static void WriteErrorTag(string tag, ConsoleColor tagColor, string text)
        => WriteTag(tag, tagColor, text, null, DescriptorTable.StandardError);

    private static void WriteTag(string tag, ConsoleColor tagColor, string text, ConsoleColor? textColor, int descriptor)
    {
        var descriptors = DescriptorTable.Current;
        if (descriptors?.GetCapture(descriptor) != null || descriptors?.GetWriter(descriptor) != null)
        {
            WriteRouted($"[{tag}] {text}\n", false, descriptor: descriptor);
            return;
        }

        lock (Lock)
        {
            if (IsCapturing)
            {
                CapturedBuffer.AppendLine($"[{tag}] {text}");
                return;
            }

            if (fullscreenOwner != 0)
            {
                foreach (char value in $"[{tag}] {text}") Defer(value);
                Defer('\n');
                return;
            }

            ConsoleColor prev = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write("[");
            Console.ForegroundColor = tagColor;
            Console.Write(tag);
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write("] ");
            if (textColor.HasValue) Console.ForegroundColor = textColor.Value;
            Console.WriteLine(text);
            Console.ForegroundColor = prev;
        }
    }

}

public static class OutputInfo
{
    public static void Ok(string text)
    {
        Output.WriteTag("OK", ConsoleColor.Green, text);
        Syslogd.Log(LogLevel.Ok, "system", text);
    }

    public static void Error(string text)
    {
        Output.WriteErrorTag("ERROR", ConsoleColor.Red, text);
        Syslogd.Log(LogLevel.Error, "system", text);
    }

    public static void Warning(string text)
    {
        Output.WriteTag("WARNING", ConsoleColor.Yellow, text);
        Syslogd.Log(LogLevel.Warning, "system", text);
    }

    public static void Info(string text)
    {
        Output.WriteTag("INFO", ConsoleColor.Cyan, text);
        Syslogd.Log(LogLevel.Info, "system", text);
    }

    public static void Debug(string text)
    {
        Output.WriteTag("DEBUG", ConsoleColor.Magenta, text);
        Syslogd.Log(LogLevel.Debug, "system", text);
    }

    public static void Custom(string title, string text, ConsoleColor titleColor, ConsoleColor textColor)
        => Output.WriteTag(title, titleColor, text, textColor);

    public static void Test(bool passed, string text)
        => Output.WriteTag(passed ? "PASS" : "FAIL", passed ? ConsoleColor.Green : ConsoleColor.Red, text);
}
