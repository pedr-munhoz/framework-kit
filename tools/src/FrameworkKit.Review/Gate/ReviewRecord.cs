using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Gate;

/// <summary>
/// What one review run produced for a head commit. Stored inside the bot's check run, which only the
/// framework-bot App can write: re-evaluating the gate after an /override never needs the model again,
/// and nobody can edit the findings to make them disappear.
/// </summary>
public sealed record ReviewRecord(
    int SchemaVersion,
    string BaseSha,
    string HeadSha,
    DateTimeOffset RanAt,
    DateTimeOffset? FirstErroredAt,
    string Harness,
    IReadOnlyList<PromptReview> Reviews,
    string? DeferredBaseSha = null,
    int UnusableRuns = 0)
{
    /// <summary>The error of a review that has been asked for and has not answered.</summary>
    public const string Pending = "the review has not finished";
    public const int MaxUnusableRuns = 3;
    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(30);

    /// <summary>Whether the job that wrote this may still be running.</summary>
    public bool IsRunning(DateTimeOffset now) => Reviews.Any(r => r.Error == Pending) && now - RanAt < JobLimit;

    /// <summary>Only unreadable answers are left, and asking again has not helped.</summary>
    public bool RetriesExhausted => UnusableRuns >= MaxUnusableRuns && Reviews.Where(r => r.Status == ReviewStatus.Errored).All(r => r.Unusable);

    public const string Marker = "<!-- fk:review-record -->";
    public const int MaxTextChars = 65_000; // GitHub check-run output.text limit is 65 535

    public bool AnyErrored => Reviews.Any(r => r.Status == ReviewStatus.Errored);

    public string ToCheckText()
    {
        var record = this;
        for (var limit = 2000; ; limit /= 2)
        {
            var json = JsonSerializer.Serialize(record, JsonDefaults.Options);
            var text = $"{Marker}\n<details><summary>Machine-readable review record</summary>\n\n```json\n{json}\n```\n</details>\n";
            if (text.Length <= MaxTextChars) return text;
            // A record that is cut short cannot be read back, so overrides would do nothing.
            if (limit < 50) throw new InvalidOperationException($"the review record does not fit in a check run ({text.Length} characters)");
            record = record with
            {
                Reviews = Reviews.Select(r => r with
                {
                    Findings = r.Findings.Select(f => f with { Evidence = Clip(f.Evidence, limit), Detail = Clip(f.Detail, limit)! }).ToList(),
                    NotReviewable = r.NotReviewable.Select(n => Clip(n, limit)!).ToList(),
                    Warnings = r.Warnings.Select(w => Clip(w, limit)!).Take(20).ToList(),
                    Error = Clip(r.Error, limit),
                }).ToList(),
            };
        }
    }

    public static ReviewRecord? FromCheckText(string? text)
    {
        if (text is null || !text.Contains(Marker, StringComparison.Ordinal)) return null;
        var m = Regex.Match(text, @"```json\n(?<json>[\s\S]*?)\n```");
        return m.Success ? JsonSerializer.Deserialize<ReviewRecord>(m.Groups["json"].Value, JsonDefaults.Options) : null;
    }

    private static string? Clip(string? s, int max) => s is null || s.Length <= max ? s : s[..max] + "…";
}

public sealed record PromptReview(
    string Prompt,
    string PromptIdentity,
    string Model,
    ReviewStatus Status,
    string? Error,
    IReadOnlyList<RecordedFinding> Findings,
    IReadOnlyList<string> NotReviewable,
    IReadOnlyList<string> Warnings,
    int InputTokens,
    int OutputTokens,
    bool Unusable = false);

public sealed record RecordedFinding(
    string Fingerprint,
    string Rule,
    Severity Severity,
    string? File,
    int? Line,
    string? Evidence,
    string Detail);

public static class Fingerprint
{
    public const int DisplayLength = 12;

    /// <summary>
    /// Stable identity of a finding across re-reviews: rule + file + normalized quoted evidence. Lines are
    /// excluded because they shift between pushes. If the reviewer quotes differently on a later run, the
    /// fingerprint changes and the override no longer applies: the gate fails closed and asks again.
    /// </summary>
    public static string Of(Finding f) => Of(f.Rule, f.File, f.Evidence, f.Line, Explanation(f));

    /// <summary>What the reviewer says is wrong, falling back to the quote.</summary>
    public static string Explanation(Finding f)
    {
        try
        {
            var o = JsonNode.Parse(f.RawJson) as JsonObject;
            foreach (var key in new[] { "failure_scenario", "explanation", "evidence" })
                if (o?[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    return s;
        }
        catch (JsonException) { }
        return f.Evidence ?? "";
    }

    public static string Of(string rule, string? file, string? evidence, int? line, string? explanation = null)
    {
        var anchor = !string.IsNullOrWhiteSpace(evidence) ? Normalize(evidence)
            : $"line:{line?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}" + (string.IsNullOrWhiteSpace(explanation) ? "" : $"|{Normalize(explanation)}");
        var path = file is null ? "-" : PathMatching.Normalize(file);
        return Hashing.Sha256($"{rule}|{path}|{anchor}")[..DisplayLength];
    }

    internal static string Normalize(string evidence)
    {
        var s = evidence.Trim().Trim('`', '"', '\'', '“', '”').Trim();
        return Regex.Replace(s, @"\s+", " ");
    }
}
