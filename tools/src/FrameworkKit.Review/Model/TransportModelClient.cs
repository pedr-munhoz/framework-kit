namespace FrameworkKit.Review.Model;

/// <summary>
/// Sends each request over the transport its policy names. Clients are created on first use, so an event that
/// calls no model needs no credential, and a missing one is reported by the review that needed it. Calibration
/// can compare two policies that use different transports.
/// </summary>
public sealed class TransportModelClient(Func<IModelClient> api, Func<IModelClient> cli) : IModelClient
{
    private readonly Lazy<IModelClient> _api = new(api, LazyThreadSafetyMode.PublicationOnly);
    private readonly Lazy<IModelClient> _cli = new(cli, LazyThreadSafetyMode.PublicationOnly);

    public static TransportModelClient FromEnvironment() =>
        new(AnthropicMessagesClient.FromEnvironment, ClaudeCliModelClient.FromEnvironment);

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct) =>
        await (request.Cli is null ? _api : _cli).Value.CompleteAsync(request, ct);
}
