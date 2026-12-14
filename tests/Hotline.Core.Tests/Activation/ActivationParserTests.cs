using System.Diagnostics;
using Hotline.Core.Activation;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Platform;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Theming;

namespace Hotline.Core.Tests.Activation;

public class ActivationParserTests
{
    [Theory]
    [InlineData("hotline://key?state=Tap", KeyEvent.Tap)]
    [InlineData("hotline://key?state=Down", KeyEvent.HoldStart)]
    [InlineData("hotline://key?state=Up", KeyEvent.HoldStop)]
    [InlineData("HOTLINE://key?STATE=tap", KeyEvent.Tap)]
    [InlineData("hotline://key?foo=1&state=Up", KeyEvent.HoldStop)]
    [InlineData("hotline://key?x=1&state=ta%70", KeyEvent.Tap)] // percent escapes are read
    [InlineData("hotline://key", null)]
    [InlineData("hotline://key?state=Wiggle", null)]
    [InlineData("hotline://key?state=", null)]
    [InlineData("https://key?state=Tap", null)]
    // Only the key host carries a state; the host is case-insensitive.
    [InlineData("hotline://settings?state=tap", null)]
    [InlineData("hotline://tray?state=Down", null)]
    [InlineData("hotline://open?state=up", null)]
    [InlineData("hotline://KEY?state=tap", KeyEvent.Tap)]
    public void ParseUri_maps_known_states_and_ignores_unknown_input(string uri, KeyEvent? expected)
        => Assert.Equal(expected, ActivationParser.ParseUri(new Uri(uri)));

    [Fact]
    public void ParseUri_returns_null_for_null()
        => Assert.Null(ActivationParser.ParseUri(null));

    [Theory]
    [InlineData(0u, KeyEvent.Tap)]
    [InlineData(1u, KeyEvent.HoldStart)]
    [InlineData(2u, KeyEvent.HoldStop)]
    [InlineData(7u, null)]
    public void ParseFastPath_maps_manifest_wparams_and_ignores_unknown(uint wParam, KeyEvent? expected)
        => Assert.Equal(expected, ActivationParser.ParseFastPath(wParam));

}
