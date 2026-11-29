using System.Text.RegularExpressions;
using Hotline.Core.Platform;
using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Activation;

/// <summary>
/// An App Action launch (Click to Do, the Windows action catalog, or any app): hotline-action://ask or
/// hotline-action://run/&lt;quick action&gt;, with the content as inputs ("text", "image") or, for a plain launch, in
/// the query. Quick actions run at once only when Windows itself is the caller — any app can launch a URI.
/// </summary>
public sealed partial record AppActionRequest(string? QuickAction, string? Text, string? ImagePath, bool FromWindows)
{
    public const string Scheme = "hotline-action";
    public const int MaxTextChars = 50_000;

    /// <summary>Packages that are part of Windows end with this publisher id.</summary>
    private const string WindowsPublisherId = "_cw5n1h2txyewy";

    public bool ProtocolForResults { get; init; }
    public bool HasInputText { get; init; }
    public bool AutoSend => QuickAction is not null && FromWindows && ProtocolForResults && HasInputText;

    public string DraftAfter(string draft) => QuickAction is { } name && (draft.Length == 0 || FromWindows && string.IsNullOrWhiteSpace(draft))
        ? $"/{name}" : draft;

    public Attachment? TextAttachment() => SelectionAttachment.Create(Text, null) is { } attachment
        ? FromWindows ? attachment : attachment with { Name = Strings.Attach_FromLink }
        : null;

    public static AppActionRequest? Parse(Uri? uri, IReadOnlyDictionary<string, string>? inputs, string? callerPackageFamily, bool protocolForResults = false)
    {
        if (uri is null || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        string? quickAction = null;
        if (string.Equals(uri.Host, "run", StringComparison.OrdinalIgnoreCase))
        {
            var name = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
            if (!SafeName().IsMatch(name)) return null;
            quickAction = name;
        }
        else if (!string.Equals(uri.Host, "ask", StringComparison.OrdinalIgnoreCase)) return null;

        // Added one by one: "text" and "Text" among the inputs must not throw (a case-insensitive copy would).
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in inputs ?? new Dictionary<string, string>()) values.TryAdd(key, value);
        var hasInputText = values.TryGetValue("text", out var inputText) && !string.IsNullOrWhiteSpace(inputText);
        foreach (var (key, value) in UriQuery.Pairs(uri.Query)) values.TryAdd(key, value);
        var text = values.TryGetValue("text", out var t) && !string.IsNullOrWhiteSpace(t) ? (t.Length > MaxTextChars ? t[..MaxTextChars] : t) : null;
        var fromWindows = IsWindowsCaller(callerPackageFamily);
        // A path in the link would let any web page attach (or point Windows at) a file: images come only from the
        // inputs Windows itself hands over.
        var image = inputs is not null && inputs.TryGetValue("image", out var i) ? i : null;
        var wantedImage = image is not null || values.ContainsKey("image");
        if (!fromWindows || image is null || !IsSafeLocalImagePath(image)) image = null;
        if (wantedImage && image is null) return null; // an image we won't open: ignore the launch
        if (text is null && image is null) return null;
        return new AppActionRequest(quickAction, text, image, fromWindows)
        { ProtocolForResults = protocolForResults, HasInputText = hasInputText };
    }

    public static bool IsWindowsCaller(string? callerPackageFamily) =>
        callerPackageFamily?.EndsWith(WindowsPublisherId, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Only a .png/.jpg/.jpeg on a local drive letter: no network or device paths (in any mix of slashes), no
    /// relative paths, nothing executable. Checked before the file is touched.
    /// </summary>
    public static bool IsSafeLocalImagePath(string? path)
    {
        if (path is null || !SafeDirectory.IsLocal(path) || Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) return false;
        try { return new DriveInfo(path[..1]).DriveType != DriveType.Network; } // a mapped share is a network path too
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"^[\w\-]+\z")]
    private static partial Regex SafeName();
}
