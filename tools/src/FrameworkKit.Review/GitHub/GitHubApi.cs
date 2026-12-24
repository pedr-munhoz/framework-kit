using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.GitHub;

public sealed record PullRequestInfo(
    int Number, string Title, string Body, IReadOnlyList<string> Labels, string AuthorLogin,
    string BaseSha, string HeadSha, string HeadRepository, bool Open, string BaseRef, string DefaultBranch,
    string? MergeCommitSha = null);

public sealed record CheckRunInfo(long Id, string HeadSha, string? Conclusion, string? Text, DateTimeOffset? CompletedAt, string? Summary = null);

/// <summary>InProgress is a check run without a conclusion yet; it satisfies no required check.</summary>
public enum CheckConclusion { Success, Failure, ActionRequired, InProgress }

public interface IGitHubApi
{
    Task<PullRequestInfo> GetPullRequestAsync(int number, CancellationToken ct);
    Task<IReadOnlyList<int>> ListOpenPullRequestsAsync(CancellationToken ct);
    Task<string> GetBranchHeadAsync(string branch, CancellationToken ct);
    Task<IssueInfo?> GetIssueAsync(int number, CancellationToken ct);
    Task<IReadOnlyList<IssueComment>> ListIssueCommentsAsync(int number, CancellationToken ct);
    Task<CheckRunInfo?> GetLatestCheckRunAsync(string headSha, string name, CancellationToken ct);
    Task CreateCheckRunAsync(string headSha, string name, CheckConclusion conclusion, string title, string summary, string text, CancellationToken ct);
    Task UpsertCommentAsync(int number, string marker, string body, CancellationToken ct);
    Task<IReadOnlyList<PullRequestInfo>> ListPullRequestsForCommitAsync(string sha, CancellationToken ct);
}

/// <summary>Minimal GitHub REST client. Check runs need a GitHub App installation token (framework-bot).</summary>
public sealed class GitHubRestClient : IGitHubApi
{
    private readonly HttpClient _http;
    private readonly string _repo;
    private readonly long _appId;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <param name="appId">The framework-bot App. Only check runs written by it are read back.</param>
    public GitHubRestClient(HttpClient http, string repository, string token, long appId, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _delay = delay ?? Task.Delay;
        _appId = appId;
        _http = http;
        _repo = repository;
        _http.BaseAddress ??= new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("framework-kit-fk/0.1");
    }

    public static GitHubRestClient FromEnvironment(string repository)
    {
        var token = Environment.GetEnvironmentVariable("GH_TOKEN") ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("GH_TOKEN is not set");
        if (!long.TryParse(Environment.GetEnvironmentVariable("FRAMEWORK_BOT_APP_ID"), out var appId))
            throw new InvalidOperationException("FRAMEWORK_BOT_APP_ID is not set");
        var api = Environment.GetEnvironmentVariable("GITHUB_API_URL") ?? "https://api.github.com";
        return new GitHubRestClient(new HttpClient { BaseAddress = new Uri(api.TrimEnd('/') + "/") }, repository, token, appId);
    }

    public async Task<PullRequestInfo> GetPullRequestAsync(int number, CancellationToken ct)
    {
        var pr = await GetJson($"repos/{_repo}/pulls/{number}", ct);
        return new PullRequestInfo(
            number,
            pr["title"]?.GetValue<string>() ?? "",
            pr["body"]?.GetValue<string>() ?? "",
            (pr["labels"] as JsonArray ?? []).Select(l => l!["name"]!.GetValue<string>()).ToList(),
            pr["user"]?["login"]?.GetValue<string>() ?? "",
            pr["base"]!["sha"]!.GetValue<string>(),
            pr["head"]!["sha"]!.GetValue<string>(),
            pr["head"]?["repo"]?["full_name"]?.GetValue<string>() ?? "",
            pr["state"]?.GetValue<string>() == "open",
            pr["base"]!["ref"]!.GetValue<string>(),
            pr["base"]!["repo"]!["default_branch"]!.GetValue<string>(),
            pr["merge_commit_sha"]?.GetValue<string>());
    }

    public async Task<string> GetBranchHeadAsync(string branch, CancellationToken ct) =>
        (await GetJson($"repos/{_repo}/git/ref/heads/{branch}", ct))["object"]!["sha"]!.GetValue<string>();

    public async Task<IReadOnlyList<int>> ListOpenPullRequestsAsync(CancellationToken ct)
    {
        var result = new List<int>();
        for (var page = 1; ; page++)
        {
            var items = (JsonArray)await GetJson($"repos/{_repo}/pulls?state=open&per_page=100&page={page}", ct);
            result.AddRange(items.Select(i => i!["number"]!.GetValue<int>()));
            if (items.Count < 100) return result;
        }
    }

