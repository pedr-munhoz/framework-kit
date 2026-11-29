namespace FrameworkKit.Review.Model;

public sealed record ModelRequest(
    string Model,
    string SystemPrompt,
    string UserMessage,
    int MaxOutputTokens,
    double? Temperature,
    string TraceTag);

public sealed record ModelResponse(string Text, string? StopReason, int InputTokens, int OutputTokens);

public interface IModelClient
{
    /// <summary>Returns the model's text, or throws <see cref="ModelUnavailableException"/> after retries are exhausted.</summary>
    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct);
}

/// <summary>The model service could not produce a response (network, rate limit, overload, auth). Never a verdict.</summary>
public sealed class ModelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
