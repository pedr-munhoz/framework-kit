namespace FrameworkKit.Review.Model;

public sealed record ModelRequest(
    string Model,
    string SystemPrompt,
    string UserMessage,
    int MaxOutputTokens,
    double? Temperature,
    string TraceTag,
    ClaudeCliSettings? Cli = null);

/// <summary>
/// Present when the policy pins the Claude Code CLI transport; absent means the Messages API. The CLI version
/// and effort change how a review behaves, so they are pinned in the policy next to the model.
/// </summary>
public sealed record ClaudeCliSettings(string Version, string Effort);

public sealed record ModelResponse(string Text, string? StopReason, int InputTokens, int OutputTokens);

public interface IModelClient
{
    /// <summary>Returns the model's text, or throws <see cref="ModelUnavailableException"/> after retries are exhausted.</summary>
    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct);
}

/// <summary>The model service could not produce a response (network, rate limit, overload, auth). Never a verdict.</summary>
public sealed class ModelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
