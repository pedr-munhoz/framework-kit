using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FrameworkKit.Review.Model;

/// <summary>
/// Minimal client for the Messages API over plain HttpClient. Kept dependency-free on purpose: the request
/// it sends is fully visible here, and swapping to the official SDK later is a contained change.
/// </summary>
public sealed class AnthropicMessagesClient(HttpClient http, string apiKey, Func<TimeSpan, CancellationToken, Task>? delay = null)
    : IModelClient
{
    public const string ApiVersion = "2023-06-01";
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public static AnthropicMessagesClient FromEnvironment()
    {
        var key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new ModelUnavailableException("ANTHROPIC_API_KEY is not set");
        var baseUrl = Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL") ?? "https://api.anthropic.com";
        var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        return new AnthropicMessagesClient(http, key);
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = request.UserMessage,
            }),
        };
        if (request.Temperature is { } t) body["temperature"] = t;

        Exception? last = null;
        for (var attempt = 0; attempt <= Backoff.Length; attempt++)
        {
            if (attempt > 0) await _delay(Backoff[attempt - 1], ct);
            try
            {
                using var msg = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
                {
                    Content = JsonContent.Create(body),
                };
                msg.Headers.Add("x-api-key", apiKey);
                msg.Headers.Add("anthropic-version", ApiVersion);

                using var resp = await http.SendAsync(msg, ct);
                var payload = await resp.Content.ReadAsStringAsync(ct);

                if (resp.IsSuccessStatusCode)
                    return ParseSuccess(payload);

                last = new ModelUnavailableException($"HTTP {(int)resp.StatusCode}: {Truncate(payload)}");
                if (!IsRetryable(resp.StatusCode))
                    throw last;
            }
            catch (HttpRequestException e) { last = e; }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { last = e; } // timeout
        }

        throw last as ModelUnavailableException
              ?? new ModelUnavailableException($"model service unavailable after retries: {last?.Message}", last);
    }

    internal static ModelResponse ParseSuccess(string payload)
    {
        try
        {
            return Read(payload);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new ModelUnavailableException($"the API reply could not be read: {e.Message}", e);
        }
    }

    private static ModelResponse Read(string payload)
    {
        var root = JsonNode.Parse(payload) ?? throw new ModelUnavailableException("empty response body");
        var text = string.Concat(
            (root["content"] as JsonArray ?? [])
            .Where(b => b?["type"]?.GetValue<string>() == "text")
            .Select(b => b!["text"]?.GetValue<string>() ?? ""));
        var usage = root["usage"];
        return new ModelResponse(
            text,
            root["stop_reason"]?.GetValue<string>(),
            usage?["input_tokens"]?.GetValue<int>() ?? 0,
            usage?["output_tokens"]?.GetValue<int>() ?? 0);
    }

    internal static bool IsRetryable(HttpStatusCode code) =>
        code is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)code >= 500;

    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300] + "…";
}

/// <summary>Replays recorded responses keyed by trace tag. For offline tests and dry runs; never used in CI gates.</summary>
public sealed class ReplayModelClient(string responsesDir) : IModelClient
{
    public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
    {
        // Trace tag shape: "<label>/<caseId>/run<n>". Lookup order: exact run, then any-run file for the case.
        var parts = request.TraceTag.Split('/');
        var candidates = new[]
        {
            Path.Combine(responsesDir, parts[0], parts[1], parts[2] + ".json"),
            Path.Combine(responsesDir, parts[0], parts[1] + ".json"),
            Path.Combine(responsesDir, parts[1] + ".json"),
        };
        var path = candidates.FirstOrDefault(File.Exists)
                   ?? throw new ModelUnavailableException($"no recorded response for {request.TraceTag}");
        var text = File.ReadAllText(path);
        if (text.StartsWith("!unavailable", StringComparison.Ordinal))
            throw new ModelUnavailableException($"recorded outage for {request.TraceTag}");
        return Task.FromResult(new ModelResponse(text, "end_turn", text.Length / 4, text.Length / 4));
    }
}

internal static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}
