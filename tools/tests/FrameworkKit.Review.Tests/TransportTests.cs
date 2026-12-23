using System.Globalization;
using FrameworkKit.Review.Inputs;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Review.Tests;

public class TransportPolicyTests
{
    private const string Cli = "transport: claude-cli";

    private static ReviewPolicy Load(Action<KitCopy>? change = null)
    {
        using var kit = new KitCopy();
        change?.Invoke(kit);
        return ReviewPolicy.Load(kit.Root);
    }

    [Fact]
    public void The_kit_pins_sonnet_over_the_cli()
    {
        var policy = Load();

        Assert.Equal("claude-sonnet-5-6", policy.Model);
        Assert.Equal(new ClaudeCliSettings("2.1.332", "medium"), policy.Cli);
        Assert.Null(policy.Parameters.Temperature);
    }

    [Theory]
    [InlineData("transport: api")]
    [InlineData("")]
    public void The_api_transport_is_the_default_and_keeps_its_identity(string transport)
    {
        var policy = Load(k => k.Replace("policy/review.yaml", Cli, transport));

        Assert.Null(policy.Cli);
        Assert.Equal(
            Hashing.Sha256(string.Create(CultureInfo.InvariantCulture, $"claude-sonnet-5-6|8000|-|{policy.MaxInputChars}")),
            policy.ModelFingerprint());
    }

    [Fact]
    public void An_unknown_transport_is_rejected()
    {
        Assert.Throws<PolicyException>(() => Load(k => k.Replace("policy/review.yaml", Cli, "transport: sdk")));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("^2.1.332")]
    [InlineData("2.1")]
    [InlineData("2.1.x")]
    [InlineData("2.1.332 --registry=https://x.example")]
    [InlineData("file:../claude")]
    [InlineData("npm:other@1.0.0")]
    [InlineData("")]
    public void Only_an_exact_cli_version_is_accepted(string version)
    {
        Assert.Throws<PolicyException>(() =>
            Load(k => k.Replace("policy/review.yaml", "version: \"2.1.332\"", $"version: \"{version}\"")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData("Medium")]
    public void The_effort_must_be_pinned_to_a_known_level(string effort)
    {
        Assert.Throws<PolicyException>(() =>
            Load(k => k.Replace("policy/review.yaml", "effort: medium", $"effort: \"{effort}\"")));
    }

    [Theory]
    [InlineData("sonnet")]
    [InlineData("opus")]
    [InlineData("opusplan")]
    [InlineData("claude-sonnet")]
    [InlineData("claude-sonnet-5-6[1m]")]
    public void The_cli_needs_a_full_model_id(string model)
    {
        Assert.Throws<PolicyException>(() =>
            Load(k => k.Replace("policy/review.yaml", "model: claude-sonnet-5-6", $"model: \"{model}\"")));
    }

    [Theory]
    [InlineData("claude-opus-5-5")]
    [InlineData("claude-haiku-4-5-20251001")]
    [InlineData("claude-fable-5")]
    public void Full_model_ids_are_accepted(string model)
    {
        Assert.Equal(model, Load(k => k.Replace("policy/review.yaml", "model: claude-sonnet-5-6", $"model: {model}")).Model);
    }

    [Fact]
    public void A_temperature_the_cli_cannot_honor_is_rejected()
    {
        Assert.Throws<PolicyException>(() => Load(k =>
            k.Replace("policy/review.yaml", "max_output_tokens: 8000", "max_output_tokens: 8000\n  temperature: 0")));
    }

    [Theory]
    [InlineData("version: \"2.1.332\"", "version: \"2.1.333\"")]
    [InlineData("effort: medium", "effort: high")]
    [InlineData("transport: claude-cli", "transport: api")]
    public void A_transport_change_compares_every_case_like_a_model_change(string before, string after)
    {
        using var candidate = new KitCopy();
        candidate.Replace("policy/review.yaml", before, after);

        var plan = Calibration.ScopePlanner.Plan(
            Calibration.ReviewConfiguration.Load("candidate", candidate.Root),
            Calibration.ReviewConfiguration.Load("current", Kit.Root),
            Calibration.ScopeMode.Auto, new HashSet<string>(), new HashSet<string>(), false);

        Assert.Equal(5, plan.Cases.Count);
        Assert.All(plan.Cases, c => Assert.True(c.CompareWithCurrent));
    }

    [Fact]
    public async Task A_review_sends_the_policys_cli_settings_with_the_request()
    {
        var config = Calibration.ReviewConfiguration.Load("candidate", Kit.Root);
        var spec = config.Cases.First(c => c.Id == "CODE-011");
        var client = new Recording();

        await new Reviewer(client, config.Policy)
            .ReviewAsync(config.Prompts["code"], CaseInputLoader.Load(spec.InputsDirectory), "t/c/run1", CancellationToken.None);

        Assert.Equal(config.Policy.Cli, client.Last!.Cli);
        Assert.Null(client.Last.Temperature);
    }

    internal sealed class Recording : IModelClient
    {
        public ModelRequest? Last;
        public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new ModelResponse("{}", "end_turn", 1, 1));
        }
    }
}

public class TransportModelClientTests
{
    private static ModelRequest Request(bool cli) =>
        new("claude-sonnet-5-5", "S", "U", 100, null, "t/c/run1", cli ? new ClaudeCliSettings("2.1.332", "medium") : null);

    [Fact]
    public async Task Creates_only_the_client_a_request_needs_and_only_once()
    {
        var api = new TransportPolicyTests.Recording();
        var cli = new TransportPolicyTests.Recording();
        int apiMade = 0, cliMade = 0;
        var client = new TransportModelClient(() => { apiMade++; return api; }, () => { cliMade++; return cli; });
        Assert.Equal(0, apiMade + cliMade);

        await client.CompleteAsync(Request(cli: true), CancellationToken.None);
        await client.CompleteAsync(Request(cli: true), CancellationToken.None);
        Assert.Equal(0, apiMade);
        Assert.Equal(1, cliMade);
        Assert.Null(api.Last);

        await client.CompleteAsync(Request(cli: false), CancellationToken.None);
        Assert.Equal(1, apiMade);
        Assert.Null(api.Last!.Cli);
    }

    [Fact]
    public async Task A_missing_credential_is_reported_by_each_review_that_needs_it()
    {
        var client = new TransportModelClient(
            () => throw new ModelUnavailableException("ANTHROPIC_API_KEY is not set"),
            () => new TransportPolicyTests.Recording());

        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<ModelUnavailableException>(
                () => client.CompleteAsync(Request(cli: false), CancellationToken.None));
        await client.CompleteAsync(Request(cli: true), CancellationToken.None);
    }
}
