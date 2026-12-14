using Hotline.Core.Cli;

namespace Hotline.Core.Tests.Cli;

public sealed class AskArgumentsTests
{
    [Fact]
    public void Parses_options_repeated_files_and_prompt_words()
    {
        var result = AskArguments.Parse(["ask", "--connection", "Local model", "--model", "m1",
            "--file", "one.txt", "--file", "two words.md", "--json", "--no-stream", "review", "this", "--flag"]);

        Assert.Null(result.Error);
        var arguments = Assert.IsType<AskArguments>(result.Arguments);
        Assert.Equal("Local model", arguments.Connection);
        Assert.Equal("m1", arguments.Model);
        Assert.Equal(["one.txt", "two words.md"], arguments.Files);
        Assert.Equal("review this --flag", arguments.Prompt);
        Assert.True(arguments.Json);
        Assert.True(arguments.NoStream);
    }

    [Fact]
    public void Double_dash_starts_the_prompt()
    {
        Assert.Equal("--literal question", AskArguments.Parse(["ask", "--", "--literal", "question"]).Arguments?.Prompt);
        Assert.Equal("-literal", AskArguments.Parse(["ask", "--", "-literal"]).Arguments?.Prompt);
    }

    [Theory]
    [InlineData(AskParseError.MissingCommand)]
    [InlineData(AskParseError.UnknownCommand, "send", "question")]
    [InlineData(AskParseError.UnknownOption, "ask", "--save", "question")]
    [InlineData(AskParseError.MissingOptionValue, "ask", "--file")]
    [InlineData(AskParseError.MissingOptionValue, "ask", "--model", "--json", "question")]
    [InlineData(AskParseError.MissingOptionValue, "ask", "--connection", " ", "question")]
    [InlineData(AskParseError.DuplicateOption, "ask", "--json", "--json", "question")]
    [InlineData(AskParseError.MissingPrompt, "ask", " ")]
    [InlineData(AskParseError.MissingPrompt, "ask", "--no-stream")]
    public void Invalid_arguments_return_typed_errors(AskParseError error, params string[] args)
    {
        var result = AskArguments.Parse(args);
        Assert.Equal(error, result.Error);
        Assert.Null(result.Arguments);
        Assert.False(result.ShowHelp);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void Standalone_help_has_no_error_or_turn()
    {
        Assert.True(AskArguments.Parse(["--help"]).ShowHelp);
        var result = AskArguments.Parse(["ask", "--help"]);
        Assert.True(result.ShowHelp);
        Assert.Null(result.Error);
        Assert.Null(result.Arguments);
    }
}
