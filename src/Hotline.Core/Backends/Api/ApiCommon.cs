using Hotline.Core.Text.Localization;
using Hotline.Core.Chat;
using Hotline.Core.Settings;

namespace Hotline.Core.Backends.Api;

/// <summary>Shared plumbing for the HTTP API backends: endpoint, key, transport safety, SSE and error mapping.</summary>
public static partial class ApiCommon
{
    private const string RateLimited = "rate limited";

    public static string Endpoint(ConnectionProfile p) =>
        (string.IsNullOrWhiteSpace(p.Endpoint) ? ConnectionTypes.Of(p.Type).DefaultEndpoint! : p.Endpoint.Trim()).TrimEnd('/');

    /// <summary>The API key, or a NotConfigured error when the connection needs one and has none.</summary>
    public static string? Key(ConnectionProfile p, ISecretStore secrets)
    {
        var key = secrets.Get(SecretKeys.ApiKey(p.Id));
        if (string.IsNullOrEmpty(key) && !ConnectionTypes.Of(p.Type).ApiKeyOptional)
            throw new BackendException(BackendErrorKind.NotConfigured, L.F(Strings.Api_NeedKey, Name(p)));
        return string.IsNullOrEmpty(key) ? null : key;
    }

    /// <summary>A key only travels over https, or plain http to this PC (local servers).</summary>
    public static void RequireSafeTransport(ConnectionProfile p, string endpoint, string? key) =>
        ApiRequestPolicy.RequireSafeTransport(p, endpoint, key);

    public static string Name(ConnectionProfile p) => string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;
}
