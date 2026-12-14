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
    private const int MaxConcurrentProbes = 4;

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly Lazy<HttpClient> SharedLoopbackHttp = new(CreateLoopbackHttpClient);
    public static IReadOnlyList<LocalServer> Presets { get; } = Array.AsReadOnly<LocalServer>([
        new(Studio, new($"http://127.0.0.1:{StudioPort}/v1")),
        new(Llama, new($"http://127.0.0.1:{LlamaPort}/v1")),
    ]);

    private sealed record ContextRead(Uri Endpoint, string? Model, Task<int?> Window);
    private readonly Dictionary<string, ContextRead> _context = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The discovery transport: loopback only, and never the Ollama port (Hotline does not probe or suggest it).</summary>
    public static HttpClient CreateHttpClient() => CreateClient(ConnectDiscoveryAsync);

    /// <summary>
    /// The transport for a connection the user configured: never a proxy, redirect or DNS lookup, and any loopback host
    /// (<see cref="Uri.IsLoopback"/>) and port, including one Hotline would not discover on its own.
    /// </summary>
    public static HttpClient CreateLoopbackHttpClient() => CreateClient(ConnectLoopbackAsync);

    private static HttpClient CreateClient(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        ConnectCallback = connect,
        SslOptions = new()
        {
            CertificateChainPolicy = new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
        },
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Selects the shared proxy-free transport for a loopback HTTP(S) endpoint.</summary>
    public static HttpClient HttpForEndpoint(Uri endpoint, HttpClient fallback) =>
        endpoint is { IsLoopback: true, Scheme: "http" or "https" } ? SharedLoopbackHttp.Value : fallback;

    private static ValueTask<Stream> ConnectDiscoveryAsync(SocketsHttpConnectionContext context, CancellationToken ct) =>
        context.DnsEndPoint.Port == OllamaPort
            ? throw new HttpRequestException("Unexpected local model server port.")
            : ConnectLoopbackAsync(context, ct, allowNamedLoopback: false);

    private static ValueTask<Stream> ConnectLoopbackAsync(SocketsHttpConnectionContext context, CancellationToken ct) =>
        ConnectLoopbackAsync(context, ct, allowNamedLoopback: true);

    // Resolve the loopback names here so a connection never uses DNS or a hosts-file override.
    private static async ValueTask<Stream> ConnectLoopbackAsync(SocketsHttpConnectionContext context, CancellationToken ct, bool allowNamedLoopback)
    {
        var target = context.DnsEndPoint;
        var named = target.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || allowNamedLoopback && target.Host.Equals("loopback", StringComparison.OrdinalIgnoreCase);
        var addresses = named
            ? new[] { IPAddress.IPv6Loopback, IPAddress.Loopback }
            : IPAddress.TryParse(target.Host, out var literal) && IPAddress.IsLoopback(literal)
                ? [literal]
                : throw new HttpRequestException("Expected a loopback host.");
        if (addresses.Length == 1) return await ConnectAsync(addresses[0], target.Port, ct).ConfigureAwait(false);
        // localhost: race both loopback families so an IPv4-only server never waits on a refused ::1 attempt.
        using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempts = addresses.Select(a => ConnectAsync(a, target.Port, race.Token)).ToList();
        List<Exception> failures = [];
        while (attempts.Count > 0)
        {
            var done = await Task.WhenAny(attempts).ConfigureAwait(false);
            attempts.Remove(done);
            if (done.IsCompletedSuccessfully)
            {
                await race.CancelAsync().ConfigureAwait(false);
                foreach (var loser in attempts) _ = DisposeLoserAsync(loser);
                return done.Result;
            }
            failures.Add(done.Exception?.GetBaseException() ?? new OperationCanceledException(ct));
        }
        ct.ThrowIfCancellationRequested();
        throw failures[0];
    }

    private static async Task DisposeLoserAsync(Task<Stream> attempt)
    {
        try { await (await attempt.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
        catch { }
    }

    private static async Task<Stream> ConnectAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(address, port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static IReadOnlyList<LocalServer> Plan(IEnumerable<string> extraAddresses, Action<string>? log = null, CancellationToken ct = default)
    {
        var planned = Presets.ToList();
        var endpoints = planned.Select(p => p.Endpoint.AbsoluteUri).ToHashSet(StringComparer.Ordinal);
        var rejected = 0;
        foreach (var address in extraAddresses)
        {
            if (ct.IsCancellationRequested) break;
            if (LoopbackEndpoint(address, defaultToV1: true) is not { } endpoint)
            {
                rejected++;
                continue;
            }
            if (!endpoints.Add(endpoint.AbsoluteUri)) continue;
            var addressLabel = endpoint.Authority + (endpoint.AbsolutePath == "/v1" ? "" : endpoint.AbsolutePath);
            var product = Product(endpoint, null);
            planned.Add(new(product is null ? addressLabel : $"{product} ({addressLabel})", endpoint));
        }
        // Raw URLs may contain credentials or query parameters.
        if (rejected > 0)
            log?.Invoke($"chat.localServers: ignored {rejected} entries; expected loopback HTTP(S) URLs outside port {OllamaPort}.");
        return planned;
    }

    internal static Uri? LoopbackEndpoint(string address, bool defaultToV1 = false)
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
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 && defaultToV1 ? "/v1" : path));
    }

    public async Task<IReadOnlyList<LocalServer>> DiscoverAsync(IEnumerable<string> extraAddresses, Action<string>? log = null, CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(RequestTimeout);
        var planned = Plan(extraAddresses, log, deadline.Token);
        var results = new LocalServer?[planned.Count];
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, planned.Count),
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentProbes, CancellationToken = deadline.Token },
                async (index, token) =>
                {
                    var server = planned[index];
                    var body = await ReadAsync(new Uri(server.Endpoint.AbsoluteUri + "/models"), null, token).ConfigureAwait(false);
                    if (body is not null && Parse(body, root => Property(root, "data").ValueKind == JsonValueKind.Array))
                        results[index] = server;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        return results.OfType<LocalServer>().ToArray();
    }

    public Task<int?> ContextWindowAsync(ConnectionProfile profile)
    {
        if (profile.ContextWindow is { } configured) return Task.FromResult<int?>(configured);
        // An endpoint of the wrong type must not fall back to the default port with the saved key.
        if (profile.Type != BackendType.Local || profile.EndpointHasWrongType || LoopbackEndpoint(ApiCommon.Endpoint(profile)) is not { } endpoint)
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
        var path = endpoint.AbsolutePath.TrimEnd('/');
        var prefix = path.EndsWith("/v1", StringComparison.Ordinal) ? path[..^3] : path;
        var serviceBase = endpoint.GetLeftPart(UriPartial.Authority) + prefix;
        async Task<string?> ReadMetadataAsync(string route)
        {
            using var limit = new CancellationTokenSource(RequestTimeout);
            return await ReadAsync(new Uri(serviceBase + route), key, limit.Token).ConfigureAwait(false);
        }
        async Task<int?> ReadStudioAsync() => await ReadMetadataAsync("/api/v0/models").ConfigureAwait(false) is { } body
            ? ParseStudioContext(body, model) : null;
        async Task<int?> ReadLlamaAsync() => await ReadMetadataAsync("/props").ConfigureAwait(false) is { } body
            ? ParseLlamaContext(body) : null;

        return product == Studio
            ? await ReadStudioAsync().ConfigureAwait(false) ?? await ReadLlamaAsync().ConfigureAwait(false)
            : await ReadLlamaAsync().ConfigureAwait(false) ?? await ReadStudioAsync().ConfigureAwait(false);
    }

    private async Task<string?> ReadAsync(Uri uri, string? key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        try
        {
            if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var (body, truncated) = await ApiCommon.ReadCappedAsync(response.Content, ApiCommon.MaxModelListBytes, ct).ConfigureAwait(false);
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
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return default; }
    }

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement item, string name) => Property(item, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static int? PositiveInt(JsonElement item, string name) =>
        Property(item, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var value) && value > 0 ? value : null;

    public static string? RefusedMessage(ConnectionProfile profile, HttpRequestException error)
    {
        // An endpoint of the wrong type must not fall back to the default port with the saved key.
        if (profile.Type != BackendType.Local || profile.EndpointHasWrongType || LoopbackEndpoint(ApiCommon.Endpoint(profile)) is not { } endpoint) return null;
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
