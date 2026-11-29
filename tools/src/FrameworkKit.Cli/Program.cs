using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Cli;

public static class Program
{
    private const string Usage = """
        fk calibrate --candidate <repo-root> --out <dir> [options]

          --candidate <dir>       checkout whose policy, prompts and cases are under test (PR head)
          --current <dir>         checkout to compare against (PR base); omit for a baseline run
          --compare-to <file>     previous report.json to compare against instead of a live run (drift / harness upgrades)
          --scope auto|all        auto (default with --current): only what the change affects; all: every case
          --prompt <key>          limit to a prompt (repeatable)
          --case <id>             limit to a case (repeatable)
          --cache <dir>           reuse results keyed by harness, model, prompt and case content
          --replay <dir>          use recorded responses instead of the API (offline testing only)
          --out <dir>             writes report.json, report.md and raw/

        Exit codes: 0 ok, 1 regression, 2 errored (incomplete measurement), 64 usage or configuration error.
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine(Usage + "\n" + ReviewCommands.Usage);
            return args.Length == 0 ? 64 : 0;
        }

        if (args[0] is not ("calibrate" or "review-event"))
        {
            Console.Error.WriteLine($"unknown command '{args[0]}'\n\n{Usage}\n{ReviewCommands.Usage}");
            return 64;
        }

        try
        {
            if (args[0] == "review-event")
                return await ReviewCommands.RunAsync(ReviewCommands.Options.Parse(args[1..]), null, null, null, CancellationToken.None);

            var options = CalibrateOptions.Parse(args[1..]);
            return await Calibrate(options, CancellationToken.None);
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine($"usage error: {e.Message}\n\n{(args[0] == "review-event" ? ReviewCommands.Usage : Usage)}");
            return 64;
        }
        catch (Exception e) when (e is PolicyException or InvalidDataException or GitException)
        {
            Console.Error.WriteLine($"configuration error: {e.Message}");
            return 64;
        }
        catch (ModelUnavailableException e)
        {
            // Same class as an outage: no verdict was reached. Never reported as pass or fail.
            Console.Error.WriteLine($"review service unavailable: {e.Message}");
            return 2;
        }
    }

    internal static async Task<int> Calibrate(CalibrateOptions o, CancellationToken ct, IModelClient? client = null)
    {
        var candidate = ReviewConfiguration.Load("candidate", o.Candidate);
        var current = o.Current is null ? null : ReviewConfiguration.Load("current", o.Current);
        var previous = o.CompareTo is null ? null : CalibrationReport.FromJson(File.ReadAllText(o.CompareTo));

        var mode = o.Scope ?? (current is null ? ScopeMode.All : ScopeMode.Auto);
        var plan = ScopePlanner.Plan(candidate, current, mode, o.Prompts, o.Cases, comparingToPreviousReport: previous is not null);

        Console.WriteLine($"calibration: {plan.Cases.Count} case(s) in scope, {candidate.Policy.Calibration.RunsPerCase} run(s) each" +
                          (current is null ? "" : $", {plan.Cases.Count(c => c.CompareWithCurrent)} compared with current"));

        client ??= o.Replay is not null ? new ReplayModelClient(o.Replay) : AnthropicMessagesClient.FromEnvironment();

        Directory.CreateDirectory(o.Out);
        var runner = new CalibrationRunner(client, o.Cache, Path.Combine(o.Out, "raw"), Console.Out);
        var runs = await runner.RunAsync(plan, candidate, current, ct);

        var report = CalibrationReport.Build(runs, plan, candidate, current, previous, DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(Path.Combine(o.Out, "report.json"), report.ToJson(), ct);
        var markdown = report.ToMarkdown();
        await File.WriteAllTextAsync(Path.Combine(o.Out, "report.md"), markdown, ct);

        // In GitHub Actions, also publish the report as the job summary.
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            await File.AppendAllTextAsync(summary, markdown, ct);

        Console.WriteLine(markdown);
        return report.ExitCode;
    }
}

internal sealed record CalibrateOptions(
    string Candidate,
    string? Current,
    string? CompareTo,
    ScopeMode? Scope,
    IReadOnlySet<string> Prompts,
    IReadOnlySet<string> Cases,
    string? Cache,
    string? Replay,
    string Out)
{
    public static CalibrateOptions Parse(string[] args)
    {
        string? candidate = null, current = null, compareTo = null, cache = null, replay = null, outDir = null;
        ScopeMode? scope = null;
        var prompts = new HashSet<string>(StringComparer.Ordinal);
        var cases = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{args[i]} needs a value");
            switch (args[i])
            {
                case "--candidate": candidate = Next(); break;
                case "--current": current = Next(); break;
                case "--compare-to": compareTo = Next(); break;
                case "--cache": cache = Next(); break;
                case "--replay": replay = Next(); break;
                case "--out": outDir = Next(); break;
                case "--prompt": prompts.Add(Next()); break;
                case "--case": cases.Add(Next()); break;
                case "--scope":
                    scope = Next() switch
                    {
                        "auto" => ScopeMode.Auto,
                        "all" => ScopeMode.All,
                        var s => throw new UsageException($"--scope must be auto or all, got '{s}'"),
                    };
                    break;
                default: throw new UsageException($"unknown option '{args[i]}'");
            }
        }

        if (candidate is null) throw new UsageException("--candidate is required");
        if (outDir is null) throw new UsageException("--out is required");
        if (current is not null && compareTo is not null)
            throw new UsageException("use either --current or --compare-to, not both");
        if (scope == ScopeMode.Auto && current is null)
            throw new UsageException("--scope auto needs --current");

        return new CalibrateOptions(candidate, current, compareTo, scope, prompts, cases, cache, replay, outDir);
    }
}

internal sealed class UsageException(string message) : Exception(message);
