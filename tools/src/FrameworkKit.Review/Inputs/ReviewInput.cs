namespace FrameworkKit.Review.Inputs;

/// <summary>
/// The sections a review receives. Built either from a real PR (review job) or from a calibration case
/// folder; both go through the same <see cref="RequestBuilder"/>, so calibration tests the real gate.
/// </summary>
public sealed record ReviewInput(IReadOnlyList<Section> Sections)
{
    public Section? Get(string tag) => Sections.FirstOrDefault(s => s.Tag == tag);
}

/// <summary>One XML-tagged section. Either a single text body or a set of files.</summary>
public sealed record Section(string Tag, string? Text, IReadOnlyList<InputDocument> Documents)
{
    public static Section OfText(string tag, string text) => new(tag, text, []);
    public static Section OfDocuments(string tag, IReadOnlyList<InputDocument> docs) => new(tag, null, docs);
}

/// <param name="Path">Repository-relative path, '/' separated.</param>
/// <param name="Version">"before" / "after" for framework reviews; null otherwise.</param>
public sealed record InputDocument(string Path, string Content, string? Version = null);

public static class SectionTags
{
    /// <summary>Fixed rendering order. Changing it changes every review request: a framework change.</summary>
    public static readonly IReadOnlyList<string> Order =
    [
        "pr_metadata",
        "story",
        "example_map",
        "specs",
        "existing_specs",
        "commits",
        "policy",
        "related_policy",
        "feedback_records",
        "calibration_results",
        "kit_changes",
        "diff",
        "changed_files",
    ];

    /// <summary>Tags that hold sets of files (rendered as &lt;file&gt; elements).</summary>
    public static readonly IReadOnlySet<string> DocumentSections = new HashSet<string>(StringComparer.Ordinal)
    {
        "specs", "existing_specs", "policy", "related_policy", "feedback_records", "changed_files",
    };
}
