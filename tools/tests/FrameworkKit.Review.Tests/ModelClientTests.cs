using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FrameworkKit.Review.Model;

namespace FrameworkKit.Review.Tests;

public class ModelClientTests
{
    private static ModelRequest Request(double? temperature = 0) =>
        new("claude-opus-5-5", "SYSTEM", "USER", 8000, temperature, "candidate/X/run1");

    private const string Success = """
        {"content":[{"type":"text","text":"{\"findings\":[]}"}],"stop_reason":"end_turn",
         "usage":{"input_tokens":120,"output_tokens":7}}
        """;

    [Fact]
    public async Task Sends_the_pinned_model_system_prompt_and_headers()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.OK, Success));
        var client = new AnthropicMessagesClient(Http(handler), "KEY", NoDelay);

        var response = await client.CompleteAsync(Request(), CancellationToken.None);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://api.test/v1/messages", sent.Uri);
        Assert.Equal("KEY", sent.Headers["x-api-key"]);
        Assert.Equal(AnthropicMessagesClient.ApiVersion, sent.Headers["anthropic-version"]);
        var body = JsonNode.Parse(sent.Body)!;
        Assert.Equal("claude-opus-5-5", body["model"]!.GetValue<string>());
        Assert.Equal("SYSTEM", body["system"]!.GetValue<string>());
        Assert.Equal("USER", body["messages"]![0]!["content"]!.GetValue<string>());
        Assert.Equal(0d, body["temperature"]!.GetValue<double>());
        Assert.Equal("{\"findings\":[]}", response.Text);
        Assert.Equal(120, response.InputTokens);
    }

    [Fact]
    public async Task Omits_temperature_when_the_policy_does_not_set_it()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.OK, Success));

        await new AnthropicMessagesClient(Http(handler), "KEY", NoDelay).CompleteAsync(Request(temperature: null), CancellationToken.None);

        Assert.Null(JsonNode.Parse(handler.Requests[0].Body)!["temperature"]);
    }

    [Fact]
    public async Task Retries_overload_and_rate_limits_then_succeeds()
    {
        var statuses = new Queue<HttpStatusCode>([(HttpStatusCode)529, HttpStatusCode.TooManyRequests, HttpStatusCode.OK]);
        var handler = new StubHandler(_ => (statuses.Peek(), statuses.Dequeue() == HttpStatusCode.OK ? Success : "{}"));

        var response = await new AnthropicMessagesClient(Http(handler), "KEY", NoDelay).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(7, response.OutputTokens);
    }

    [Fact]
    public async Task Gives_up_after_the_retry_budget_as_unavailable()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.ServiceUnavailable, "{}"));

        await Assert.ThrowsAsync<ModelUnavailableException>(
            () => new AnthropicMessagesClient(Http(handler), "KEY", NoDelay).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task Does_not_retry_a_client_error()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.BadRequest, "{\"error\":\"bad model\"}"));

        var e = await Assert.ThrowsAsync<ModelUnavailableException>(
            () => new AnthropicMessagesClient(Http(handler), "KEY", NoDelay).CompleteAsync(Request(), CancellationToken.None));
        Assert.Single(handler.Requests);
        Assert.Contains("400", e.Message);
    }

    private static Task NoDelay(TimeSpan _, CancellationToken __) => Task.CompletedTask;

    private static HttpClient Http(HttpMessageHandler h) => new(h) { BaseAddress = new Uri("https://api.test/") };

    private sealed record Captured(string Uri, Dictionary<string, string> Headers, string Body);

    private sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new Captured(
                request.RequestUri!.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                body));
            var (status, payload) = respond(request);
            return new HttpResponseMessage(status) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }
}
