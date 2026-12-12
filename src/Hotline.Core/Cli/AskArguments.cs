using Hotline.Core.Diagnostics;

namespace Hotline.Core.Cli;

public sealed record AskArguments(string Prompt, string? Connection, string? Model, IReadOnlyList<string> Files, bool Json, bool NoStream)
{
    public const string Usage = "Usage: hotline ask [--connection <name>] [--model <id>] [--file <path>]... [--json] [--no-stream] [--] <prompt...>";

    public static AskParseResult Parse(string[] args)
    {
        if (args is ["--help"] or ["ask", "--help"]) return new(ShowHelp: true);
        if (args.Length == 0) return new(Error: AskParseError.MissingCommand);
        if (args[0] != "ask") return new(Error: AskParseError.UnknownCommand, Token: args[0]);

        string? connection = null, model = null;
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 1;
        while (index < args.Length && args[index].StartsWith('-'))
        {
            var option = args[index++];
            if (option == "--") break;
            if (option is not ("--connection" or "--model" or "--file" or "--json" or "--no-stream"))
                return new(Error: AskParseError.UnknownOption, Token: option);
            if (option != "--file" && !seen.Add(option))
                return new(Error: AskParseError.DuplicateOption, Token: option);
            if (option is "--json" or "--no-stream") continue;

            if (index == args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                return new(Error: AskParseError.MissingOptionValue, Token: option);
            var value = args[index++];
            switch (option)
            {
                case "--connection": connection = value; break;
                case "--model": model = value; break;
                case "--file": files.Add(value); break;
            }
        }

        var prompt = string.Join(' ', args, index, args.Length - index);
        return string.IsNullOrWhiteSpace(prompt)
            ? new(Error: AskParseError.MissingPrompt)
            : new(new AskArguments(prompt, connection, model, files.AsReadOnly(), seen.Contains("--json"), seen.Contains("--no-stream")));
    }
}

public enum AskParseError { MissingCommand, UnknownCommand, UnknownOption, DuplicateOption, MissingOptionValue, MissingPrompt }

public sealed record AskParseResult(AskArguments? Arguments = null, AskParseError? Error = null, string? Token = null, bool ShowHelp = false)
{
    public string? Message => Error switch
    {
        AskParseError.MissingCommand => "Expected the ask command.",
        AskParseError.UnknownCommand => $"Unknown command '{LogText.Clean(Token)}'.",
        AskParseError.UnknownOption => $"Unknown option '{LogText.Clean(Token)}'.",
        AskParseError.DuplicateOption => $"Option {Token} can only be given once.",
        AskParseError.MissingOptionValue => $"Option {Token} needs a value.",
        AskParseError.MissingPrompt => "Enter a prompt.",
        _ => null,
    };
}
