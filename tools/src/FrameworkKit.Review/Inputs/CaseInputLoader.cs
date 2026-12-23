namespace FrameworkKit.Review.Inputs;

/// <summary>
/// Reads a calibration case's <c>inputs/</c> folder into a <see cref="ReviewInput"/>.
/// File and folder names map to section tags: <c>diff.patch</c> → diff, <c>commits.yaml</c> → commits,
/// <c>&lt;tag&gt;.md</c> → tag, and a folder named after a document section → that section's files.
/// Inside <c>changed_files/</c>, <c>before/</c> and <c>after/</c> subfolders mark file versions.
/// </summary>
public static class CaseInputLoader
{
    private static readonly Dictionary<string, string> SingleFileNames = new(StringComparer.Ordinal)
    {
        ["pr_metadata.md"] = "pr_metadata",
        ["story.md"] = "story",
        ["example_map.md"] = "example_map",
        ["commits.yaml"] = "commits",
        ["diff.patch"] = "diff",
        ["calibration_results.md"] = "calibration_results",
    };

    public static ReviewInput Load(string inputsDir)
    {
        if (!Directory.Exists(inputsDir))
            throw new InvalidDataException($"inputs folder not found: {inputsDir}");

        var sections = new Dictionary<string, Section>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(inputsDir))
        {
            var name = Path.GetFileName(file);
            if (!SingleFileNames.TryGetValue(name, out var tag))
                throw new InvalidDataException($"unexpected input file '{name}' in {inputsDir}");
            sections[tag] = Section.OfText(tag, Read(file));
        }

        foreach (var dir in Directory.EnumerateDirectories(inputsDir))
        {
            var tag = Path.GetFileName(dir);
            if (!SectionTags.DocumentSections.Contains(tag))
                throw new InvalidDataException($"unexpected input folder '{tag}' in {inputsDir}");
            sections[tag] = Section.OfDocuments(tag, ReadDocuments(dir, tag == "changed_files"));
        }

        if (!sections.ContainsKey("diff"))
            throw new InvalidDataException($"case inputs must contain diff.patch: {inputsDir}");

        var ordered = SectionTags.Order.Where(sections.ContainsKey).Select(t => sections[t]).ToList();
        return new ReviewInput(ordered);
    }

    private static List<InputDocument> ReadDocuments(string dir, bool versioned)
    {
        var docs = new List<InputDocument>();
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            string? version = null;
            if (versioned)
            {
                foreach (var v in new[] { "before", "after" })
                {
                    if (rel.StartsWith(v + "/", StringComparison.Ordinal))
                    {
                        version = v;
                        rel = rel[(v.Length + 1)..];
                    }
                }
            }
            docs.Add(new InputDocument(rel, versioned ? LineNumbers.AddToCaseFile(Read(file)) : Read(file), version));
        }

        return docs
            .OrderBy(d => d.Path, StringComparer.Ordinal)
            .ThenBy(d => d.Version == "after" ? 1 : 0)
            .ToList();
    }

    private static string Read(string path) => Hashing.NormalizeNewlines(File.ReadAllText(path));
}
