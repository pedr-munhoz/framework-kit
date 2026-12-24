using System.Text;
using System.Text.RegularExpressions;

namespace FrameworkKit.Review.Inputs;

/// <summary>
/// Renders a <see cref="ReviewInput"/> into the user message of a review request.
/// This is gate code: any change to rendering changes every review and is a framework change.
/// </summary>
public static partial class RequestBuilder
{
    public const string ClosingInstruction =
        "Review the change in the sections above according to your instructions. Return only the JSON object.";

    public static RenderedRequest Render(ReviewInput input, int maxInputChars)
    {
        var sb = new StringBuilder();
        foreach (var section in input.Sections)
        {
            sb.Append('<').Append(section.Tag).Append(">\n");
            if (section.Text is not null)
            {
                sb.Append(Neutralize(section.Text));
                EnsureNewline(sb);
            }

            foreach (var doc in section.Documents)
            {
                sb.Append("<file path=\"").Append(EscapeAttribute(doc.Path)).Append('"');
                if (doc.Version is not null)
                    sb.Append(" version=\"").Append(doc.Version).Append('"');
                sb.Append(">\n");
                sb.Append(Neutralize(doc.Content));
                EnsureNewline(sb);
                sb.Append("</file>\n");
            }

            sb.Append("</").Append(section.Tag).Append(">\n\n");
        }

        sb.Append(ClosingInstruction).Append('\n');
        var text = sb.ToString();

        return text.Length > maxInputChars
            ? RenderedRequest.TooLarge(text.Length, maxInputChars)
            : RenderedRequest.Ok(text);
    }

    /// <summary>
    /// Untrusted content must not be able to close or open one of the harness's own tags, which would let
    /// a diff place text outside its section. Every occurrence of a harness tag token inside content has
    /// its '&lt;' replaced by "&amp;lt;". Other angle brackets (generics, HTML, Vue templates) are untouched.
    /// </summary>
    internal static string Neutralize(string content) =>
        HarnessTagToken().Replace(content, m => "&lt;" + m.Value[1..]);

    private static string EscapeAttribute(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static void EnsureNewline(StringBuilder sb)
    {
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }

    [GeneratedRegex(@"</?(?:pr_metadata|story|example_map|specs|existing_specs|commits|policy|related_policy|feedback_records|calibration_results|kit_changes|diff|changed_files|file)(?=[\s/>])",
        RegexOptions.IgnoreCase)]
    private static partial Regex HarnessTagToken();
}

public sealed record RenderedRequest(string? UserMessage, bool IsTooLarge, int Length, int Limit)
{
    public static RenderedRequest Ok(string text) => new(text, false, text.Length, 0);
    public static RenderedRequest TooLarge(int length, int limit) => new(null, true, length, limit);
    public string Hash => Hashing.Sha256(UserMessage ?? $"too-large:{Length}");
}
