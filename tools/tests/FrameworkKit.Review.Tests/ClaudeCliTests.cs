using System.ComponentModel;
using System.Text.Json.Nodes;
using FrameworkKit.Review.Model;

namespace FrameworkKit.Review.Tests;

/// <summary>Answers process runs from a function and records what was asked for.</summary>
internal sealed class FakeRunner(Func<ProcessSpec, ProcessResult> answer) : IProcessRunner
{
    public List<ProcessSpec> Runs { get; } = [];

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        lock (Runs) Runs.Add(spec);
        return answer(spec);
    }
}

public class ClaudeCliModelClientTests
{
    private const string Token = "sk-ant-oat01-SECRET-TOKEN-VALUE";

    private static readonly Dictionary<string, string> Host = new()
    {
        ["PATH"] = "/usr/bin",
        ["HOME"] = "/home/dev",
        ["CLAUDE_CODE_OAUTH_TOKEN"] = Token,
        ["GH_TOKEN"] = "ghs_secret",
        ["GITHUB_TOKEN"] = "ghs_secret2",
        ["ANTHROPIC_API_KEY"] = "sk-ant-api-secret",
        ["ANTHROPIC_AUTH_TOKEN"] = "bearer",
        ["ANTHROPIC_BASE_URL"] = "https://elsewhere.example",
        ["ANTHROPIC_MODEL"] = "claude-other-1",
        ["CLAUDE_CODE_USE_BEDROCK"] = "1",
        ["CLAUDE_CODE_EFFORT_LEVEL"] = "low",
    };

    private sealed class FixedLocator : IClaudeCliLocator
    {
        public List<string> Asked { get; } = [];
        public Task<string> LocateAsync(string version, CancellationToken ct)
        {
            Asked.Add(version);
            return Task.FromResult("/opt/claude");
        }
    }

    private static ModelRequest Request() =>
        new("claude-sonnet-5-5", "SYSTEM PROMPT", "USER MESSAGE ✓", 8000, null, "pr1/code/run1",
            new ClaudeCliSettings("2.1.332", "medium"));

    private static JsonObject Success() => new()
    {
        ["type"] = "result",
        ["is_error"] = false,
        ["result"] = "{\"verdict\":\"pass\"}",
        ["num_turns"] = 1,
        ["stop_reason"] = "end_turn",
        ["usage"] = new JsonObject
        {
            ["input_tokens"] = 10,
            ["cache_creation_input_tokens"] = 200,
            ["cache_read_input_tokens"] = 3000,
            ["output_tokens"] = 42,
        },
        ["modelUsage"] = new JsonObject { ["claude-sonnet-5-5"] = new JsonObject() },
    };

    private static ClaudeCliModelClient Client(FakeRunner runner, IClaudeCliLocator? locator = null) =>
        new(runner, locator ?? new FixedLocator(), Host, TimeSpan.FromMinutes(7));

    private static Task<ModelUnavailableException> Fails(Func<ProcessSpec, ProcessResult> answer) =>
        Assert.ThrowsAsync<ModelUnavailableException>(
            () => Client(new FakeRunner(answer)).CompleteAsync(Request(), CancellationToken.None));

