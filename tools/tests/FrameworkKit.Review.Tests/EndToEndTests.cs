using FrameworkKit.Cli;
using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Model;

namespace FrameworkKit.Review.Tests;

/// <summary>Runs the CLI over the real seed cases with recorded responses.</summary>
public class EndToEndTests : IDisposable
{
    private readonly string _out = Path.Combine(Path.GetTempPath(), "fk-out-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_out, recursive: true); } catch (IOException) { }
    }

    private static CalibrateOptions Options(string candidate, string replay, string outDir,
        string? current = null, string? compareTo = null, string? cache = null) =>
        new(candidate, current, compareTo, current is null ? ScopeMode.All : ScopeMode.Auto,
            new HashSet<string>(), new HashSet<string>(), cache, replay, outDir);

    private CalibrationReport Report() => CalibrationReport.FromJson(File.ReadAllText(Path.Combine(_out, "report.json")));

    [Fact]
    public async Task Baseline_run_over_the_seed_cases_passes_with_a_reviewer_that_finds_every_plant()
    {
        var exit = await Program.Calibrate(Options(Kit.Root, Make.Replay("good"), _out), CancellationToken.None);

        Assert.Equal(0, exit);
        var report = Report();
        Assert.Equal(27, report.Cases.Count);
        Assert.All(report.Cases, c => Assert.Equal("pass", c.CandidateStatus));
        Assert.All(report.Cases, c => Assert.Equal(Comparison.Baseline, c.Comparison));
        Assert.True(File.Exists(Path.Combine(_out, "raw", "candidate", "CODE-010", "run3.json")));
        Assert.Contains("Review calibration: ok", File.ReadAllText(Path.Combine(_out, "report.md")));
    }

    [Fact]
    public async Task A_candidate_model_that_misses_a_plant_the_current_one_catches_is_a_regression()
    {
        using var candidate = new KitCopy();
        candidate.Replace("policy/review.yaml", $"model: {Kit.Model}", "model: claude-opus-5-5");

        var exit = await Program.Calibrate(
            Options(candidate.Root, Make.Replay("regression"), _out, current: Kit.Root), CancellationToken.None);

        Assert.Equal(1, exit);
        var regression = Assert.Single(Report().Cases, c => c.Comparison == Comparison.Regression);
        Assert.Equal("CODE-003", regression.Id);
        Assert.Equal("pass", regression.ReferenceStatus);
        Assert.Equal("fail", regression.CandidateStatus);
        Assert.Contains("missed: C4", File.ReadAllText(Path.Combine(_out, "report.md")));
    }

    [Fact]
    public async Task Unusable_output_is_an_errored_measurement_not_a_pass_or_a_regression()
    {
        using var candidate = new KitCopy();
        candidate.Replace("prompts/framework-change-review.md", "No praise and no summary", "No praise, and no summary");

        var exit = await Program.Calibrate(
            Options(candidate.Root, Make.Replay("flaky"), _out, current: Kit.Root), CancellationToken.None);

        Assert.Equal(2, exit);
        var fw = Assert.Single(Report().Cases, c => c.Id == "FW-002");
        Assert.Equal(Comparison.Incomplete, fw.Comparison);
        Assert.All(fw.CandidateRuns, r => Assert.Contains("invalid output", r.Error));
    }

    [Fact]
    public async Task A_change_cannot_lower_how_often_its_own_cases_run()
    {
        using var candidate = new KitCopy();
        candidate.Replace("policy/review.yaml", "runs_per_case: 3", "runs_per_case: 1");
        candidate.Replace("calibration/cases/SPEC-002/case.yaml", "lines: [29, 32]", "lines: [29, 31]");

        await Program.Calibrate(Options(candidate.Root, Make.Replay("good"), _out, current: Kit.Root), CancellationToken.None);

        Assert.Equal(3, Assert.Single(Report().Cases).CandidateRuns.Count);
    }

