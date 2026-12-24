using System.Text.RegularExpressions;
using FrameworkKit.Review.Model;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace FrameworkKit.Review.Policy;

/// <summary>The parsed <c>policy/review.yaml</c>. Only the fields the harness acts on are modelled.</summary>
public sealed record ReviewPolicy(
    int Version,
    string Model,
    ModelParameters Parameters,
    IReadOnlyDictionary<string, PromptEntry> Prompts,
    int MaxInputChars,
    CalibrationSettings Calibration,
    GateSettings Gate,
    InputSettings Inputs,
    ClaudeCliSettings? Cli = null)
{
    public static ReviewPolicy Load(string repoRoot)
    {
        var path = Path.Combine(repoRoot, "policy", "review.yaml");
        if (!File.Exists(path))
            throw new PolicyException($"review policy not found: {path}");

        ReviewYaml dto;
        try
        {
            dto = Deserializer.Deserialize<ReviewYaml>(File.ReadAllText(path))
                  ?? throw new PolicyException($"review policy is empty: {path}");
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            // A misspelled key must not silently fall back to a default.
            throw new PolicyException($"review.yaml: line {e.Start.Line}: {e.InnerException?.Message ?? e.Message}");
        }

        if (string.IsNullOrWhiteSpace(dto.Model))
            throw new PolicyException("review.yaml: 'model' is required");
        if (LooksLikeMovingAlias(dto.Model))
            throw new PolicyException($"review.yaml: model '{dto.Model}' looks like a moving alias; pin an exact model ID");
        if (dto.Prompts is null || dto.Prompts.Count == 0)
            throw new PolicyException("review.yaml: 'prompts' must define at least one prompt");

        var prompts = dto.Prompts.ToDictionary(
            kv => kv.Key,
            kv => new PromptEntry(
                kv.Key,
                kv.Value.File ?? throw new PolicyException($"review.yaml: prompts.{kv.Key}.file is required"),
                kv.Value.Version,
                kv.Value.AppliesTo ?? [],
                kv.Value.ContextPolicy ?? []),
            StringComparer.Ordinal);

        var p = dto.Parameters ?? new ParametersYaml();
        var c = dto.Calibration ?? new CalibrationYaml();
        var g = dto.Gate ?? new GateYaml();
        var o = dto.Outage ?? new OutageYaml();
        var l = dto.Limits ?? new LimitsYaml();
        var i = dto.PrInputs ?? new PrInputsYaml();
        var cli = ParseTransport(dto);

        if (g.MinJustificationChars is < 1)
            throw new PolicyException("review.yaml: gate.min_justification_chars must be at least 1");
        if (o.DeferralThresholdHours is < 0)
            throw new PolicyException("review.yaml: outage.deferral_threshold_hours cannot be negative");

        return new ReviewPolicy(
            dto.Version,
            dto.Model.Trim(),
            new ModelParameters(p.MaxOutputTokens ?? 8000, p.Temperature),
            prompts,
            l.MaxInputChars ?? 400_000,
            new CalibrationSettings(
                c.RunsPerCase ?? 3,
                c.MaxAttemptsOnInvalidOutput ?? 2,
                c.Parallelism ?? 4),
            new GateSettings(
                g.CheckName ?? "ai-review",
                g.ApprovalCheckName ?? "developer-approval",
                g.DeveloperLogin ?? "",
                g.MinJustificationChars ?? 15,
                (g.NonOverridableRules ?? ["G1"]).ToHashSet(StringComparer.Ordinal),
                TimeSpan.FromHours(o.DeferralThresholdHours ?? 24),
                o.DeferralLabel ?? "ai-review-deferred"),
            new InputSettings(
                l.MaxFileChars ?? 40_000,
                l.ExcerptContextLines ?? 40,
                (i.MapsDir ?? "maps").Trim('/'),
                (i.SpecsDir ?? "specs").Trim('/'),
                (i.FeedbackDir ?? "feedback").Trim('/')),
            cli);
    }

    /// <summary>Null for the Messages API (the default); the pinned CLI settings for <c>claude-cli</c>.</summary>
    private static ClaudeCliSettings? ParseTransport(ReviewYaml dto)
    {
        switch (dto.Transport?.Trim())
        {
            case null or "" or "api":
                return null;
            case "claude-cli":
                break;
            default:
                throw new PolicyException($"review.yaml: transport '{dto.Transport}' is unknown; use 'api' or 'claude-cli'");
        }

        // The version becomes part of a package spec that is installed and run: nothing but an exact version.
        var version = dto.ClaudeCli?.Version?.Trim() ?? "";
        if (!ExactVersion.IsMatch(version))
            throw new PolicyException("review.yaml: claude_cli.version must pin an exact version, e.g. \"2.1.332\"");
        var effort = dto.ClaudeCli?.Effort?.Trim() ?? "";
        if (!Efforts.Contains(effort))
            throw new PolicyException($"review.yaml: claude_cli.effort must be one of {string.Join(", ", Efforts)}");
        // The CLI accepts short names ("sonnet", "opus") that move between models.
        if (!FullModelId.IsMatch(dto.Model!.Trim()))
            throw new PolicyException($"review.yaml: model '{dto.Model}' is not a full model ID such as 'claude-sonnet-5-5'");
        if (dto.Parameters?.Temperature is not null)
            throw new PolicyException("review.yaml: the claude-cli transport cannot set parameters.temperature; remove it");

        return new ClaudeCliSettings(version, effort);
    }

    private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];
    private static readonly Regex ExactVersion = new(@"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex FullModelId = new(@"\Aclaude-[a-z]+(-[a-z0-9]+)*-[0-9]+(-[0-9]+)*\z", RegexOptions.CultureInvariant);

    /// <summary>Identity of everything in the policy that changes how a review behaves.</summary>
    public string ModelFingerprint() =>
        Hashing.Sha256($"{Model}|{Parameters.MaxOutputTokens}|{Parameters.Temperature?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}|{MaxInputChars}"
                       + (Cli is null ? "" : $"|claude-cli|{Cli.Version}|{Cli.Effort}"));

    internal static bool LooksLikeMovingAlias(string model)
    {
        var m = model.Trim().ToLowerInvariant();
        return m.EndsWith("-latest", StringComparison.Ordinal) || m == "latest" || m.Contains(":latest", StringComparison.Ordinal);
    }

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    // --- YAML shapes -------------------------------------------------------------
    private sealed class ReviewYaml
    {
        public int Version { get; set; }
        public string? Model { get; set; }
        public string? Transport { get; set; }
        public ClaudeCliYaml? ClaudeCli { get; set; }
        public ParametersYaml? Parameters { get; set; }
        public Dictionary<string, PromptYaml>? Prompts { get; set; }
        public LimitsYaml? Limits { get; set; }
        public CalibrationYaml? Calibration { get; set; }
        public GateYaml? Gate { get; set; }
        public OutageYaml? Outage { get; set; }
        public PrInputsYaml? PrInputs { get; set; }
    }

    private sealed class ClaudeCliYaml
    {
        public string? Version { get; set; }
        public string? Effort { get; set; }
    }

    private sealed class GateYaml
    {
        public string? CheckName { get; set; }
        public string? ApprovalCheckName { get; set; }
        public string? DeveloperLogin { get; set; }
        public int? MinJustificationChars { get; set; }
        public List<string>? NonOverridableRules { get; set; }
    }

    private sealed class OutageYaml
    {
        public double? DeferralThresholdHours { get; set; }
        public string? DeferralLabel { get; set; }
    }

    private sealed class PrInputsYaml
    {
        public string? MapsDir { get; set; }
        public string? SpecsDir { get; set; }
        public string? FeedbackDir { get; set; }
    }

    private sealed class ParametersYaml
    {
        public int? MaxOutputTokens { get; set; }
        public double? Temperature { get; set; }
    }

    private sealed class PromptYaml
    {
        public string? File { get; set; }
        public int Version { get; set; }
        public List<string>? AppliesTo { get; set; }
        public List<string>? ContextPolicy { get; set; }
    }

    private sealed class LimitsYaml
    {
        public int? MaxInputChars { get; set; }
        public int? MaxFileChars { get; set; }
        public int? ExcerptContextLines { get; set; }
    }

    private sealed class CalibrationYaml
    {
        public int? RunsPerCase { get; set; }
        public int? MaxAttemptsOnInvalidOutput { get; set; }
        public int? Parallelism { get; set; }
    }
}

public sealed record ModelParameters(int MaxOutputTokens, double? Temperature);

public sealed record PromptEntry(string Key, string File, int Version, IReadOnlyList<string> AppliesTo,
    IReadOnlyList<string> ContextPolicy);

/// <param name="DeveloperLogin">The only account whose /override and /defer comments count.</param>
public sealed record GateSettings(
    string CheckName,
    string ApprovalCheckName,
    string DeveloperLogin,
    int MinJustificationChars,
    IReadOnlySet<string> NonOverridableRules,
    TimeSpan DeferralThreshold,
    string DeferralLabel);

public sealed record InputSettings(
    int MaxFileChars,
    int ExcerptContextLines,
    string MapsDir,
    string SpecsDir,
    string FeedbackDir);

public sealed record CalibrationSettings(int RunsPerCase, int MaxAttemptsOnInvalidOutput, int Parallelism);

public sealed class PolicyException(string message) : Exception(message);
