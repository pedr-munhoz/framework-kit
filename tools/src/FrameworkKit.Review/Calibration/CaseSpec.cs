using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace FrameworkKit.Review.Calibration;

/// <summary>A calibration case: its expectations (<c>case.yaml</c>) and the folder holding its inputs.</summary>
public sealed record CaseSpec(
    string Id,
    string Prompt,
    string Origin,
    string Description,
    IReadOnlyList<Expectation> MustFind,
    bool MustNotBlock,
    IReadOnlySet<string> ToleratedRules,
    string Directory)
{
    public string InputsDirectory => Path.Combine(Directory, "inputs");
    public string ContentHash => Hashing.OfDirectory(Directory);

    public static CaseSpec Load(string caseDir)
    {
        var path = Path.Combine(caseDir, "case.yaml");
        if (!File.Exists(path)) throw new InvalidDataException($"case.yaml not found in {caseDir}");

        var dto = Deserializer.Deserialize<CaseYaml>(File.ReadAllText(path))
                  ?? throw new InvalidDataException($"{path} is empty");

        var id = dto.Id ?? throw new InvalidDataException($"{path}: id is required");
        if (id != System.IO.Path.GetFileName(caseDir))
            throw new InvalidDataException($"{path}: id '{id}' does not match folder name");
        if (string.IsNullOrWhiteSpace(dto.Prompt))
            throw new InvalidDataException($"{path}: prompt is required");

        var mustFind = (dto.MustFind ?? []).Select((e, i) =>
        {
            if (string.IsNullOrWhiteSpace(e.Rule) || string.IsNullOrWhiteSpace(e.File))
                throw new InvalidDataException($"{path}: must_find[{i}] needs rule and file");
            (int First, int Last) Range(List<int> l, string key) =>
                l.Count == 2 && l[0] >= 1 && l[1] >= l[0]
                    ? (l[0], l[1])
                    : throw new InvalidDataException($"{path}: must_find[{i}].{key} must be [first, last] with 1 <= first <= last");

            (int, int)? lines = e.Lines is { Count: > 0 } main ? Range(main, "lines") : null;
            var also = (e.AlsoLines ?? []).Select(l => Range(l, "also_lines")).ToList();
            if (also.Count > 0 && lines is null)
                throw new InvalidDataException($"{path}: must_find[{i}].also_lines needs lines");
            return new Expectation(e.Rule, PathMatching.Normalize(e.File), lines, also, e.AnySeverity);
        }).ToList();

        if (dto.MustNotBlock && mustFind.Count > 0)
            throw new InvalidDataException($"{path}: a must_not_block case cannot have must_find entries");
        if (!dto.MustNotBlock && mustFind.Count == 0)
            throw new InvalidDataException($"{path}: a case must either expect findings or be must_not_block");

        return new CaseSpec(
            id,
            dto.Prompt,
            dto.Origin ?? "seeded",
            dto.Description?.Trim() ?? "",
            mustFind,
            dto.MustNotBlock,
            (dto.ToleratedRules ?? []).ToHashSet(StringComparer.Ordinal),
            caseDir);
    }

    /// <summary>Every case folder under <c>calibration/cases</c>, ordered by ID.</summary>
    public static IReadOnlyList<CaseSpec> LoadAll(string repoRoot)
    {
        var dir = System.IO.Path.Combine(repoRoot, "calibration", "cases");
        if (!System.IO.Directory.Exists(dir)) return [];
        return System.IO.Directory.EnumerateDirectories(dir)
            .OrderBy(d => System.IO.Path.GetFileName(d), StringComparer.Ordinal)
            .Select(Load)
            .ToList();
    }

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    private sealed class CaseYaml
    {
        public string? Id { get; set; }
        public string? Prompt { get; set; }
        public string? Origin { get; set; }
        public string? Description { get; set; }
        public List<ExpectationYaml>? MustFind { get; set; }
        public bool MustNotBlock { get; set; }
        public List<string>? ToleratedRules { get; set; }
    }

    private sealed class ExpectationYaml
    {
        public string? Rule { get; set; }
        public string? File { get; set; }
        public List<int>? Lines { get; set; }
        public List<List<int>>? AlsoLines { get; set; }
        public bool AnySeverity { get; set; }
    }
}

/// <param name="Lines">Inclusive line range; null for "something is missing" expectations, matched on rule and file only.</param>
/// <param name="AlsoLines">Further accepted ranges, for a defect with more than one reasonable location.</param>
/// <param name="AnySeverity">An advisory finding also counts, for a rule that must be reported without blocking.</param>
public sealed record Expectation(string Rule, string File, (int First, int Last)? Lines,
    IReadOnlyList<(int First, int Last)>? AlsoLines = null, bool AnySeverity = false)
{
    public bool AcceptsLine(int? line) =>
        Lines is not { } main
        || (line is { } n && (AlsoLines ?? []).Prepend(main).Any(r => n >= r.First && n <= r.Last));

    public override string ToString() =>
        Lines is { } l
            ? $"{Rule} {File}:{l.First}-{l.Last}{string.Concat((AlsoLines ?? []).Select(r => $" or {r.First}-{r.Last}"))}"
            : $"{Rule} {File}";
}

public static class PathMatching
{
    public static string Normalize(string path)
    {
        var p = path.Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimStart('/');
    }

    /// <summary>
    /// A reported path matches an expected one if equal, or if it ends with "/" + expected. This tolerates
    /// prefixes such as "b/" from diff headers or "before/" from versioned inputs, without matching a
    /// different file that merely shares a file name.
    /// </summary>
    public static bool Matches(string? reported, string expected)
    {
        if (reported is null) return false;
        var r = Normalize(reported);
        return r == expected || r.EndsWith("/" + expected, StringComparison.Ordinal);
    }
}
