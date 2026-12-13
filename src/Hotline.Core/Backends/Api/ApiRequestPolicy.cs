using System.Diagnostics.CodeAnalysis;
using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends.Api;

/// <summary>Destination, credential and attachment rules for API requests.</summary>
internal static class ApiRequestPolicy
{
    /// <summary>
    /// A saved endpoint that is not text must stop the request: Endpoint() would fall back to the type's public default
    /// and send the key and prompt there. Call before reading the key.
    /// </summary>
    public static void RequireTextEndpoint(ConnectionProfile p)
    {
        if (p.EndpointHasWrongType)
            throw new BackendException(BackendErrorKind.NotConfigured, L.F(Strings.Api_BadEndpoint, ApiCommon.Name(p), "(not text)"));
    }

    /// <summary>A key only travels over https, or plain http to this PC (local servers).</summary>
    public static void RequireSafeTransport(ConnectionProfile p, string endpoint, string? key)
    {
        // Checked even without a key: a hand-edited endpoint must fail as a normal error, not as a UriFormatException later.
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new BackendException(BackendErrorKind.NotConfigured, L.F(Strings.Api_BadEndpoint, ApiCommon.Name(p), endpoint));
        if (key is null) return;
        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
            throw new BackendException(BackendErrorKind.NotConfigured,
                L.F(Strings.Api_PlainHttp, ApiCommon.Name(p), uri.Host));
    }

    public static BackendException StreamError(ConnectionProfile p, string data, string? key) =>
        new(BackendErrorKind.Failed, $"{ApiCommon.Name(p)}: {RedactApiKey(ApiCommon.ErrorMessage(data), key)}");

    /// <summary>The request's own key taken out of a provider's message. Not for short placeholder keys a local server accepts
    /// ("x", "none", "lm-studio"): replacing those would garble ordinary words.</summary>
    [return: NotNullIfNotNull(nameof(message))]
    public static string? RedactApiKey(string? message, string? key) =>
        key is not { Length: >= MinRedactedKeyLength } ? message : message?.Replace(key, "[redacted]", StringComparison.Ordinal);

    private const int MinRedactedKeyLength = 12;

    public readonly record struct Image(string MimeType, byte[] Data)
    {
        public string Base64 => Convert.ToBase64String(Data);
    }
    /// <summary>A PDF sent whole (Base64 only when the provider builds its request).</summary>
    public readonly record struct Document(string Name, string MimeType, byte[] Data)
    {
        public string Base64 => Convert.ToBase64String(Data);
    }
    public readonly record struct Message(ChatRole Role, string Text, IReadOnlyList<Image> Images, IReadOnlyList<Document> Documents);

    /// <summary>
    /// The request's messages. PDFs are kept newest first while their running total stays within <paramref name="maxDocumentBytes"/>
    /// (a request is capped near 20-32 MB); an older one is dropped and its message says so.
    /// </summary>
    public static IEnumerable<Message> PrepareConversation(IReadOnlyList<ChatMessage> conversation, long maxDocumentBytes = 20 * 1024 * 1024)
    {
        var messages = ApiCommon.Alternating(conversation);
        var dropped = new HashSet<Attachment>(ReferenceEqualityComparer.Instance);
        long total = 0;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role != ChatRole.User) continue;
            foreach (var doc in messages[i].Attachments.Where(a => a.Kind == AttachmentKind.Document).Reverse())
            {
                if (total + doc.Data.LongLength <= maxDocumentBytes) total += doc.Data.LongLength;
                else dropped.Add(doc);
            }
        }
        foreach (var message in messages)
        {
            var text = WithTextFiles(message);
            Image[] images = message.Role == ChatRole.User
                ? message.Attachments.Where(a => a.Kind == AttachmentKind.Image)
                    .Select(a => new Image(a.MimeType, a.Data)).ToArray()
                : [];
            var documents = message.Role == ChatRole.User
                ? message.Attachments.Where(a => a.Kind == AttachmentKind.Document).ToArray()
                : [];
            foreach (var doc in documents.Where(dropped.Contains))
                text += (text.Length > 0 ? "\n" : "") + $"[PDF {doc.Name} not resent: earlier attachment]";
            yield return new Message(message.Role, text, images,
                documents.Where(d => !dropped.Contains(d)).Select(a => new Document(a.Name, a.MimeType, a.Data)).ToArray());
        }
    }

    public static string WithTextFiles(ChatMessage m)
    {
        var files = m.Attachments.Where(a => a.Kind == AttachmentKind.Text).ToList();
        if (files.Count == 0) return m.Text;
        var sb = new StringBuilder();
        foreach (var f in files) sb.Append(AttachedFileText.Wrap(f.Name, f.AsText()));
        sb.Append(m.Text.Length > 0 ? m.Text : "Please look at the attachment(s).");
        return sb.ToString();
    }
}
