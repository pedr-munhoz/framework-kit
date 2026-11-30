using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FrameworkKit.Review.Model;

/// <summary>
/// Runs one review as one <c>claude -p</c> call, authenticated by a Claude subscription. The CLI gets the
/// versioned prompt as its system prompt and the rendered change on stdin, in an empty folder, with tools,
/// settings, MCP servers and session storage turned off.
///
/// Turning tools off is not enough: the CLI also expands <c>@path</c> mentions in its input by reading those
/// files itself, and the input is written by whoever wrote the change. Two independent defenses stop that, the
/// CLI's attachment switches and <see cref="DefuseMentions"/>. <c>tools/tests/cli-isolation</c> checks each
/// one against the real CLI.
///
/// Anything short of one clean answer from the pinned model is <see cref="ModelUnavailableException"/>: no
/// verdict. The CLI retries on its own, so there is no retry loop here.
/// </summary>
public sealed class ClaudeCliModelClient(
    IProcessRunner runner,
    IClaudeCliLocator locator,
    IReadOnlyDictionary<string, string> hostEnvironment,
    TimeSpan? timeout = null) : IModelClient
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromMinutes(10);

    public static ClaudeCliModelClient FromEnvironment()
    {
        var environment = Environment.GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string)(e.Value ?? ""), StringComparer.Ordinal);
        var installRoot = environment.GetValueOrDefault("FK_CLI_CACHE") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create), "fk", "claude-cli");
        var runner = new SystemProcessRunner();
        return new ClaudeCliModelClient(runner, new ClaudeCliLocator(runner, environment, installRoot, Console.Out), environment);
    }

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
    {
        var settings = request.Cli
                       ?? throw new InvalidOperationException("the request has no claude-cli settings");
        try
        {
            return await RunAsync(request, settings, ct);
        }
        catch (ModelUnavailableException e)
        {
            // The message ends up in logs and in a check run, so the token is removed whatever produced it.
            var message = Redact(e.Message);
            Console.Error.WriteLine($"  {request.TraceTag}: {message}");
            throw new ModelUnavailableException(message);
        }
    }

    private async Task<ModelResponse> RunAsync(ModelRequest request, ClaudeCliSettings settings, CancellationToken ct)
    {
        var binary = await locator.LocateAsync(settings.Version, ct);
        string? scratch = null;
        try
        {
            // An empty working folder: nothing from a checkout can be discovered by the CLI.
            scratch = Directory.CreateTempSubdirectory("fk-review-").FullName;
            var work = Directory.CreateDirectory(Path.Combine(scratch, "cwd")).FullName;
            var systemPrompt = Path.Combine(scratch, "system.md");
            await File.WriteAllTextAsync(systemPrompt, request.SystemPrompt, ct);

            var environment = ChildEnvironment.ForReview(hostEnvironment);
            environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = request.MaxOutputTokens.ToString(CultureInfo.InvariantCulture);
            environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
            environment["DISABLE_AUTOUPDATER"] = "1";
            environment["CLAUDE_CODE_DISABLE_ATTACHMENTS"] = "1";
            environment["CLAUDE_CODE_DISABLE_FILE_MENTIONS"] = "1";

            var result = await runner.RunAsync(new ProcessSpec(
                binary,
                [
                    "-p", "--safe-mode", "--setting-sources", "", "--tools", "", "--strict-mcp-config",
                    "--no-session-persistence", "--system-prompt-file", systemPrompt,
                    "--model", request.Model, "--effort", settings.Effort, "--output-format", "json",
                ],
                work,
                environment,
                DefuseMentions(request.UserMessage),
                _timeout), ct);

            var response = Parse(request.Model, result);
            return response with { Text = RestoreMentions(response.Text) };
        }
        catch (Exception e) when (e is TimeoutException or IOException or Win32Exception or UnauthorizedAccessException)
        {
            throw new ModelUnavailableException($"claude could not complete: {e.Message}", e);
        }
        finally
        {
            if (scratch is not null)
            {
                try { Directory.Delete(scratch, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private const string ZeroWidthSpace = "\u200B";

    /// <summary>
    /// Puts an invisible character before every <c>@</c>. The CLI treats an <c>@</c> as a mention when white
    /// space (or some punctuation) precedes it; a zero-width space is neither.
    /// </summary>
    internal static string DefuseMentions(string text) =>
        text.Replace("@", ZeroWidthSpace + "@", StringComparison.Ordinal);

    /// <summary>
    /// Undoes <see cref="DefuseMentions"/> where the model quotes the input, so quoted evidence matches the
    /// change as written. Covers the character itself and its JSON escape.
    /// </summary>
    internal static string RestoreMentions(string text) =>
        text.Replace(ZeroWidthSpace + "@", "@", StringComparison.Ordinal)
            .Replace("\\u200b@", "@", StringComparison.OrdinalIgnoreCase);

    internal ModelResponse Parse(string model, ProcessResult result)
    {
        try
        {
            if (JsonNode.Parse(result.StandardOutput) is not JsonObject root)
                throw NoJson(result);

            var text = root["result"]?.GetValue<string>();
            if (result.ExitCode != 0 || root["is_error"]?.GetValue<bool>() != false)
                throw new ModelUnavailableException(
                    $"claude reported an error (exit {result.ExitCode}, status {root["api_error_status"]?.ToJsonString() ?? "none"}): " +
                    Excerpt(text ?? root["subtype"]?.ToString() ?? result.StandardError));
            if (text is null)
                throw new ModelUnavailableException("claude output has no 'result'");

            // The pin is only real if the model that answered is the model that was asked for, and only it.
            var used = (root["modelUsage"] as JsonObject)?.Select(kv => kv.Key).ToList() ?? [];
            if (used.Count != 1 || used[0] != model)
                throw new ModelUnavailableException(
                    $"pinned model is '{model}', but the CLI reports usage of [{string.Join(", ", used)}]");

            // More turns mean the CLI continued or retried by itself: the answer is not one clean review.
            var turns = root["num_turns"]?.GetValue<int>();
            if (turns != 1)
                throw new ModelUnavailableException(
                    $"expected 1 turn, got {turns?.ToString(CultureInfo.InvariantCulture) ?? "none"}" +
                    " (the answer may have exceeded parameters.max_output_tokens)");

            var usage = root["usage"];
            int Count(string name) => usage?[name]?.GetValue<int>() ?? 0;
            return new ModelResponse(
                text,
                root["stop_reason"]?.GetValue<string>(),
                Count("input_tokens") + Count("cache_creation_input_tokens") + Count("cache_read_input_tokens"),
                Count("output_tokens"));
        }
        catch (JsonException)
        {
            throw NoJson(result);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException)
        {
            // A field of an unexpected type, or a duplicate key: the output format is not the one pinned.
            throw new ModelUnavailableException($"claude output could not be read: {e.Message}", e);
        }
    }

    private ModelUnavailableException NoJson(ProcessResult result) => new(
        $"claude exited {result.ExitCode} without JSON output: {Excerpt(result.StandardError + "\n" + result.StandardOutput)}");

    // Redacted before it is shortened, so a cut can never leave part of the token behind.
    private string Excerpt(string s) => ChildEnvironment.Short(Redact(s));

    private string Redact(string s) =>
        hostEnvironment.GetValueOrDefault(ChildEnvironment.TokenVariable) is { Length: > 0 } token
            ? s.Replace(token, "[token]", StringComparison.Ordinal)
            : s;
}
