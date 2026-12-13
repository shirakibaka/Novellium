// Help.cs — help command: built-in command documentation and usage guide
using System;
using Novellium.IO;
using Novellium.Tui;

namespace Novellium.Commands;

public static class Help
{
    public static void Run(int pid, string[] args)
    {
        if (args.Length > 1)
        {
            string topic = args[1].ToLower();
            CmdEntry? entry = CmdRegistry.Get(topic);
            if (entry != null)
            {
                entry.HelpHandler();
                return;
            }

            Output.WriteLine($"help: no help topics match '{args[1]}'. Try 'help'.", ConsoleColor.Red);
            if (Novellium.Process.PManager.Get(pid) is { } process) process.BuiltinStatus = ExitStatus.Failure;
            return;
        }

        Show();
    }

    public static void Show()
    {
        bool plain = Output.HasPlainOutput;
        bool report = Output.HasCommandReport;
        if (!report)
        {
            Output.WriteLine(plain ? "Novellium Commands:" : "Novellium Commands",
                Theme.Foreground(UiRole.Heading));
            Output.WriteLine();
        }

        int maxLen = 0;
        foreach (CmdEntry cmd in CmdRegistry.GetAll())
        {
            if (cmd.Name.Length > maxLen) maxLen = cmd.Name.Length;
        }
        maxLen = Math.Max(maxLen + 2, 12);

        int width = plain ? 0 : Console.WindowWidth - (report ? 4 : 0);
        foreach (CmdEntry cmd in CmdRegistry.GetAll())
        {
            string prefix = $"  {cmd.Name.PadRight(maxLen)} ";
            if (width <= 0 || prefix.Length + cmd.Summary.Length < width)
                Output.WriteLine(prefix + cmd.Summary, Theme.Foreground(UiRole.Secondary));
            else
            {
                if (width - prefix.Length < 16)
                {
                    Output.WriteLine("  " + cmd.Name);
                    prefix = "    ";
                }
                WriteDescription(prefix, cmd.Summary, width - 1);
            }
        }

        Output.WriteLine();
        Output.WriteLine("Append '&' for background jobs. Run test in the foreground.", Theme.Foreground(UiRole.Hint));
        Output.WriteLine("Use 'help <command>' or '<command> --help' for details.", Theme.Foreground(UiRole.Hint));
    }
    private static void WriteDescription(string prefix, string description, int width)
    {
        string line = prefix;
        foreach (string word in description.Split(' '))
        {
            if (line.Length > prefix.Length && line.Length + 1 + word.Length > width)
            {
                Output.WriteLine(line, Theme.Foreground(UiRole.Secondary));
                line = new string(' ', prefix.Length);
            }
            if (line.Length > prefix.Length) line += " ";
            line += word;
        }
        Output.WriteLine(line, Theme.Foreground(UiRole.Secondary));
    }
}
