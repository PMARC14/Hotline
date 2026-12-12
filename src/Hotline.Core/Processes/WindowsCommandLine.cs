using System.Text;

namespace Hotline.Core.Processes;

/// <summary>Builds the command line Windows parses, with the executable quoted as in Process.Start.</summary>
public static class WindowsCommandLine
{
    public static string Build(string exe, IEnumerable<string> args)
    {
        var line = new StringBuilder();
        line.Append('"').Append(exe.Trim('"')).Append('"');
        foreach (var arg in args) AppendArgument(line.Append(' '), arg);
        return line.ToString();
    }

    private static void AppendArgument(StringBuilder line, string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            line.Append(arg);
            return;
        }

        line.Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Double backslashes before a quote and escape the quote itself.
            line.Append('\\', c == '"' ? 2 * backslashes + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        line.Append('\\', 2 * backslashes).Append('"');
    }
}

/// <summary>Formats a Windows command line using the shared serializer.</summary>
public static class CommandLine
{
    public static string Build(string exe, IEnumerable<string> args) => WindowsCommandLine.Build(exe, args);
}
