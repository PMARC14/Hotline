using System.Net.Http.Headers;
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
/// Any OpenAI-style /chat/completions server: OpenAI, OpenRouter, Groq, LM Studio, llama.cpp's llama-server, vLLM.
/// Stateless: the whole conversation (with images as data URLs) is sent each turn; the reply streams as SSE. With
/// Tool use on, Hotline's MCP tools are offered as functions; tool calls run through the tool host and loop.
/// </summary>
public sealed class OpenAiBackend(ConnectionProfile profile, HttpClient http, ISecretStore secrets, Func<ConnectionProfile, string> systemPrompt,
    FileLog log, IToolHost? tools = null) : IChatBackend
{
    public string Id => profile.Id;
    public string DisplayName => profile.Name;
    public BackendCapabilities Capabilities => new(Images: ConnectionTypes.TakesImages(profile), TextFiles: true,
        Documents: ConnectionTypes.TakesDocuments(profile));

    private sealed class PendingCall
    {
        public string Id = "";
        public string Name = "";
        public readonly StringBuilder Arguments = new();
    }

    public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
    {
        ApiRequestPolicy.RequireTextEndpoint(profile);
        var endpoint = ApiCommon.Endpoint(profile);
        var key = ApiCommon.Key(profile, secrets);
        var local = profile.Type == BackendType.Local;
        if (string.IsNullOrWhiteSpace(profile.Model) && !local)
            throw new BackendException(BackendErrorKind.NotConfigured, L.F(Strings.Api_PickModel, ApiCommon.Name(profile)));
        ApiRequestPolicy.RequireSafeTransport(profile, endpoint, key);

        var offered = await ToolLoop.ToolsFor(profile, tools, ct);
        var messages = Messages(conversation);
        int? used = null; // the last request's context use (usage.total_tokens), when the server sends one
        await foreach (var delta in ToolRoundRunner.RunAsync(tools, offered, StreamRoundAsync, () => used, ct))
            yield return delta;

        async IAsyncEnumerable<ChatDelta> StreamRoundAsync(ToolRoundRunner round, [EnumeratorCancellation] CancellationToken roundCt)
        {
            var calls = new SortedDictionary<int, PendingCall>();
            var text = new StringBuilder();
            var done = false;
            string? finish = null;
            HttpResponseMessage? sent = null;
            await foreach (var step in ApiCommon.SendWithRetriesAsync(http, () => Request(endpoint, key, messages, offered), profile, roundCt))
                if (step.Status is { } note) yield return ChatDelta.StatusNote(note);
                else sent = step.Response;
            using (var response = sent!)
            {
                if (Usage.HeaderLimits.OpenAi(Usage.HeaderLimits.Lookup(response.Headers), DateTimeOffset.UtcNow) is { } limits)
                    yield return new ChatDelta("", Limits: limits);
                await using var stream = await response.Content.ReadAsStreamAsync(roundCt);
                await foreach (var data in ApiCommon.SseData(stream, roundCt, name: ApiCommon.Name(profile)))
                {
                    if (data == "[DONE]") { done = true; break; }
                    JsonDocument doc;
                    try { doc = JsonDocument.Parse(data); }
                    catch (JsonException) { continue; }
                    using var chunk = doc;
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue; // a proxy's odd chunk
                    if (root.TryGetProperty("error", out _))
                        throw ApiRequestPolicy.StreamError(profile, data, key);
                    // The usage chunk (OpenAI with include_usage: empty choices; many servers send it unasked).
                    if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
                        && usage.TryGetProperty("total_tokens", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count) && count >= 0)
                        used = count;
                    if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0
                        || choices[0].ValueKind != JsonValueKind.Object) continue;
                    if (choices[0].TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) finish = fr.GetString();
                    // Proxies (vLLM, LiteLLM) send null for absent parts: "delta": null, "id": null, "function": null.
                    if (!choices[0].TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) continue;
                    if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } piece)
                    {
                        text.Append(piece);
                        yield return new ChatDelta(piece);
                    }
                    if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                        foreach (var tc in toolCalls.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object))
                        {
                            // Some servers omit "index" on continuation chunks: those belong to the current call; a new id starts the next.
                            var newId = Str(tc, "id") is { Length: > 0 } idText && !calls.Values.Any(c => c.Id == idText);
                            var index = tc.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n
                                : calls.Count == 0 || newId ? calls.Count : calls.Keys.Max();
                            if (!calls.TryGetValue(index, out var call)) calls[index] = call = new PendingCall();
                            if (Str(tc, "id") is { Length: > 0 } callId) call.Id = callId;
                            if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                            {
                                if (Str(fn, "name") is { Length: > 0 } fnName) call.Name = fnName;
                                if (Str(fn, "arguments") is { } part) call.Arguments.Append(part);
                            }
                        }
                }
            }

            if ((calls.Count == 0 || offered.Count == 0) && !done && finish is null)
                yield return ChatDelta.CutOffNote(Strings.Api_AnswerCutOff);
            // A text answer that hit the token limit is kept, and says so (Gemini's MAX_TOKENS does the same).
            if ((calls.Count == 0 || offered.Count == 0) && finish is "length")
                yield return ChatDelta.StatusNote(L.F(Strings.Api_StoppedAnswer, ApiCommon.Name(profile), finish));
            // A filtered text answer is incomplete: the reply stops where the filter cut it.
            if ((calls.Count == 0 || offered.Count == 0) && finish is "content_filter")
                yield return new ChatDelta("", Status: L.F(Strings.Api_StoppedAnswer, ApiCommon.Name(profile), finish), CutOff: true);
            if (calls.Count == 0 || offered.Count == 0)
                yield break;
            // Never run tool calls from a cut-off stream: their arguments may be incomplete.
            if (finish is "length" or "content_filter")
                throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Api_ToolStopped, ApiCommon.Name(profile), finish));
            if (!done && finish is null)
                throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Api_ToolCut, ApiCommon.Name(profile)));
            // The model asked for tools: record its turn, run each call, feed the results back.
            var toolCallsJson = new JsonArray();
            foreach (var call in calls.Values)
            {
                if (call.Id.Length == 0) call.Id = "call_" + Guid.NewGuid().ToString("N")[..8];
                toolCallsJson.Add(new JsonObject
                {
                    ["id"] = call.Id, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments.Length > 0 ? call.Arguments.ToString() : "{}" },
                });
            }
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text.ToString() : null, ["tool_calls"] = toolCallsJson });
            await foreach (var delta in round.RunCallsAsync(calls.Values, call => call.Name, call => call.Arguments.ToString(), AppendResult, roundCt))
                yield return delta;

            void AppendResult(PendingCall call, ToolResult result) =>
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = ToolLoop.ResultText(result) });
        }
    }

    private static bool IsOpenAi(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var u)
        && (u.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".openai.azure.com", StringComparison.OrdinalIgnoreCase));

    private HttpRequestMessage Request(string endpoint, string? key, JsonArray messages, IReadOnlyList<ToolSpec> offered)
    {
        var body = new JsonObject { ["stream"] = true, ["messages"] = messages.DeepClone() };
        // OpenAI sends the usage of a stream only when asked; other servers may refuse the field (they often send it anyway).
        if (IsOpenAi(endpoint)) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (!string.IsNullOrWhiteSpace(profile.Model)) body["model"] = profile.Model.Trim();
        var effort = profile.Effort?.Trim().ToLowerInvariant() is "low" or "medium" or "high" ? profile.Effort.Trim().ToLowerInvariant() : null;
        if (effort is not null)
        {
            body["reasoning_effort"] = effort; // OpenAI, vLLM, LM Studio
            // llama-server reads it only from the chat template's kwargs (gpt-oss and the few models trained for it).
            if (profile.Type == BackendType.Local) body["chat_template_kwargs"] = new JsonObject { ["reasoning_effort"] = effort };
        }
        // OpenAI's own API wants max_completion_tokens (reasoning models refuse max_tokens); other servers take max_tokens.
        if (profile.MaxTokens is { } max) body[IsOpenAi(endpoint) ? "max_completion_tokens" : "max_tokens"] = max;
        // OpenAI-style reasoning models (the ones an effort is set for) only accept the default temperature: don't send
        // one then. Local reasoning models (DeepSeek-R1, Qwen) do take one, often a recommended one.
        if (profile.Temperature is { } temperature && (effort is null || profile.Type == BackendType.Local)) body["temperature"] = temperature;
        if (offered.Count > 0)
            body["tools"] = new JsonArray(offered.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.ApiName, ["description"] = t.Description, ["parameters"] = JsonNode.Parse(t.InputSchema.GetRawText()),
                },
            }).ToArray());
        log.Debug($"{profile.Id}: POST chat/completions ({messages.Count} messages, {offered.Count} tools, model {profile.Model ?? "server default"})");
        var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.TryAddWithoutValidation("X-Title", "Hotline"); // OpenRouter app attribution (ignored elsewhere)
        return request;
    }

    private JsonArray Messages(IReadOnlyList<ChatMessage> conversation)
    {
        var messages = new JsonArray();
        var system = systemPrompt(profile);
        if (!string.IsNullOrWhiteSpace(system)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = system.Trim() });
        foreach (var m in ApiRequestPolicy.PrepareConversation(conversation))
        {
            var text = m.Text;
            if (m.Images.Count == 0 && m.Documents.Count == 0)
            {
                messages.Add(new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "assistant", ["content"] = text });
                continue;
            }
            var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text.Length > 0 ? text : "Please look at the attachment(s)." } };
            foreach (var image in m.Images)
                parts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = $"data:{image.MimeType};base64,{image.Base64}" },
                });
            // Chat Completions file part (a PDF as a data URL).
            foreach (var document in m.Documents)
                parts.Add(new JsonObject
                {
                    ["type"] = "file",
                    ["file"] = new JsonObject { ["filename"] = document.Name, ["file_data"] = $"data:{document.MimeType};base64,{document.Base64}" },
                });
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
        }
        return messages;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A string property, or null when it is missing or not a string (null, a number…).</summary>
    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
