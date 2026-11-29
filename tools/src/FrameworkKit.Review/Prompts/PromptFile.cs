using System.Text.RegularExpressions;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Review.Prompts;

/// <summary>
/// A review prompt file. Its header declares name and version; its rule table defines the closed
/// catalog of rule IDs a review output may cite.
/// </summary>
public sealed partial record PromptFile(string Key, string Name, int Version, string Text, IReadOnlySet<string> RuleIds)
{
    public string Identity => $"{Name}@{Version}";
    public string ContentHash => Hashing.Sha256(Hashing.NormalizeNewlines(Text));

    public static PromptFile Load(string repoRoot, PromptEntry entry)
    {
        var path = Path.Combine(repoRoot, entry.File);
        if (!File.Exists(path))
            throw new PolicyException($"prompt file not found for '{entry.Key}': {path}");
        return Parse(entry.Key, File.ReadAllText(path), entry.Version, path);
    }

    public static PromptFile Parse(string key, string text, int declaredVersion, string source = "<memory>")
    {
        var header = HeaderRegex().Match(text);
        if (!header.Success)
            throw new PolicyException($"{source}: missing header '<!-- prompt: <name> | version: <n> ... -->'");

        var name = header.Groups["name"].Value;
        var version = int.Parse(header.Groups["version"].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (version != declaredVersion)
            throw new PolicyException($"{source}: header version {version} does not match review.yaml version {declaredVersion}");

        var rules = RuleRowRegex().Matches(text).Select(m => m.Groups["id"].Value).ToHashSet(StringComparer.Ordinal);
        if (rules.Count == 0)
            throw new PolicyException($"{source}: no rule rows found (expected table rows like '| **C1** | ...')");

        return new PromptFile(key, name, version, text, rules);
    }

    [GeneratedRegex(@"<!--\s*prompt:\s*(?<name>[a-z0-9-]+)\s*\|\s*version:\s*(?<version>\d+)")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^\|\s*\*\*(?<id>[A-Z]+\d+)\*\*\s*\|", RegexOptions.Multiline)]
    private static partial Regex RuleRowRegex();
}