    [Fact]
    public async Task Runs_the_pinned_cli_with_everything_but_the_prompt_turned_off()
    {
        string? system = null;
        var workingFolderWasEmpty = false;
        var runner = new FakeRunner(spec =>
        {
            var args = spec.Arguments.ToList();
            system = File.ReadAllText(args[args.IndexOf("--system-prompt-file") + 1]);
            workingFolderWasEmpty = !Directory.EnumerateFileSystemEntries(spec.WorkingDirectory).Any();
            return new ProcessResult(0, Success().ToJsonString(), "");
        });
        var locator = new FixedLocator();

        await Client(runner, locator).CompleteAsync(Request(), CancellationToken.None);

        var run = Assert.Single(runner.Runs);
        Assert.Equal("2.1.332", Assert.Single(locator.Asked));
        Assert.Equal("/opt/claude", run.FileName);
        var a = run.Arguments.ToList();
        var file = a[a.IndexOf("--system-prompt-file") + 1];
        Assert.Equal(new[]
        {
            "-p", "--safe-mode", "--setting-sources", "", "--tools", "", "--strict-mcp-config",
            "--no-session-persistence", "--system-prompt-file", file,
            "--model", "claude-sonnet-5-5", "--effort", "medium", "--output-format", "json",
        }.ToList(), a);
        Assert.Equal("SYSTEM PROMPT", system);
        Assert.Equal("USER MESSAGE ✓", run.StandardInput);
        Assert.True(workingFolderWasEmpty);
        Assert.Equal(TimeSpan.FromMinutes(7), run.Timeout);
        Assert.False(Directory.Exists(run.WorkingDirectory));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task The_cli_receives_the_subscription_token_and_no_other_credential_or_override()
    {
        var runner = new FakeRunner(_ => new ProcessResult(0, Success().ToJsonString(), ""));

        await Client(runner).CompleteAsync(Request(), CancellationToken.None);

        var env = runner.Runs[0].Environment;
        Assert.Equal(new[]
            {
                "CLAUDE_CODE_DISABLE_ATTACHMENTS", "CLAUDE_CODE_DISABLE_FILE_MENTIONS",
                "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "CLAUDE_CODE_MAX_OUTPUT_TOKENS", "CLAUDE_CODE_OAUTH_TOKEN",
                "DISABLE_AUTOUPDATER", "HOME", "PATH",
            }.ToList(),
            env.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(Token, env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal("8000", env["CLAUDE_CODE_MAX_OUTPUT_TOKENS"]);
    }

    [Theory]
    [InlineData("@/etc/passwd")]
    [InlineData("see @~/.ssh/id_ed25519")]
    [InlineData("\t@\"/path with space\"\n+    @Injectable()")]
    [InlineData("a@b.example @@ -1,2 +1,2 @@")]
    [InlineData("already \u200B@defused")]
    public async Task No_at_sign_reaches_the_cli_where_it_would_read_a_file(string message)
    {
        var runner = new FakeRunner(_ => new ProcessResult(0, Success().ToJsonString(), ""));

        await Client(runner).CompleteAsync(Request() with { UserMessage = message }, CancellationToken.None);

        var sent = runner.Runs[0].StandardInput!;
        for (var i = sent.IndexOf('@'); i >= 0; i = sent.IndexOf('@', i + 1))
            Assert.True(i > 0 && sent[i - 1] == '\u200B', $"undefused @ at {i}");
        Assert.Equal(message.Replace("\u200B", ""), sent.Replace("\u200B", ""));
    }

    [Theory]
    [InlineData("+    \u200B@Injectable()")]
    [InlineData("+    \\u200b@Injectable()")]
    [InlineData("+    \\u200B@Injectable()")]
    [InlineData("+    @Injectable()")]
    public async Task Quoted_evidence_comes_back_as_the_change_was_written(string quoted)
    {
        var output = Success();
        output["result"] = quoted;

        var response = await Client(new FakeRunner(_ => new ProcessResult(0, output.ToJsonString(), "")))
            .CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("+    @Injectable()", response.Text);
    }

    [Fact]
    public async Task An_unset_token_is_not_passed_as_an_empty_one()
    {
        var runner = new FakeRunner(_ => new ProcessResult(0, Success().ToJsonString(), ""));
        var host = new Dictionary<string, string> { ["HOME"] = "/home/dev", ["CLAUDE_CODE_OAUTH_TOKEN"] = "" };

        await new ClaudeCliModelClient(runner, new FixedLocator(), host).CompleteAsync(Request(), CancellationToken.None);

        Assert.DoesNotContain("CLAUDE_CODE_OAUTH_TOKEN", runner.Runs[0].Environment.Keys);
    }

    [Fact]
    public async Task Reads_the_answer_and_counts_cached_input_as_input()
    {
        var response = await Client(new FakeRunner(_ => new ProcessResult(0, Success().ToJsonString(), "")))
            .CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("{\"verdict\":\"pass\"}", response.Text);
        Assert.Equal("end_turn", response.StopReason);
        Assert.Equal(3210, response.InputTokens);
        Assert.Equal(42, response.OutputTokens);
    }

    [Theory]
    [InlineData("is_error", "true", "reported an error")]
    [InlineData("is_error", null, "reported an error")]
    [InlineData("is_error", "\"false\"", "could not be read")]
    [InlineData("result", null, "no 'result'")]
    [InlineData("result", "{}", "could not be read")]
    [InlineData("num_turns", "4", "expected 1 turn, got 4")]
    [InlineData("num_turns", null, "expected 1 turn, got none")]
    [InlineData("modelUsage", null, "pinned model")]
    [InlineData("modelUsage", "{}", "pinned model")]
    [InlineData("modelUsage", "{\"claude-sonnet-5\":{}}", "pinned model")]
    [InlineData("modelUsage", "{\"claude-sonnet-5-5\":{},\"claude-haiku-5-5\":{}}", "claude-haiku-5-5")]
    [InlineData("usage", "{\"input_tokens\":\"many\"}", "could not be read")]
    public async Task Anything_but_one_clean_answer_from_the_pinned_model_is_no_verdict(string field, string? value, string expected)
    {
        var output = Success();
        if (value is null) output.Remove(field);
        else output[field] = JsonNode.Parse(value);

        var error = await Fails(_ => new ProcessResult(0, output.ToJsonString(), ""));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task A_failing_exit_code_is_no_verdict_even_with_a_success_payload()
    {
        var error = await Fails(_ => new ProcessResult(1, Success().ToJsonString(), ""));

        Assert.Contains("exit 1", error.Message);
    }

    [Fact]
    public async Task A_usage_limit_reports_the_status_and_the_reason()
    {
        var error = await Fails(_ => new ProcessResult(1,
            """{"type":"result","is_error":true,"api_error_status":429,"result":"You've hit your session limit"}""", ""));

        Assert.Contains("status 429", error.Message);
        Assert.Contains("session limit", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Not logged in")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("{\"is_error\":false")]
    [InlineData("{\"is_error\":false,\"is_error\":true}")]
    public async Task Output_that_is_not_the_expected_json_is_no_verdict(string stdout)
    {
        await Fails(_ => new ProcessResult(0, stdout, ""));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(270)]
    [InlineData(290)]
    [InlineData(600)]
    public async Task The_token_never_appears_in_an_error(int padding)
    {
        var noise = new string('x', padding) + Token + " rejected " + Token;

        var plain = await Fails(_ => new ProcessResult(1, "", noise));
        var json = await Fails(_ => new ProcessResult(1,
            new JsonObject { ["is_error"] = true, ["result"] = noise }.ToJsonString(), ""));
        var thrown = await Fails(_ => throw new IOException(noise));

        foreach (var message in new[] { plain.Message, json.Message, thrown.Message })
            Assert.DoesNotContain("sk-ant-oat", message);
    }

    [Fact]
    public async Task A_timeout_or_a_cli_that_cannot_start_is_no_verdict_and_leaves_nothing_behind()
    {
        string? folder = null;
        var slow = await Fails(spec => { folder = spec.WorkingDirectory; throw new TimeoutException("did not finish within 10 minutes"); });
        var missing = await Fails(_ => throw new Win32Exception("No such file or directory"));

        Assert.Contains("did not finish", slow.Message);
        Assert.Contains("No such file", missing.Message);
        Assert.False(Directory.Exists(folder!));
    }

    [Fact]
    public async Task Cancellation_is_not_reported_as_an_outage()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var client = Client(new FakeRunner(_ => new ProcessResult(0, "", "")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteAsync(Request(), cancelled.Token));
    }

    [Fact]
    public async Task A_request_without_cli_settings_is_a_programming_error()
    {
        var client = Client(new FakeRunner(_ => new ProcessResult(0, "", "")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.CompleteAsync(Request() with { Cli = null }, CancellationToken.None));
    }
}

public sealed class ClaudeCliLocatorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fk-locator-").FullName;
    private string Bin => Path.Combine(_root, "bin");
    private string Cache => Path.Combine(_root, "cache");
    private string Installed(string v) => Path.Combine(Cache, v, "node_modules", ".bin", "claude");

    public ClaudeCliLocatorTests() => Directory.CreateDirectory(Bin);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }

    private Dictionary<string, string> Host(string? path = null) => new()
    {
        ["PATH"] = path ?? Bin,
        ["HOME"] = _root,
        ["CLAUDE_CODE_OAUTH_TOKEN"] = "token",
        ["GH_TOKEN"] = "gh",
        ["ANTHROPIC_API_KEY"] = "key",
    };

    /// <summary>A machine where each executable reports a version, and npm "installs" the asked version.</summary>
    private FakeRunner Machine(Dictionary<string, string> versions, int npmExit = 0, string? npmInstalls = null) => new(spec =>
    {
        if (spec.FileName.EndsWith("npm", StringComparison.Ordinal))
        {
            if (npmExit != 0) return new ProcessResult(npmExit, "", "E404 not found");
            var version = spec.Arguments[^1].Split('@')[^1];
            var binary = Path.Combine(spec.Arguments[2], "node_modules", ".bin", "claude");
            Touch(binary);
            versions[binary] = npmInstalls ?? version;
            return new ProcessResult(0, "added 1 package", "");
        }
        return versions.TryGetValue(spec.FileName, out var v)
            ? new ProcessResult(0, $"{v} (Claude Code)\n", "")
            : new ProcessResult(127, "", "broken");
    });

    private ClaudeCliLocator Locator(FakeRunner runner, Dictionary<string, string>? host = null) =>
        new(runner, host ?? Host(), Cache);

    private Dictionary<string, string> OnPath(string version)
    {
        var claude = Path.Combine(Bin, "claude");
        Touch(claude);
        Touch(Path.Combine(Bin, "npm"));
        return new() { [claude] = version };
    }

    [Fact]
    public async Task Uses_the_cli_on_path_when_it_is_the_pinned_version()
    {
        var runner = Machine(OnPath("2.1.332"));

        var found = await Locator(runner).LocateAsync("2.1.332", CancellationToken.None);

        Assert.Equal(Path.Combine(Bin, "claude"), found);
        Assert.Equal("--version", Assert.Single(runner.Runs).Arguments.Single());
    }

    [Theory]
    [InlineData("2.1.333")]
    [InlineData("2.1.33")]
    [InlineData("2.1.3320")]
    public async Task Installs_the_pinned_version_when_path_has_another(string other)
    {
        var runner = Machine(OnPath(other));

        var found = await Locator(runner).LocateAsync("2.1.332", CancellationToken.None);

        Assert.Equal(Installed("2.1.332"), found);
        var npm = Assert.Single(runner.Runs, r => r.FileName.EndsWith("npm", StringComparison.Ordinal));
        var folder = Path.Combine(Cache, "2.1.332");
        Assert.Equal(new[] { "install", "--prefix", folder, "--no-audit", "--no-fund", "@anthropic-ai/claude-code@2.1.332" }.ToList(),
            npm.Arguments.ToList());
        Assert.Equal(folder, npm.WorkingDirectory);
    }

    [Fact]
    public async Task Neither_npm_nor_a_version_check_receives_a_credential()
    {
        var runner = Machine(OnPath("1.0.0"));

        await Locator(runner).LocateAsync("2.1.332", CancellationToken.None);

        Assert.All(runner.Runs, r => Assert.Equal(new[] { "HOME", "PATH" }.ToList(),
            r.Environment.Keys.Order(StringComparer.Ordinal).ToList()));
    }

    [Fact]
    public async Task Reuses_an_installed_copy_and_installs_each_version_once()
    {
        var versions = OnPath("1.0.0");
        var runner = Machine(versions);
        var locator = Locator(runner);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => locator.LocateAsync("2.1.332", CancellationToken.None)));
        var runsAfterFirst = runner.Runs.Count;
        await locator.LocateAsync("2.1.332", CancellationToken.None);
        Assert.Equal(runsAfterFirst, runner.Runs.Count);                       // remembered
        await Locator(runner).LocateAsync("2.1.332", CancellationToken.None);  // a new process finds the copy
        await locator.LocateAsync("2.1.400", CancellationToken.None);

        Assert.Equal(new[] { "@anthropic-ai/claude-code@2.1.332", "@anthropic-ai/claude-code@2.1.400" }.ToList(),
            runner.Runs.Where(r => r.FileName.EndsWith("npm", StringComparison.Ordinal)).Select(r => r.Arguments[^1]).ToList());
    }

    [Fact]
    public async Task A_broken_installed_copy_is_reinstalled()
    {
        var runner = Machine(OnPath("1.0.0"));
        Touch(Installed("2.1.332"));   // present, but does not run

        var found = await Locator(runner).LocateAsync("2.1.332", CancellationToken.None);

        Assert.Equal(Installed("2.1.332"), found);
        Assert.Single(runner.Runs, r => r.FileName.EndsWith("npm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_install_is_no_verdict_and_is_tried_again_next_time()
    {
        var runner = Machine(OnPath("1.0.0"), npmExit: 1);
        var locator = Locator(runner);

        var first = await Assert.ThrowsAsync<ModelUnavailableException>(() => locator.LocateAsync("2.1.332", CancellationToken.None));
        await Assert.ThrowsAsync<ModelUnavailableException>(() => locator.LocateAsync("2.1.332", CancellationToken.None));

        Assert.Contains("E404", first.Message);
        Assert.Equal(2, runner.Runs.Count(r => r.FileName.EndsWith("npm", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_install_that_yields_another_version_is_rejected()
    {
        var runner = Machine(OnPath("1.0.0"), npmInstalls: "2.1.999");

        var error = await Assert.ThrowsAsync<ModelUnavailableException>(
            () => Locator(runner).LocateAsync("2.1.332", CancellationToken.None));

        Assert.Contains("does not report that version", error.Message);
    }

    [Fact]
    public async Task Without_npm_a_missing_version_is_no_verdict()
    {
        var runner = Machine([]);

        var error = await Assert.ThrowsAsync<ModelUnavailableException>(
            () => Locator(runner).LocateAsync("2.1.332", CancellationToken.None));

        Assert.Contains("npm is not on PATH", error.Message);
    }

    [Fact]
    public async Task A_relative_path_entry_is_never_searched()
    {
        // The same folder as Bin, written relative to the current directory.
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), Bin);
        var runner = Machine(OnPath("2.1.332"));

        await Assert.ThrowsAsync<ModelUnavailableException>(
            () => Locator(runner, Host(relative)).LocateAsync("2.1.332", CancellationToken.None));

        Assert.Empty(runner.Runs);
    }
}

/// <summary>The real runner, against /bin/sh. The harness runs on Linux (developer machine and CI).</summary>
public class SystemProcessRunnerTests
{
    private static ProcessSpec Shell(string script, string? input = null, TimeSpan? timeout = null) => new(
        "/bin/sh", ["-c", script], Path.GetTempPath(),
        new Dictionary<string, string> { ["PATH"] = "/usr/bin:/bin", ["ONLY"] = "this" },
        input, timeout ?? TimeSpan.FromSeconds(30));

    private static Task<ProcessResult> Run(ProcessSpec spec) => new SystemProcessRunner().RunAsync(spec, CancellationToken.None);

    [Fact]
    public async Task Passes_input_as_utf8_without_a_byte_order_mark_and_captures_both_streams()
    {
        var result = await Run(Shell("cat; echo oops >&2; exit 3", "héllo ✓"));

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("héllo ✓", result.StandardOutput);
        Assert.Equal("oops\n", result.StandardError);
    }

    [Fact]
    public async Task The_child_environment_is_exactly_what_was_given()
    {
        var result = await Run(Shell("echo \"${ONLY}|${HOME:-unset}\""));

        Assert.Equal("this|unset\n", result.StandardOutput);
    }

    [Fact]
    public async Task A_child_that_exits_without_reading_a_large_input_still_reports_its_result()
    {
        var result = await Run(Shell("echo no; exit 2", new string('a', 4_000_000)));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("no\n", result.StandardOutput);
    }

    [Fact]
    public async Task Large_input_and_output_do_not_deadlock()
    {
        var input = new string('a', 4_000_000);

        var result = await Run(Shell("cat", input));

        Assert.Equal(input.Length, result.StandardOutput.Length);
    }

    [Fact]
    public async Task A_timeout_kills_the_whole_process_tree()
    {
        var marker = Path.Combine(Path.GetTempPath(), "fk-orphan-" + Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAsync<TimeoutException>(
            () => Run(Shell($"(sleep 2; touch {marker}) & wait", timeout: TimeSpan.FromMilliseconds(300))));
        await Task.Delay(TimeSpan.FromSeconds(3));

        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Cancellation_stops_the_process()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;

        try
        {
            await new SystemProcessRunner().RunAsync(Shell("sleep 20"), cancel.Token);
            Assert.Fail("expected cancellation");
        }
        catch (OperationCanceledException) { }

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_missing_executable_throws_what_the_client_expects()
    {
        var spec = Shell("true") with { FileName = "/nonexistent/claude" };

        await Assert.ThrowsAsync<Win32Exception>(() => Run(spec));
    }
}
