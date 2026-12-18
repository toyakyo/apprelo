using System.Net;
using AppRelo.Core;

namespace AppRelo.Tests;

public class UpdateCheckerTests
{
    private static string Json(string tag, string url = "https://github.com/toyakyo/apprelo/releases/tag/v1", string extra = "")
        => $$"""{ "tag_name": "{{tag}}", "html_url": "{{url}}", "body": "notes", "published_at": "2026-12-18T00:00:00Z" {{extra}} }""";

    [Theory]
    [InlineData("v0.13.0", "0.12.0", UpdateStatus.Newer)]
    [InlineData("0.12.1", "0.12.0", UpdateStatus.Newer)]
    [InlineData("1.0", "0.99.9", UpdateStatus.Newer)]
    [InlineData("0.12.0", "0.12.0", UpdateStatus.UpToDate)]
    [InlineData("v0.9.0", "0.12.0", UpdateStatus.UpToDate)]
    [InlineData("0.10.0", "0.9.0", UpdateStatus.Newer)]      // numeric, not alphabetical
    public void Versions_are_compared_numerically(string tag, string current, UpdateStatus expected)
        => Assert.Equal(expected, UpdateChecker.Parse(Json(tag), current).Status);

    [Fact]
    public void The_release_details_are_read()
    {
        var result = UpdateChecker.Parse(Json("v0.13.0"), "0.12.0");
        Assert.Equal("0.13.0", result.Release!.Version);
        Assert.Equal("notes", result.Release.Notes);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero), result.Release.Published);
    }

    [Fact]
    public void Prereleases_and_drafts_are_not_offered()
    {
        Assert.Equal(UpdateStatus.NoRelease, UpdateChecker.Parse(Json("v9.0.0", extra: ", \"prerelease\": true"), "0.1.0").Status);
        Assert.Equal(UpdateStatus.NoRelease, UpdateChecker.Parse(Json("v9.0.0", extra: ", \"draft\": true"), "0.1.0").Status);
    }

    [Fact]
    public void A_page_outside_this_project_is_replaced_by_the_releases_page()
    {
        var result = UpdateChecker.Parse(Json("v9.0.0", "https://evil.example/download"), "0.1.0");
        Assert.Equal(UpdateChecker.ReleasesPage, result.Release!.PageUrl);
        Assert.False(UpdateChecker.IsTrustedPage("https://github.com/toyakyo/apprelo-fake/x"));
        Assert.True(UpdateChecker.IsTrustedPage("https://github.com/toyakyo/apprelo/releases/tag/v1"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\":\"latest\"}")]
    public void Unusable_answers_fail_without_throwing(string body)
        => Assert.Equal(UpdateStatus.Failed, UpdateChecker.Parse(body, "0.1.0").Status);

    private sealed class Fake(HttpStatusCode code, string body = "") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task A_404_means_there_is_no_release_yet()
        => Assert.Equal(UpdateStatus.NoRelease, (await new UpdateChecker(new Fake(HttpStatusCode.NotFound)).CheckAsync("0.1.0", default)).Status);

    [Fact]
    public async Task A_server_error_is_a_failure_with_a_message()
    {
        var result = await new UpdateChecker(new Fake(HttpStatusCode.InternalServerError)).CheckAsync("0.1.0", default);
        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Contains("500", result.Error);
    }

    [Fact]
    public async Task A_good_answer_over_http_is_parsed()
        => Assert.Equal(UpdateStatus.Newer, (await new UpdateChecker(new Fake(HttpStatusCode.OK, Json("v5.0.0"))).CheckAsync("0.1.0", default)).Status);
}
