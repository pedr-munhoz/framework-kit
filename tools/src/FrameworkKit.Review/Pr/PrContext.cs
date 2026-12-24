using System.Text.RegularExpressions;

namespace FrameworkKit.Review.Pr;

public sealed record IssueInfo(int Number, string Title, string Body);

public sealed record IssueComment(long Id, string AuthorLogin, string Body, DateTimeOffset CreatedAt, string Url, bool Edited = false);

/// <summary>What the review needs to know about a pull request, independent of where it came from.</summary>
public sealed partial record PrContext(
    int? Number,
    string Title,
    string Body,
    IReadOnlyList<string> Labels,
    string AuthorLogin,
    string BaseSha,
    string HeadSha,
    IssueInfo? Story)
{
    /// <summary>The conventional-commit type in the title ("feat", "refactor", …), or null.</summary>
    public string? DeclaredType =>
        TypeRegex().Match(Title) is { Success: true } m ? m.Groups["type"].Value : null;

    /// <summary>Issue number from a "Story: #12" line in the PR body.</summary>
    public static int? StoryNumber(string body) =>
        StoryRegex().Match(body) is { Success: true } m
        && int.TryParse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>Paths cited as "Feedback-Record: path" in the PR body.</summary>
    public static IReadOnlyList<string> FeedbackRecords(string body) =>
        FeedbackRegex().Matches(body).Select(m => m.Groups["path"].Value.Trim()).Distinct(StringComparer.Ordinal).ToList();

    [GeneratedRegex(@"^(?<type>[a-z]+)(?:\([^)]*\))?!?:\s")]
    private static partial Regex TypeRegex();

    [GeneratedRegex(@"^\s*Story:\s*#(?<n>\d+)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex StoryRegex();

    [GeneratedRegex(@"^\s*Feedback-Record:\s*(?<path>\S+)", RegexOptions.Multiline)]
    private static partial Regex FeedbackRegex();
}
