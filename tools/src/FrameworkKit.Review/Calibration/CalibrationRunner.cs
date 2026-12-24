using System.Reflection;
using System.Text.Json;
using FrameworkKit.Review.Inputs;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Calibration;

public sealed record CaseRun(PlannedCase Planned, CaseScore? Current, CaseScore Candidate,
    IReadOnlyList<ReviewResult> CurrentResults, IReadOnlyList<ReviewResult> CandidateResults);

/// <summary>
/// Executes a plan. Both configurations review the candidate's version of each case, so a comparison
/// always holds the inputs fixed and varies only the review behavior.
/// </summary>
public sealed class CalibrationRunner(
    IModelClient client,
    string? cacheDir = null,
    string? rawOutputDir = null,
    TextWriter? log = null)
{
    public static string HarnessVersion { get; } =
        typeof(CalibrationRunner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public async Task<IReadOnlyList<CaseRun>> RunAsync(
        CalibrationPlan plan,
        ReviewConfiguration candidate,
        ReviewConfiguration? current,
        CancellationToken ct)
    {
        // The change under test cannot lower how often its own cases are run.
        var runs = Math.Max(candidate.Policy.Calibration.RunsPerCase, current?.Policy.Calibration.RunsPerCase ?? 0);
        var gate = new SemaphoreSlim(Math.Max(1, candidate.Policy.Calibration.Parallelism));

        var tasks = plan.Cases.Select(async planned =>
        {
            var input = CaseInputLoader.Load(planned.Case.InputsDirectory);

            var candidateResults = await RunConfig(candidate, planned.Case, input, runs, gate, ct);
            IReadOnlyList<ReviewResult> currentResults = [];
            if (planned.CompareWithCurrent && current is not null)
                currentResults = await RunConfig(current, planned.Case, input, runs, gate, ct);

            return new CaseRun(
                planned,
                currentResults.Count > 0 ? Scorer.ScoreCase(planned.Case, currentResults) : null,
                Scorer.ScoreCase(planned.Case, candidateResults),
                currentResults,
                candidateResults);
        });

        return await Task.WhenAll(tasks);
    }

    private async Task<IReadOnlyList<ReviewResult>> RunConfig(
        ReviewConfiguration config, CaseSpec spec, ReviewInput input, int runs, SemaphoreSlim gate, CancellationToken ct)
    {
        var reviewer = new Reviewer(client, config.Policy);
        var prompt = config.Prompts[spec.Prompt];

        var results = await Task.WhenAll(Enumerable.Range(1, runs).Select(async n =>
        {
            var key = CacheKey(config, spec, n);
            if (TryReadCache(key) is { } cached)
            {
                log?.WriteLine($"  {config.Label}/{spec.Id}/run{n}: cached");
                return cached;
            }

            await gate.WaitAsync(ct);
            try
            {
                var tag = $"{config.Label}/{spec.Id}/run{n}";
                var result = await reviewer.ReviewAsync(prompt, input, tag, ct);
                log?.WriteLine($"  {tag}: {result.Status}{(result.Verdict is { } v ? " " + v : "")}");
                WriteRaw(config.Label, spec.Id, n, result);
                if (result.Status == ReviewStatus.Ok) WriteCache(key, result);
                return result;
            }
            finally
            {
                gate.Release();
            }
        }));

        return results;
    }

    private static string CacheKey(ReviewConfiguration config, CaseSpec spec, int run) =>
        Hashing.Sha256($"{HarnessVersion}|{config.BehaviorFingerprint(spec.Prompt)}|{spec.ContentHash}|{run}");

    private ReviewResult? TryReadCache(string key)
    {
        if (cacheDir is null) return null;
        var path = Path.Combine(cacheDir, key + ".json");
        return File.Exists(path) ? JsonSerializer.Deserialize<ReviewResult>(File.ReadAllText(path), JsonDefaults.Options) : null;
    }

    private void WriteCache(string key, ReviewResult result)
    {
        if (cacheDir is null) return;
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(cacheDir, key + ".json"), JsonSerializer.Serialize(result, JsonDefaults.Options));
    }

    private void WriteRaw(string label, string caseId, int run, ReviewResult result)
    {
        if (rawOutputDir is null) return;
        var dir = Path.Combine(rawOutputDir, label, caseId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"run{run}.json"), JsonSerializer.Serialize(result, JsonDefaults.Options));
    }
}