    public async Task<IssueInfo?> GetIssueAsync(int number, CancellationToken ct)
    {
        using var resp = await SendAsync(() => _http.GetAsync($"repos/{_repo}/issues/{number}", ct), ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        var issue = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))!;
        return new IssueInfo(number, issue["title"]?.GetValue<string>() ?? "", issue["body"]?.GetValue<string>() ?? "");
    }

    public async Task<IReadOnlyList<IssueComment>> ListIssueCommentsAsync(int number, CancellationToken ct)
    {
        var result = new List<IssueComment>();
        for (var page = 1; ; page++)
        {
            var items = (JsonArray)await GetJson($"repos/{_repo}/issues/{number}/comments?per_page=100&page={page}", ct);
            result.AddRange(items.Select(c => new IssueComment(
                c!["id"]!.GetValue<long>(),
                c["user"]?["login"]?.GetValue<string>() ?? "",
                c["body"]?.GetValue<string>() ?? "",
                DateTimeOffset.Parse(c["created_at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture),
                c["html_url"]?.GetValue<string>() ?? "",
                c["updated_at"]?.GetValue<string>() != c["created_at"]!.GetValue<string>())));
            if (items.Count < 100) return result;
        }
    }

    public async Task<CheckRunInfo?> GetLatestCheckRunAsync(string headSha, string name, CancellationToken ct)
    {
        var list = await GetJson($"repos/{_repo}/commits/{headSha}/check-runs?check_name={Uri.EscapeDataString(name)}&app_id={_appId}&filter=latest&per_page=1", ct);
        if (list["check_runs"] is not JsonArray { Count: > 0 } runs) return null;
        var id = runs[0]!["id"]!.GetValue<long>();
        var run = await GetJson($"repos/{_repo}/check-runs/{id}", ct);
        if (run["app"]?["id"]?.GetValue<long>() != _appId) return null;
        return new CheckRunInfo(
            id,
            run["head_sha"]!.GetValue<string>(),
            run["conclusion"]?.GetValue<string>(),
            run["output"]?["text"]?.GetValue<string>(),
            run["completed_at"]?.GetValue<string>() is { } c ? DateTimeOffset.Parse(c, System.Globalization.CultureInfo.InvariantCulture) : null,
            run["output"]?["summary"]?.GetValue<string>());
    }

    public async Task CreateCheckRunAsync(string headSha, string name, CheckConclusion conclusion, string title, string summary, string text, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["name"] = name,
            ["head_sha"] = headSha,
            ["status"] = conclusion == CheckConclusion.InProgress ? "in_progress" : "completed",
            ["output"] = new JsonObject
            {
                ["title"] = Clip(title, 255),
                ["summary"] = Clip(summary, 65_000),
                ["text"] = Clip(text, 65_000),
            },
        };
        if (conclusion != CheckConclusion.InProgress)
            body["conclusion"] = conclusion switch
            {
                CheckConclusion.Success => "success",
                CheckConclusion.ActionRequired => "action_required",
                _ => "failure",
            };
        using var resp = await SendAsync(() => _http.PostAsJsonAsync($"repos/{_repo}/check-runs", body, ct), ct);
        await EnsureOk(resp, ct);
    }

    public async Task UpsertCommentAsync(int number, string marker, string body, CancellationToken ct)
    {
        var existing = (await ListIssueCommentsAsync(number, ct))
            .LastOrDefault(c => c.Body.Contains(marker, StringComparison.Ordinal) && c.AuthorLogin.EndsWith("[bot]", StringComparison.Ordinal));
        var payload = new JsonObject { ["body"] = Clip(body, 65_000) };
        using var resp = await SendAsync(() => existing is null
            ? _http.PostAsJsonAsync($"repos/{_repo}/issues/{number}/comments", payload, ct)
            : _http.PatchAsJsonAsync($"repos/{_repo}/issues/comments/{existing.Id}", payload, ct), ct);
        await EnsureOk(resp, ct);
    }

    public async Task<IReadOnlyList<PullRequestInfo>> ListPullRequestsForCommitAsync(string sha, CancellationToken ct)
    {
        var items = (JsonArray)await GetJson($"repos/{_repo}/commits/{sha}/pulls", ct);
        var numbers = items.Select(i => i!["number"]!.GetValue<int>()).ToList();
        var result = new List<PullRequestInfo>();
        foreach (var n in numbers) result.Add(await GetPullRequestAsync(n, ct));
        return result;
    }

    private async Task<JsonNode> GetJson(string url, CancellationToken ct)
    {
        using var resp = await SendAsync(() => _http.GetAsync(url, ct), ct);
        await EnsureOk(resp, ct);
        return JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))!;
    }

    /// <summary>One brief error must not discard a finished review: server errors and network failures are retried.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var last = attempt == Backoff.Length;
            try
            {
                var response = await send();
                if ((int)response.StatusCode < 500 || last) return response;
                response.Dispose();
            }
            catch (HttpRequestException) when (!last) { }
            catch (TaskCanceledException) when (!last && !ct.IsCancellationRequested) { }   // timeout
            await _delay(Backoff[attempt], ct);
        }
    }

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var text = await resp.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException($"GitHub API {(int)resp.StatusCode} {resp.RequestMessage?.RequestUri}: {Clip(text, 300)}");
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
