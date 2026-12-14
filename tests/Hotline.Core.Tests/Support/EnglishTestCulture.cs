using System.Globalization;
using System.Runtime.CompilerServices;

namespace Hotline.Core.Tests;

/// <summary>The tests compare English messages: run them in English whatever the machine's language.</summary>
internal static class EnglishTestCulture
{
    [ModuleInitializer]
    internal static void Pin()
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = en;
        CultureInfo.DefaultThreadCurrentCulture = en;
        CultureInfo.CurrentUICulture = en;
        CultureInfo.CurrentCulture = en;
    }
}
