using FrameworkKit.Review.Git;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

public sealed class KitChangesTests : IDisposable
{
    private const string Kit = "dev/kit";
    private const string Workflow = ".github/workflows/ai-review.yml";
    private readonly string _root = Directory.CreateTempSubdirectory("fk-kit-").FullName;

    private static string Caller(string version, string kit = Kit) =>
        $"jobs:\n  review:\n    uses: {kit}/.github/workflows/review.yml@{version}\n    with:\n      kit-ref: {version}\n";

    private GitRepository Repo(string name, params (string Path, string Content)[][] commits)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        Git(dir, "init", "-q", "-b", "main");
        var n = 0;
        foreach (var files in commits)
        {
            foreach (var (path, content) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, path))!);
                File.WriteAllText(Path.Combine(dir, path), content);
            }
            Git(dir, "add", "-A");
            Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "c");
            Git(dir, "tag", $"v{++n}");
        }
        return new GitRepository(dir);
    }

    private static void Git(string dir, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardError = true };
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
    }

    private string? Describe(string from, string to, int maxChars = 100_000, bool checkout = true)
    {
        var kit = Repo("kit",
            [("tools/src/Gate.cs", "block\n"), ("tools/tests/T.cs", "old test\n"), ("prompts/p.md", "old prompt\n")],
            [("tools/src/Gate.cs", "allow\n"), ("tools/tests/T.cs", "new test\n"), ("prompts/p.md", "new prompt\n")]);
        var project = Repo("project", [(Workflow, Caller(from))], [(Workflow, Caller(to))]);
        return KitChanges.Describe(project, new KitSource(Kit, checkout ? kit : null),
            project.ChangedFiles("v1", "v2"), "v1", "v2", maxChars);
    }

    [Fact]
    public void A_moved_pin_shows_the_harness_diff_without_tests_or_prompts()
    {
        var text = Describe("v1", "v2")!;
        Assert.Contains("-block", text);
        Assert.Contains("+allow", text);
        Assert.DoesNotContain("new test", text);
        Assert.DoesNotContain("new prompt", text);
    }

    [Fact]
    public void An_unmoved_pin_adds_nothing() => Assert.Null(Describe("v1", "v1\n# comment"));

    [Fact]
    public void Another_kit_repository_at_the_same_tag_is_reported()
    {
        var project = Repo("project", [(Workflow, Caller("v1"))], [(Workflow, Caller("v1", "other/kit"))]);

        var text = KitChanges.Describe(project, new KitSource(Kit, null), project.ChangedFiles("v1", "v2"), "v1", "v2", 100_000);

        Assert.Contains("The kit repository changes: dev/kit -> other/kit", text);
    }

    [Fact]
    public void A_version_the_kit_does_not_have_is_said_to_be_unchecked() =>
        Assert.Contains("could not be compared", Describe("v1", "v9"));

    [Fact]
    public void Without_a_checkout_the_versions_are_said_to_be_unchecked() =>
        Assert.Contains("could not be compared", Describe("v1", "v2", checkout: false));

    [Fact]
    public void An_oversized_diff_lists_the_files_instead()
    {
        var text = Describe("v1", "v2", maxChars: 10)!;
        Assert.Contains("too large", text);
        Assert.Contains("tools/src/Gate.cs", text);
        Assert.DoesNotContain("+allow", text);
    }

    [Theory]
    [InlineData("--output=x")]
    [InlineData("v1..v2")]
    [InlineData("v1^{tree}")]
    public void Only_plain_ref_names_are_accepted(string name)
    {
        var pins = KitChanges.Pins($"      kit-ref: {name}\n", Kit);
        Assert.DoesNotContain(pins, p => p.StartsWith('-') || p.Contains('^'));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