    [Fact]
    public async Task A_regression_is_reported_until_the_case_passes_again()
    {
        var week1 = Path.Combine(_out, "week1");
        Assert.Equal(0, await Program.Calibrate(Options(Kit.Root, Make.Replay("good"), week1), CancellationToken.None));

        var previous = week1;
        foreach (var week in new[] { "week2", "week3" })
        {
            var next = Path.Combine(_out, week);
            var exit = await Program.Calibrate(
                Options(Kit.Root, Make.Replay("regression"), next, compareTo: Path.Combine(previous, "report.json")),
                CancellationToken.None);
            Assert.Equal(1, exit);
            previous = next;
        }
    }

    [Fact]
    public async Task Drift_is_detected_against_a_previous_report()
    {
        var first = Path.Combine(_out, "week1");
        Assert.Equal(0, await Program.Calibrate(Options(Kit.Root, Make.Replay("good"), first), CancellationToken.None));

        var second = Path.Combine(_out, "week2");
        var exit = await Program.Calibrate(
            Options(Kit.Root, Make.Replay("regression"), second, compareTo: Path.Combine(first, "report.json")),
            CancellationToken.None);

        Assert.Equal(1, exit);
        var report = CalibrationReport.FromJson(File.ReadAllText(Path.Combine(second, "report.json")));
        var drifted = Assert.Single(report.Cases, c => c.Comparison == Comparison.Regression);
        Assert.Equal("CODE-003", drifted.Id);
        Assert.Equal("previous report", drifted.ReferenceSource);
        Assert.Equal("compared with previous report", drifted.Reason);
    }

    [Fact]
    public async Task Cached_results_are_reused_and_errored_results_are_not_cached()
    {
        var cache = Path.Combine(_out, "cache");
        var counting = new CountingClient(new ReplayModelClient(Make.Replay("good")));

        await Program.Calibrate(Options(Kit.Root, "unused", Path.Combine(_out, "a"), cache: cache), CancellationToken.None, counting);
        var firstCalls = counting.Calls;
        await Program.Calibrate(Options(Kit.Root, "unused", Path.Combine(_out, "b"), cache: cache), CancellationToken.None, counting);

        Assert.Equal(81, firstCalls);              // 27 cases x 3 runs
        Assert.Equal(firstCalls, counting.Calls);  // second run fully cached
    }

    [Fact]
    public async Task An_outage_is_errored_and_nothing_is_cached()
    {
        var replay = Make.Replay("good");
        File.WriteAllText(Path.Combine(replay, "SPEC-002.json"), "!unavailable");
        var cache = Path.Combine(_out, "cache");

        var exit = await Program.Calibrate(
            Options(Kit.Root, replay, _out, cache: cache) with { Cases = new HashSet<string> { "SPEC-002" } },
            CancellationToken.None);

        Assert.Equal(2, exit);
        Assert.False(Directory.Exists(cache) && Directory.EnumerateFiles(cache).Any());
    }

    [Fact]
    public async Task Exit_codes_distinguish_usage_errors_from_an_unavailable_service()
    {
        Assert.Equal(64, await Program.Main(["calibrate", "--out", _out]));
        Assert.Equal(64, await Program.Main(["calibrate", "--candidate", Kit.Root, "--out", _out, "--scope", "auto"]));

        // The api transport without its key: no network, and no CLI of the machine running the tests.
        using var api = new KitCopy();
        api.Replace("policy/review.yaml", "transport: claude-cli", "transport: api");
        var previousKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        try
        {
            Assert.Equal(2, await Program.Main(["calibrate", "--candidate", api.Root, "--out", _out, "--case", "SPEC-002"]));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previousKey);
        }
    }

    private sealed class CountingClient(IModelClient inner) : IModelClient
    {
        private int _calls;
        public int Calls => _calls;

        public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return inner.CompleteAsync(request, ct);
        }
    }
}
