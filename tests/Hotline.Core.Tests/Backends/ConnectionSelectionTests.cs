using Hotline.Core.Backends;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public sealed class ConnectionSelectionTests
{
    [Theory]
    [InlineData("FIRST", "second", "FIRST")]
    [InlineData(null, "SECOND", "second")]
    [InlineData("removed", "second", "second")]
    [InlineData("removed", "missing", "first")]
    public void Keeps_a_valid_selection_or_falls_back_to_the_default_then_the_first(
        string? selected, string defaultId, string expected)
    {
        var chat = new ChatSettings { DefaultBackend = defaultId };
        chat.Connections.Clear();
        chat.Connections.AddRange([new() { Id = "first" }, new() { Id = "second" }]);

        Assert.Equal(expected, ConnectionSelection.Resolve(chat, selected));
    }

    [Fact]
    public void An_empty_list_has_no_selection()
    {
        var chat = new ChatSettings { DefaultBackend = "removed" };
        chat.Connections.Clear();

        Assert.Null(ConnectionSelection.Resolve(chat, "removed"));
    }
}
