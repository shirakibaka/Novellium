// Novsh.cs — novsh interactive shell command line interpreter
using System;
using System.Text;
using System.Threading;
using Novellium.IO;
using Novellium.Process;

namespace Novellium.Commands;

public static class Novsh
{
    public static void Run(int pid, string[] args)
    {
        while (!PManager.IsKillReq(pid))
        {
            string? input = ReadLine(pid);
            if (input == null || PManager.IsKillReq(pid)) break;
            if (string.IsNullOrWhiteSpace(input)) continue;

            int status = CManager.Execute(input, pid, interactive: true);
#if TEST_REPORTING
            if (input == "test" || input.StartsWith("test ")) TestReport.Emit($"exit {status}");
            else if (input.StartsWith("wait ")) TestReport.Emit($"wait exit {status}");
#endif
        }
    }

    private static string? ReadLine(int pid)
    {
        JManager.Update(pid);

        WritePrompt();
        TestReport.Emit("ready");

        StringBuilder sb = new();
        while (!PManager.IsKillReq(pid))
        {
            if (Console.KeyAvailable)
            {
                ConsoleKeyInfo k = Console.ReadKey(true);
                if (k.Key == ConsoleKey.Enter)
                {
                    Output.WriteLine();
                    return sb.ToString();
                }

                if (k.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Length--;
                        Output.Write("\b \b");
                    }
                    continue;
                }

                if (k.KeyChar != '\0' && !char.IsControl(k.KeyChar))
                {
                    sb.Append(k.KeyChar);
                    Output.Write(k.KeyChar.ToString());
                }
            }
            else
            {
                if (JManager.Update(pid, separateFromPrompt: true) > 0)
                {
                    WritePrompt();
                    if (sb.Length > 0) Output.Write(sb.ToString());
                }
                Thread.Sleep(20);
            }
        }
        return null;
    }

    private static void WritePrompt()
    {
        Output.Write("root:", ConsoleColor.Gray);
        Output.Write("~" + CManager.CurrentDirectory, ConsoleColor.Cyan);
        Output.Write(" $ ", ConsoleColor.White);
    }
}
