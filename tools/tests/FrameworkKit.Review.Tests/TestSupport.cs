using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Tests;

internal static class Kit
{
    /// <summary>The kit root: the folder holding policy/review.yaml, prompts/ and calibration/.</summary>
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "policy", "review.yaml")) &&
                Directory.Exists(Path.Combine(dir.FullName, "calibration", "cases")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("kit root not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The model the kit's policy pins, so tests do not repeat it.</summary>
    public static string Model { get; } = Policy.ReviewPolicy.Load(Root).Model;

    public static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
}

/// <summary>A throwaway copy of the kit's policy, prompts and calibration folders.</summary>
internal sealed class KitCopy : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "fk-test-" + Guid.NewGuid().ToString("N")[..8]);

    public KitCopy()
    {
        foreach (var folder in new[] { "policy", "prompts", "calibration" })
            CopyDir(Path.Combine(Kit.Root, folder), Path.Combine(Root, folder));
    }

    public string PathOf(string relative) => Path.Combine(Root, relative);

    public void Replace(string relative, string oldText, string newText)
    {
        var p = PathOf(relative);
        var text = File.ReadAllText(p);
        if (!text.Contains(oldText, StringComparison.Ordinal))
            throw new InvalidOperationException($"'{oldText}' not found in {relative}");
        File.WriteAllText(p, text.Replace(oldText, newText, StringComparison.Ordinal));
    }

    public static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target, overwrite: true);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}

internal static class Make
{
    public static Finding F(string rule, string? file, int? line, Severity severity = Severity.Blocking) =>
        new(rule, severity, file, line, null, "{}");

    public static ReviewResult Ok(params Finding[] findings) =>
        new(ReviewStatus.Ok, ReviewResult.ComputeVerdict(findings, []), findings, [], [], null, 0, 0, 1, null);

    public static ReviewResult Errored() => ReviewResult.Errored("model unavailable: test", 1);

    public static CaseSpec Case(bool mustNotBlock = false, string[]? tolerated = null, params Expectation[] mustFind) =>
        new("T-1", "code", "seeded", "", mustFind, mustNotBlock,
            (tolerated ?? []).ToHashSet(StringComparer.Ordinal), "/nonexistent");

    public static Expectation E(string rule, string file, int? first = null, int? last = null) =>
        new(rule, file, first is null ? null : (first.Value, last ?? first.Value));

    /// <summary>A replay folder: the "good" responses at its root, overlaid with one scenario's files.</summary>
    public static string Replay(string scenario)
    {
        var dir = Path.Combine(Path.GetTempPath(), "fk-replay-" + Guid.NewGuid().ToString("N")[..8]);
        KitCopy.CopyDir(Path.Combine(Kit.Fixtures, "replay", "good"), dir);
        if (scenario != "good")
            KitCopy.CopyDir(Path.Combine(Kit.Fixtures, "replay", scenario), dir);
        return dir;
    }
}
