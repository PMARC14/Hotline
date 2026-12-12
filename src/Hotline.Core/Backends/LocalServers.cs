using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Hotline.Core.Backends.Api;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

public sealed record LocalServer(string Name, Uri Endpoint);

/// <summary>Discovers loopback model servers and reads their optional context metadata.</summary>
public sealed class LocalServers(HttpClient http, ISecretStore? secrets = null)
{
    private const string Studio = "LM Studio";
    private const string Llama = "llama.cpp";
    private const int StudioPort = 1234;
    private const int LlamaPort = 8080;
    private const int OllamaPort = 11434;

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(500);
    public static IReadOnlyList<LocalServer> Presets { get; } = Array.AsReadOnly<LocalServer>([
        new(Studio, new($"http://127.0.0.1:{StudioPort}/v1")),
        new(Llama, new($"http://127.0.0.1:{LlamaPort}/v1")),
    ]);

    private sealed record ContextRead(Uri Endpoint, string? Model, Task<int?> Window);
    private readonly Dictionary<string, ContextRead> _context = new(StringComparer.OrdinalIgnoreCase);

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectCallback = ConnectLoopbackAsync,
        SslOptions = new()
        {
            CertificateChainPolicy = new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
        },
    });

    // Resolve localhost to loopback addresses here so discovery never uses DNS or a hosts-file override.
    private static async ValueTask<Stream> ConnectLoopbackAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var target = context.DnsEndPoint;
        if (target.Port == OllamaPort) throw new HttpRequestException("Unexpected local model server port.");
        IPAddress[] addresses = target.Host.ToLowerInvariant() switch
        {
            "127.0.0.1" => [IPAddress.Loopback],
            "::1" or "[::1]" => [IPAddress.IPv6Loopback],
            "localhost" => [IPAddress.IPv6Loopback, IPAddress.Loopback],
            _ => throw new HttpRequestException("Expected a loopback host."),
        };
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, target.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static IReadOnlyList<LocalServer> Plan(IEnumerable<string> extraAddresses, Action<string>? log = null)
    {
        var planned = Presets.ToList();
        var endpoints = planned.Select(p => p.Endpoint.AbsoluteUri).ToHashSet(StringComparer.Ordinal);
        var index = 0;
        foreach (var address in extraAddresses)
        {
            index++;
            if (LoopbackEndpoint(address) is not { } endpoint)
            {
                // Do not log the raw URL. It may contain credentials or query parameters.
                log?.Invoke($"chat.localServers entry {index} ignored: expected a loopback HTTP(S) URL outside port {OllamaPort}.");
                continue;
            }
            if (!endpoints.Add(endpoint.AbsoluteUri)) continue;
            var addressLabel = endpoint.Authority + (endpoint.AbsolutePath == "/v1" ? "" : endpoint.AbsolutePath);
            var product = Product(endpoint, null);
            planned.Add(new(product is null ? addressLabel : $"{product} ({addressLabel})", endpoint));
        }
        return planned;
    }

    internal static Uri? LoopbackEndpoint(string address)
    {
        address = address.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Port == OllamaPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            address.Contains('\\')) return null;

        // Check the literal host because Uri accepts alternate spellings such as 127.1.
        var separator = address.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0) return null;
        var authority = address[(separator + 3)..].Split('/', 2)[0];
        var hostEnd = authority.StartsWith('[') ? authority.IndexOf(']') + 1 : authority.IndexOf(':');
        var host = hostEnd < 0 ? authority : authority[..hostEnd];
        if (host.ToLowerInvariant() is not ("127.0.0.1" or "localhost" or "[::1]")) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/v1" : path));
    }

    public async Task<IReadOnlyList<LocalServer>> DiscoverAsync(IEnumerable<string> extraAddresses, Action<string>? log = null, CancellationToken ct = default)
    {
        var results = await Task.WhenAll(Plan(extraAddresses, log).Select(async server =>
        {
            var body = await ReadAsync(new Uri(server.Endpoint.AbsoluteUri + "/models"), null, ct).ConfigureAwait(false);
            return body is not null && Parse(body, root => Property(root, "data").ValueKind == JsonValueKind.Array) ? server : null;
        })).ConfigureAwait(false);
        return results.OfType<LocalServer>().ToArray();
    }

    public Task<int?> ContextWindowAsync(ConnectionProfile profile)
    {
        if (profile.ContextWindow is { } configured) return Task.FromResult<int?>(configured);
        if (profile.Type != BackendType.Local || LoopbackEndpoint(ApiCommon.Endpoint(profile)) is not { } endpoint)
            return Task.FromResult<int?>(null);
        var model = string.IsNullOrWhiteSpace(profile.Model) ? null : profile.Model.Trim();
        lock (_context)
        {
            if (_context.TryGetValue(profile.Id, out var previous) && previous.Endpoint.Equals(endpoint) && previous.Model == model &&
                (!previous.Window.IsCompleted || previous.Window.IsCompletedSuccessfully && previous.Window.Result.HasValue)) return previous.Window;
            var window = ReadContextAsync(endpoint, model, Product(endpoint, profile.Name), profile.Id);
            _context[profile.Id] = new(endpoint, model, window);
            return window;
        }
    }

    private async Task<int?> ReadContextAsync(Uri endpoint, string? model, string? product, string id)
    {
        var key = secrets?.Get(SecretKeys.ApiKey(id));
        async Task<int?> ReadStudioAsync() => await ReadAsync(new Uri(endpoint, "/api/v0/models"), key).ConfigureAwait(false) is { } body
            ? ParseStudioContext(body, model) : null;
        async Task<int?> ReadLlamaAsync() => await ReadAsync(new Uri(endpoint, "/props"), key).ConfigureAwait(false) is { } body
            ? ParseLlamaContext(body) : null;

        return product == Studio
            ? await ReadStudioAsync().ConfigureAwait(false) ?? await ReadLlamaAsync().ConfigureAwait(false)
            : await ReadLlamaAsync().ConfigureAwait(false) ?? await ReadStudioAsync().ConfigureAwait(false);
    }

    private async Task<string?> ReadAsync(Uri uri, string? key, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        try
        {
            if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var (body, truncated) = await ApiCommon.ReadCappedAsync(response.Content, ApiCommon.MaxModelListBytes, limit.Token).ConfigureAwait(false);
            return truncated ? null : body;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or FormatException) { return null; }
    }

    internal static int? ParseLlamaContext(string json) => Parse(json, root =>
        PositiveInt(Property(root, "default_generation_settings"), "n_ctx") ?? PositiveInt(root, "n_ctx"));

    internal static int? ParseStudioContext(string json, string? model) => Parse<int?>(json, root =>
    {
        var data = Property(root, "data");
        if (data.ValueKind != JsonValueKind.Array) return null;
        var models = data.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object).ToList();
        if (model is not null) return ContextLength(models.FirstOrDefault(entry => Text(entry, "id") == model));
        var loaded = models.Where(entry => Text(entry, "state") == "loaded" || PositiveInt(entry, "loaded_context_length") is not null).ToList();
        if (loaded.Count == 1) return ContextLength(loaded[0]);
        return models.Count == 1 ? ContextLength(models[0]) : null;
    });

    private static int? ContextLength(JsonElement model) => PositiveInt(model, "loaded_context_length") ?? PositiveInt(model, "max_context_length");

    private static T? Parse<T>(string json, Func<JsonElement, T> read)
    {
        try { using var doc = JsonDocument.Parse(json); return read(doc.RootElement); }
        catch (JsonException) { return default; }
    }

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement item, string name) => Property(item, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static int? PositiveInt(JsonElement item, string name) =>
        Property(item, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value) && value > 0 ? value : null;

    public static string? RefusedMessage(ConnectionProfile profile, HttpRequestException error)
    {
        if (profile.Type != BackendType.Local || LoopbackEndpoint(ApiCommon.Endpoint(profile)) is not { } endpoint) return null;
        var refused = false;
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) { refused = true; break; }
        if (!refused) return null;

        var message = Product(endpoint, profile.Name) switch
        {
            Studio => Strings.Local_StartStudio,
            Llama => Strings.Local_StartLlama,
            _ => Strings.Local_StartServer,
        };
        return L.F(message, endpoint.Authority);
    }

    private static string? Product(Uri endpoint, string? name)
    {
        if (name?.StartsWith(Studio, StringComparison.OrdinalIgnoreCase) is true) return Studio;
        if (name?.StartsWith(Llama, StringComparison.OrdinalIgnoreCase) is true) return Llama;
        return endpoint.Port switch { StudioPort => Studio, LlamaPort => Llama, _ => null };
    }
}
