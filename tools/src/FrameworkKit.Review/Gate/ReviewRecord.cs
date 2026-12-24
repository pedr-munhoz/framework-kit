using System.Text.Json;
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
    string? DeferredBaseSha = null)
{
    public const string Marker = "<!-- fk:review-record -->";
    public const int MaxTextChars = 65_000; // GitHub check-run output.text limit is 65 535

    public bool AnyErrored => Reviews.Any(r => r.Status == ReviewStatus.Errored);

    public string ToCheckText()
    {
        var record = this;
        for (var evidenceLimit = 2000; ; evidenceLimit /= 2)
        {
            var json = JsonSerializer.Serialize(record, JsonDefaults.Options);
            var text = $"{Marker}\n<details><summary>Machine-readable review record</summary>\n\n```json\n{json}\n```\n</details>\n";
            if (text.Length <= MaxTextChars || evidenceLimit < 50) return text;
            record = record with
            {
                Reviews = Reviews.Select(r => r with
                {
                    Findings = r.Findings.Select(f => f with { Evidence = Clip(f.Evidence, evidenceLimit) }).ToList(),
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
    int OutputTokens);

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
    public static string Of(Finding f) => Of(f.Rule, f.File, f.Evidence, f.Line);

    public static string Of(string rule, string? file, string? evidence, int? line)
    {
        var anchor = string.IsNullOrWhiteSpace(evidence) ? $"line:{line?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}" : Normalize(evidence);
        var path = file is null ? "-" : PathMatching.Normalize(file);
        return Hashing.Sha256($"{rule}|{path}|{anchor}")[..DisplayLength];
    }

    internal static string Normalize(string evidence)
    {
        var s = evidence.Trim().Trim('`', '"', '\'', '“', '”').Trim();
        return Regex.Replace(s, @"\s+", " ");
    }
}
