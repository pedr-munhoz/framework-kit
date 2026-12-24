using FrameworkKit.Review.Inputs;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Output;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Prompts;

namespace FrameworkKit.Review;

/// <summary>
/// Runs one review: render → call → parse. The same code path serves real PR reviews and calibration.
/// </summary>
public sealed class Reviewer(IModelClient client, ReviewPolicy policy)
{
    public async Task<ReviewResult> ReviewAsync(PromptFile prompt, ReviewInput input, string traceTag, CancellationToken ct)
    {
        var rendered = RequestBuilder.Render(input, policy.MaxInputChars);
        if (rendered.IsTooLarge)
        {
            // Deterministic, no model call: an oversized change is not reviewable. Splitting it is the fix.
            var reason = $"input is {rendered.Length} characters, above max_input_chars {rendered.Limit}; split the change";
            return new ReviewResult(ReviewStatus.Ok, Verdict.Block, [], [reason], [], null, 0, 0, 0, null);
        }

        var request = new ModelRequest(
            policy.Model,
            prompt.Text,
            rendered.UserMessage!,
            policy.Parameters.MaxOutputTokens,
            policy.Parameters.Temperature,
            traceTag,
            policy.Cli);

        var maxAttempts = Math.Max(1, policy.Calibration.MaxAttemptsOnInvalidOutput);
        int inTok = 0, outTok = 0;
        string? lastRaw = null;
        string? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ModelResponse response;
            try
            {
                response = await client.CompleteAsync(request, ct);
            }
            catch (ModelUnavailableException e)
            {
                return ReviewResult.Errored($"model unavailable: {e.Message}", attempt, inTok, outTok, lastRaw);
            }

            inTok += response.InputTokens;
            outTok += response.OutputTokens;
            lastRaw = response.Text;

            try
            {
                var parsed = OutputParser.Parse(response.Text, prompt.RuleIds, prompt.Identity);
                var warnings = parsed.Warnings.ToList();
                if (response.StopReason == "max_tokens")
                    warnings.Add("response stopped at max_tokens");
                return new ReviewResult(ReviewStatus.Ok, parsed.Verdict, parsed.Findings, parsed.NotReviewable,
                    warnings, null, inTok, outTok, attempt, response.Text);
            }
            catch (OutputParser.InvalidOutputException e)
            {
                lastError = $"invalid output (attempt {attempt}): {e.Message}";
            }
        }

        // The service answered, but never with something readable: not an outage.
        return ReviewResult.Errored(lastError ?? "invalid output", maxAttempts, inTok, outTok, lastRaw) with { Unusable = true };
    }
}
