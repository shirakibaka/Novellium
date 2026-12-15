using System;
using System.Collections.Generic;
using System.Text;

namespace Novellium.Commands;

internal readonly record struct OutputRedirect(string Operator, string Target);

internal sealed class Stage
{
    internal string[] Args = [];
    internal string? Input;
    internal readonly List<OutputRedirect> Outputs = new();
    internal bool HasRedirection => Input != null || Outputs.Count != 0;
}

internal sealed class Pipeline
{
    internal readonly List<Stage> Stages = new();
    internal string Text = "";
    internal string Operator = "";
}

internal static class ShellParser
{
    private readonly record struct Token(string Value, bool Operator, int Offset);

    private static List<Token> Lex(string input, bool operators, out string? error)
    {
        var tokens = new List<Token>();
        var word = new StringBuilder();
        char quote = '\0';
        int start = -1;
        void Flush()
        {
            if (start < 0) return;
            tokens.Add(new Token(word.ToString(), false, start));
            word.Clear();
            start = -1;
        }
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (quote != 0)
            {
                if (c == quote) quote = '\0';
                else word.Append(c);
            }
            else if (char.IsWhiteSpace(c)) Flush();
            else if (operators && c is '|' or '&' or ';' or '<' or '>')
            {
                if (c == '>' && start >= 0 && start == i - 1 && input[start] == '2')
                {
                    int descriptorOffset = start;
                    word.Clear();
                    start = -1;
                    if (i + 1 < input.Length && input[i + 1] == '&') i++;
                    tokens.Add(new Token(input[descriptorOffset..(i + 1)], true, descriptorOffset));
                    continue;
                }
                Flush();
                int at = i;
                if (c is '&' or '>' && i + 1 < input.Length && input[i + 1] == c) i++;
                tokens.Add(new Token(input[at..(i + 1)], true, at));
            }
            else
            {
                if (start < 0) start = i;
                if (c is '"' or '\'') quote = c;
                else word.Append(c);
            }
        }
        Flush();
        error = quote == 0 ? null : "unclosed quote";
        return tokens;
    }

    internal static string[] Words(string input) =>
        Lex(input, false, out _).ConvertAll(t => t.Value).ToArray();

    internal static string? Parse(string input, out List<Pipeline> commands)
    {
        commands = new();
        var tokens = Lex(input, true, out var error);
        if (error != null || tokens.Count == 0) return error;
        var pipeline = new Pipeline();
        var stage = new Stage();
        var args = new List<string>();
        int start = 0;
        for (int i = 0; i <= tokens.Count; i++)
        {
            var token = i < tokens.Count ? tokens[i] : new Token("", true, input.Length);
            if (!token.Operator) { args.Add(token.Value); continue; }
            if (token.Value is "<" or ">" or ">>" or "2>" or "2>&")
            {
                if (++i >= tokens.Count || tokens[i].Operator || tokens[i].Value.Length == 0)
                    return "missing redirection target";
                if (token.Value == "<") stage.Input = tokens[i].Value;
                else
                {
                    if (token.Value == "2>&" && tokens[i].Value != "1")
                        return "expected descriptor 1 after '2>&'";
                    stage.Outputs.Add(new OutputRedirect(token.Value, tokens[i].Value));
                }
                continue;
            }
            if (args.Count == 0) return "missing command";
            stage.Args = args.ToArray();
            pipeline.Stages.Add(stage);
            args.Clear();
            stage = new Stage();
            if (token.Value == "|") continue;
            pipeline.Text = input[start..token.Offset].Trim();
            pipeline.Operator = token.Value;
            commands.Add(pipeline);
            if (i == tokens.Count - 1 && token.Value is "&" or ";") break;
            start = token.Offset + token.Value.Length;
            pipeline = new Pipeline();
        }
        return null;
    }
}
