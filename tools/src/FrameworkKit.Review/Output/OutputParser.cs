using FrameworkKit.Review.Inputs;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FrameworkKit.Review.Output;

/// <summary>
/// Strict parser for review output. Anything that is not exactly the specified JSON object (optionally
/// wrapped in one code fence) is invalid: the caller retries, and then reports the run as errored.
/// Rule IDs must belong to the prompt's catalog.
/// </summary>
public static partial class OutputParser
{
    public sealed record Parsed(
        IReadOnlyList<Finding> Findings,
        IReadOnlyList<string> NotReviewable,
        Verdict Verdict,
        IReadOnlyList<string> Warnings);

    public sealed class InvalidOutputException(string message) : Exception(message);

    public static Parsed Parse(string text, IReadOnlySet<string> allowedRules, string expectedPromptIdentity)
    {
        try
        {
            return Read(text, allowedRules, expectedPromptIdentity);
        }
        catch (ArgumentException e)   // a repeated key only surfaces when the object is first read
        {
            throw new InvalidOutputException($"not a usable JSON object: {e.Message}");
        }
    }

    private static Parsed Read(string text, IReadOnlySet<string> allowedRules, string expectedPromptIdentity)
    {
        var json = Unfence(text.Trim());
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false });
        }
        catch (JsonException e)
        {
            throw new InvalidOutputException($"not valid JSON: {e.Message}");
        }

        if (root is not JsonObject obj)
            throw new InvalidOutputException("top-level value is not a JSON object");

        var warnings = new List<string>();

        var prompt = OptionalString(obj, "prompt");
        if (prompt is not null && prompt != expectedPromptIdentity)
            warnings.Add($"output declares prompt '{prompt}', expected '{expectedPromptIdentity}'");

        var declared = OptionalString(obj, "verdict") switch
        {
            "pass" => (Verdict?)Verdict.Pass,
            "block" => Verdict.Block,
            null => null,
            var other => throw new InvalidOutputException($"verdict must be 'pass' or 'block', got '{other}'"),
        };

        if (obj["findings"] is not JsonArray findingsArray)
            throw new InvalidOutputException("'findings' must be an array");

        var findings = new List<Finding>();
        for (var i = 0; i < findingsArray.Count; i++)
            findings.Add(ParseFinding(findingsArray[i], i, allowedRules));

        var notReviewable = new List<string>();
        if (obj["not_reviewable"] is { } nr)
        {
            if (nr is not JsonArray nrArray)
                throw new InvalidOutputException("'not_reviewable' must be an array");
            foreach (var item in nrArray)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s))
                    notReviewable.Add(s);
                else
                    notReviewable.Add(item?.ToJsonString() ?? "null");
            }
        }

        var verdict = ReviewResult.ComputeVerdict(findings, notReviewable);
        if (declared is null)
            warnings.Add("output has no 'verdict'; computed from findings");
        else if (declared != verdict)
            warnings.Add($"declared verdict '{declared}' disagrees with findings; gate uses '{verdict}'");

        return new Parsed(findings, notReviewable, verdict, warnings);
    }

    private static Finding ParseFinding(JsonNode? node, int index, IReadOnlySet<string> allowedRules)
    {
        if (node is not JsonObject f)
            throw new InvalidOutputException($"findings[{index}] is not an object");

        var rule = OptionalString(f, "rule") ?? throw new InvalidOutputException($"findings[{index}].rule is required");
        if (!allowedRules.Contains(rule))
            throw new InvalidOutputException($"findings[{index}].rule '{rule}' is not in this prompt's rule catalog");

        var severity = OptionalString(f, "severity") switch
        {
            "blocking" => Severity.Blocking,
            "advisory" => Severity.Advisory,
            var other => throw new InvalidOutputException($"findings[{index}].severity must be 'blocking' or 'advisory', got '{other ?? "null"}'"),
        };

        int? line = null;
        if (f["line"] is JsonValue lv)
        {
            if (lv.TryGetValue<int>(out var l) && l >= 1) line = l;
            else if (lv.GetValueKind() != JsonValueKind.Null)
                throw new InvalidOutputException($"findings[{index}].line must be a positive integer or null");
        }

        return new Finding(
            rule,
            severity,
            OptionalString(f, "file"),
            line,
            (OptionalString(f, "evidence") ?? OptionalString(f, "after") ?? OptionalString(f, "before")) is { } quoted
                ? LineNumbers.Strip(quoted) : null,
            f.ToJsonString());
    }

    private static string? OptionalString(JsonObject obj, string name) =>
        obj[name] switch
        {
            null => null,
            JsonValue v when v.GetValueKind() == JsonValueKind.Null => null,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            var other => throw new InvalidOutputException($"'{name}' must be a string, got {other.GetValueKind()}"),
        };

    private static string Unfence(string text)
    {
        var m = FenceRegex().Match(text);
        return m.Success ? m.Groups["body"].Value : text;
    }

    [GeneratedRegex(@"^```(?:json)?\s*\n(?<body>[\s\S]*?)\n```$")]
    private static partial Regex FenceRegex();
}
