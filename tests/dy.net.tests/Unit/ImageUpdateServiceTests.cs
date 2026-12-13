using dy.net.service;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Xunit;

namespace dy.net.tests.Unit;

public class ImageUpdateServiceTests
{
    [Theory]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", true, true)]
    [InlineData("2026-01-02T00:00:00Z", "2026-01-01T00:00:00Z", true, false)]
    [InlineData("2026-01-01T08:00:00+08:00", "2026-01-01T00:00:00Z", true, false)]
    [InlineData(null, "2026-01-02T00:00:00Z", false, false)]
    [InlineData("invalid", "2026-01-02T00:00:00Z", false, false)]
    [InlineData("2026-01-01T00:00:00Z", null, false, false)]
    public void ComparesActualBuildTime(string current, string remote, bool comparable, bool update)
    {
        var result = ImageUpdateService.Compare(current, remote);
        Assert.Equal(comparable, result.CanCompare);
        Assert.Equal(update, result.HasUpdate);
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request));
    }
    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> response) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(response));
    }
    private static IConfiguration Configuration(string source = "tencent", string time = "2026-01-01T00:00:00Z") => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
    { ["tagName"] = "latest", ["deploy"] = "docker", ["DYSYNC_BUILD_TIME"] = time, ["DYSYNC_IMAGE_SOURCE"] = source }).Build();
    private static HttpResponseMessage Catalog(string source, string builtAt = "2026-01-02T00:00:00Z", string changelog = null)
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        var repo = source == "dockerhub" ? "jianzhichu/dysync.net" : arch == "arm64" ? "jianzhichu/dysync_arm" : "jianzhichu/dysync";
        var image = new { tag = "latest", image = "image:latest", architecture = arch, builtAt, pushedAt = "2026-01-03T00:00:00Z", imageId = "config-digest", changelog };
        var body = JsonSerializer.Serialize(new { code = 0, data = new { source, repository = repo, architecture = arch, current = image, images = new[] { image } } });
        return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
    [Theory]
    [InlineData("tencent")]
    [InlineData("dockerhub")]
    public async Task AlwaysUsesTencentAndCachesUnlessForced(string source)
    {
        var requests = new List<string>();
        var service = new ImageUpdateService(new Factory(request => { requests.Add(request.RequestUri!.ToString()); return Catalog("tencent"); }), Configuration(source));
        var result = await service.CheckAsync(CancellationToken.None);
        Assert.True(result.CanCompare);
        Assert.True(result.HasUpdate);
        Assert.Equal("tencent", result.Source);
        Assert.NotNull(result.LatestPushedAt);
        Assert.Contains("source=tencent", requests.Single());
        Assert.StartsWith("http://nas.synology2023.online:10108/api/docker/dysync/v2?", requests.Single());
        await service.CheckAsync(CancellationToken.None);
        Assert.Single(requests);
        await service.CheckAsync(CancellationToken.None, force: true);
        Assert.Equal(2, requests.Count);
    }
    [Fact]
    public async Task RejectsCatalogFromAnotherSource()
    {
        var service = new ImageUpdateService(new Factory(_ => Catalog("dockerhub")), Configuration("dockerhub"));
        var result = await service.CheckAsync(CancellationToken.None);
        Assert.False(result.CanCompare);
        Assert.False(result.HasUpdate);
    }
    [Fact]
    public async Task PushTimeIsDisplayedButNeverComparedWithLocalBuildTime()
    {
        var service = new ImageUpdateService(new Factory(_ => Catalog("tencent", null)), Configuration());
        var result = await service.CheckAsync(CancellationToken.None);
        Assert.NotNull(result.LatestPushedAt);
        Assert.Null(result.LatestBuiltAt);
        Assert.False(result.HasUpdate);
        Assert.False(result.CanCompare);
    }
    [Fact]
    public async Task LegacySourceSettingDoesNotChangeUpdateAuthority()
    {
        var config = Configuration();
        int count = 0;
        var service = new ImageUpdateService(new Factory(request => { count++; return Catalog(request.RequestUri!.Query.Contains("source=dockerhub") ? "dockerhub" : "tencent"); }), config);
        await service.CheckAsync(CancellationToken.None);
        config["DYSYNC_IMAGE_SOURCE"] = "dockerhub";
        Assert.Equal("tencent", (await service.CheckAsync(CancellationToken.None)).Source);
        Assert.Equal(1, count);
    }
    [Fact]
    public async Task ReturnsChangelogForLatestImage()
    {
        var service = new ImageUpdateService(new Factory(_ => Catalog("tencent", changelog: "修复 A|优化 B")), Configuration());
        var result = await service.CheckAsync(CancellationToken.None);
        Assert.Equal("修复 A|优化 B", result.Changelog);
    }

    [Fact]
    public void DescribesRateLimitClearly()
    {
        var error = new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests);
        Assert.Equal("版本服务请求过于频繁，请稍后重试", ImageUpdateService.DescribeFailure(error));
    }

    [Fact]
    public async Task KeepsLastSuccessfulResultWhenRateLimited()
    {
        var calls = 0;
        var service = new ImageUpdateService(new Factory(_ => ++calls == 1
            ? Catalog("tencent", changelog: "新版本内容")
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests)), Configuration());

        var first = await service.CheckAsync(CancellationToken.None);
        Assert.True(first.HasUpdate);

        var second = await service.CheckAsync(CancellationToken.None, force: true);
        Assert.True(second.HasUpdate);
        Assert.Equal("新版本内容", second.Changelog);
    }

    [Fact]
    public async Task RegistryFailureDoesNotReportAnUpdate()
    {
        var service = new ImageUpdateService(new Factory(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)), Configuration());
        var result = await service.CheckAsync(CancellationToken.None);
        Assert.False(result.CanCompare);
        Assert.False(result.HasUpdate);
        Assert.NotEmpty(result.Message);
    }
}
