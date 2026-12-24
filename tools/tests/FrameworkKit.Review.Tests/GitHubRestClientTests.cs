using System.Net;
using System.Text;
using FrameworkKit.Review.GitHub;

namespace FrameworkKit.Review.Tests;

public class GitHubRestClientTests
{
    private sealed class Stub(Func<string, string> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request.RequestUri.AbsolutePath), Encoding.UTF8, "application/json"),
            });
        }
    }

    private static Stub Runs(int writtenBy) => new(path => path.EndsWith("/check-runs", StringComparison.Ordinal)
        ? """{"check_runs":[{"id":5}]}"""
        : "{\"head_sha\":\"abc\",\"conclusion\":\"success\",\"app\":{\"id\":" + writtenBy + "},\"output\":{\"text\":\"t\"}}");

    private static Task<CheckRunInfo?> Latest(Stub stub) =>
        new GitHubRestClient(new HttpClient(stub), "dev/catalogue", "token", appId: 42)
            .GetLatestCheckRunAsync("abc", "ai-review", CancellationToken.None);

    [Fact]
    public async Task Check_runs_are_looked_up_for_the_bot_app()
    {
        var stub = Runs(writtenBy: 42);

        Assert.Equal("t", (await Latest(stub))!.Text);
        Assert.Contains("app_id=42", stub.Requests[0]);
    }

    [Fact]
    public async Task A_check_run_from_another_app_is_not_read() => Assert.Null(await Latest(Runs(writtenBy: 7)));
}
