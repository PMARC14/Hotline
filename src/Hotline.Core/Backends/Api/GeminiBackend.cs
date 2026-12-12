using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Tools;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends.Api;

/// <summary>
/// The Gemini API (Google AI Studio key): models/{model}:streamGenerateContent with server-sent events. Stateless;
/// the whole conversation (with inline images) is sent each turn. Thought parts are not shown. With Tool use on,
/// Hotline's MCP tools are offered as function declarations; the model's parts are echoed back unchanged (they may
/// carry thought signatures) followed by the function responses.
/// </summary>
public sealed partial class GeminiBackend(ConnectionProfile profile, HttpClient http, ISecretStore secrets, Func<ConnectionProfile, string> systemPrompt,
    FileLog log, IToolHost? tools = null) : IChatBackend
{
    public string Id => profile.Id;
    public string DisplayName => profile.Name;
    public BackendCapabilities Capabilities => new(Images: ConnectionTypes.TakesImages(profile), TextFiles: true);

    public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
    {
        var endpoint = ApiCommon.Endpoint(profile);
        if (string.IsNullOrWhiteSpace(profile.Model))
            throw new BackendException(BackendErrorKind.NotConfigured, L.F(Strings.Api_PickModel, ApiCommon.Name(profile)));
        var key = ApiCommon.Key(profile, secrets);
        ApiCommon.RequireSafeTransport(profile, endpoint, key);
        var model = profile.Model.Trim();
        if (model.StartsWith("models/", StringComparison.Ordinal)) model = model[7..];

        var offered = await ToolLoop.ToolsFor(profile, tools, ct);
        var contents = Contents(conversation);
        int? used = null; // the last request's context use (usageMetadata.totalTokenCount: the prompt and the answer)
        for (var round = 0; ; round++)
        {
            var modelParts = new JsonArray();
            var calls = new List<(string Name, string? Id, JsonElement Args)>();
            string? finishReason = null;
            HttpResponseMessage? sent = null;
            await foreach (var step in ApiCommon.SendWithRetriesAsync(http, () => Request(endpoint, model, key, contents, offered), profile, ct))
                if (step.Status is { } note) yield return ChatDelta.StatusNote(note);
                else sent = step.Response;
            using (var response = sent!)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                await foreach (var data in ApiCommon.SseData(stream, ct, name: ApiCommon.Name(profile)))
                {
                    JsonDocument doc;
                    try { doc = JsonDocument.Parse(data); }
                    catch (JsonException) { continue; }
                    using var chunk = doc;
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue; // a proxy's odd chunk
                    if (root.TryGetProperty("error", out _))
                        throw new BackendException(BackendErrorKind.Failed, $"{ApiCommon.Name(profile)}: {ApiCommon.RedactApiKey(ApiCommon.ErrorMessage(data), key)}");
                    if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.ValueKind == JsonValueKind.Object
                        && Str(feedback, "blockReason") is { } reason)
                        throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Api_Blocked, ApiCommon.Name(profile), ApiCommon.RedactApiKey(reason, key)));
                    if (root.TryGetProperty("usageMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                        && meta.TryGetProperty("totalTokenCount", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count) && count >= 0)
                        used = count;
                    if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array
                        || candidates.GetArrayLength() == 0 || candidates[0].ValueKind != JsonValueKind.Object) continue;
                    var candidate = candidates[0];
                    if (candidate.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object
                        && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                        foreach (var part in parts.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
                        {
                            modelParts.Add(JsonNode.Parse(part.GetRawText()));
                            if (part.TryGetProperty("functionCall", out var fc) && fc.ValueKind == JsonValueKind.Object)
                            {
                                var name = Str(fc, "name") ?? "";
                                var id = Str(fc, "id");
                                var args = fc.TryGetProperty("args", out var a) ? a.Clone() : JsonDocument.Parse("{}").RootElement;
                                calls.Add((name, id, args));
                                continue;
                            }
                            if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                            if (Str(part, "text") is { Length: > 0 } piece) yield return new ChatDelta(piece);
                        }
                    var stopReason = Str(candidate, "finishReason");
                    if (stopReason is not null) finishReason = stopReason;
                    // A cut-off answer is shown as far as it got, but a function call from one must not run (its arguments may be partial).
                    if (stopReason is "SAFETY" or "RECITATION" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "MALFORMED_FUNCTION_CALL"
                        || stopReason is "MAX_TOKENS" && calls.Count > 0)
                        throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Api_StoppedAnswer, ApiCommon.Name(profile), stopReason));
                }
            }

            if (calls.Count == 0)
            {
                if (finishReason is null)
                    yield return ChatDelta.StatusNote(Strings.Api_AnswerCutOff);
                if (finishReason == "MAX_TOKENS")
                    yield return ChatDelta.StatusNote(L.F(Strings.Api_StoppedAnswer, ApiCommon.Name(profile), finishReason));
                if (used is { } tokens) yield return new ChatDelta("", Usage: new TokenUsage(tokens, null));
                yield break;
            }
            if (finishReason != "STOP")
                throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Api_StoppedAnswer, ApiCommon.Name(profile), finishReason ?? "EOF"));
            if (offered.Count == 0)
            {
                if (used is { } tokens) yield return new ChatDelta("", Usage: new TokenUsage(tokens, null));
                yield break;
            }
            contents.Add(new JsonObject { ["role"] = "model", ["parts"] = modelParts });
            var responses = new JsonArray();
            foreach (var (name, id, args) in calls)
            {
                yield return new ChatDelta(ToolLoop.Note(offered, name));
                var result = await ToolLoop.CallAsync(tools!, offered, name, args.GetRawText(), ct);
                if (result.IsError) yield return new ChatDelta(ToolLoop.Failed(result));
                var fr = new JsonObject
                {
                    ["name"] = name,
                    ["response"] = result.IsError ? new JsonObject { ["error"] = ToolLoop.ResultText(result) } : new JsonObject { ["content"] = ToolLoop.ResultText(result) },
                };
                if (id is not null) fr["id"] = id;
                responses.Add(new JsonObject { ["functionResponse"] = fr });
            }
            contents.Add(new JsonObject { ["role"] = "user", ["parts"] = responses });
            if (round + 1 >= ToolLoop.MaxRounds)
            {
                yield return new ChatDelta(ToolLoop.RoundLimitNote);
                if (used is { } tokens) yield return new ChatDelta("", Usage: new TokenUsage(tokens, null));
                yield break;
            }
        }
    }

    private HttpRequestMessage Request(string endpoint, string model, string? key, JsonArray contents, IReadOnlyList<ToolSpec> offered)
    {
        var body = new JsonObject { ["contents"] = contents.DeepClone() };
        var system = systemPrompt(profile);
        if (!string.IsNullOrWhiteSpace(system))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = system.Trim() } } };
        if (offered.Count > 0)
            body["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["functionDeclarations"] = new JsonArray(offered.Select(t => (JsonNode)new JsonObject
                    {
                        // parametersJsonSchema takes plain JSON Schema (MCP schemas use keys the older "parameters" rejects)
                        ["name"] = t.ApiName, ["description"] = t.Description, ["parametersJsonSchema"] = JsonNode.Parse(t.InputSchema.GetRawText()),
                    }).ToArray()),
                },
            };
        var generation = new JsonObject();
        if (ThinkingConfig(model, profile.Effort) is { } thinking) generation["thinkingConfig"] = thinking;
        if (profile.MaxTokens is { } max) generation["maxOutputTokens"] = max;
        if (profile.Temperature is { } temperature) generation["temperature"] = temperature;
        if (generation.Count > 0) body["generationConfig"] = generation;
        log.Debug($"{profile.Id}: Gemini streamGenerateContent ({contents.Count} contents, {offered.Count} tools, model {model}, effort {profile.Effort ?? "default"})");
        var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (key is not null) request.Headers.TryAddWithoutValidation("x-goog-api-key", key);
        return request;
    }

    /// <summary>
    /// Effort → generationConfig.thinkingConfig: Gemini 3+ takes thinkingLevel (low/medium/high); Gemini 2.x only a
    /// thinkingBudget in tokens (2.5 only). Older models, Gemma and "-latest" aliases (generation unknown) get nothing,
    /// as does an unknown or unset effort (the model's default).
    /// </summary>
    private static JsonObject? ThinkingConfig(string model, string? effort)
    {
        var level = effort?.Trim().ToLowerInvariant();
        if (level is not ("low" or "medium" or "high")) return null;
        if (model.StartsWith("gemini-2.5", StringComparison.OrdinalIgnoreCase))
            return new JsonObject { ["thinkingBudget"] = level switch { "low" => 1024, "medium" => 8192, _ => 24576 } };
        var generation = GeminiGeneration().Match(model);
        return generation.Success && int.Parse(generation.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 3
            ? new JsonObject { ["thinkingLevel"] = level }
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^gemini-(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex GeminiGeneration();

    private static JsonArray Contents(IReadOnlyList<ChatMessage> conversation)
    {
        var contents = new JsonArray();
        foreach (var m in ApiCommon.Alternating(conversation))
        {
            var parts = new JsonArray { new JsonObject { ["text"] = ApiCommon.WithTextFiles(m) is { Length: > 0 } t ? t : "(no text)" } };
            if (m.Role == ChatRole.User)
                foreach (var image in m.Attachments.Where(a => a.Kind == AttachmentKind.Image))
                    parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = image.MimeType, ["data"] = Convert.ToBase64String(image.Data) } });
            contents.Add(new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "model", ["parts"] = parts });
        }
        return contents;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A string property, or null when it is missing or not a string.</summary>
    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
