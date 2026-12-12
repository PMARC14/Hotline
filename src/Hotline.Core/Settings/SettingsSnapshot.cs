using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Hotline.Core.Files;

namespace Hotline.Core.Settings;

/// <summary>The files and connection paths observed by one read.</summary>
internal sealed record SettingsSnapshot(
    ImmutableDictionary<string, SettingsFileSnapshot> Files,
    ImmutableArray<KeyValuePair<string, string>> Sources,
    ImmutableArray<string> BrokenConnections)
{
    internal static SettingsSnapshot Empty { get; } = new(
        ImmutableDictionary.Create<string, SettingsFileSnapshot>(StringComparer.Ordinal),
        [], []);
}

/// <summary>The original bytes and parsed tree of one file, including files that could not be used.</summary>
internal sealed record SettingsFileSnapshot(ImmutableArray<byte> Bytes, string Hash, JsonElement? Tree, int Version)
{
    internal string Text => Decode(Bytes.AsSpan());

    internal static SettingsFileSnapshot Capture(byte[] bytes, SettingsFileSnapshot? previous = null)
    {
        var hash = SafeFile.Hash(bytes);
        if (previous?.Hash == hash) return previous;

        JsonElement? tree = null;
        var version = 1;
        try
        {
            using var document = JsonDocument.Parse(Decode(bytes), ReadOptions);
            tree = document.RootElement.Clone();
            version = SettingsReader.ReadVersion(document.RootElement);
        }
        catch (JsonException) { }
        return new(ImmutableArray.CreateRange(bytes), hash, tree, version);
    }

    internal static readonly JsonDocumentOptions ReadOptions = new()
        { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    internal static string Decode(ReadOnlySpan<byte> bytes) =>
        Encoding.UTF8.GetString(bytes.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes);
}

/// <summary>The typed values used to calculate edits, including values already saved by this caller.</summary>
internal sealed record SettingsBaseline(
    SettingsSnapshot Snapshot, ImmutableDictionary<string, JsonElement> Models, ImmutableArray<string> Order)
{
    internal static SettingsBaseline Empty { get; } = new(SettingsSnapshot.Empty,
        ImmutableDictionary.Create<string, JsonElement>(StringComparer.OrdinalIgnoreCase), []);
}
