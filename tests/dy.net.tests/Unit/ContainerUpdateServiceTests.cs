using dy.net.service;
using Microsoft.Extensions.Configuration;
using System.Net;
using Xunit;

namespace dy.net.tests.Unit;

public class ContainerUpdateServiceTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));
    }
    private static IConfiguration Config(string deploy = "docker", string tag = "latest", string secret = "test-secret") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["deploy"] = deploy, ["tagName"] = tag,
            ["DYSYNC_UPDATER_URL"] = "http://updater:8080/", ["DYSYNC_UPDATER_TOKEN"] = secret
        }).Build();

    [Theory]
    [InlineData("fn", "latest", "secret")]
    [InlineData("docker", "1.2", "secret")]
    [InlineData("docker", "latest", "")]
    public async Task UnsupportedDeploymentCannotTriggerUpdate(string deploy, string tag, string secret)
    {
        var updater = new ContainerUpdateService(Config(deploy, tag, secret), new Factory(_ => throw new Exception("Must not send")));
        Assert.False(updater.Enabled);
        Assert.False(await updater.IsAvailableAsync(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.RequestAsync(default));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task AvailabilityChecksReadOnlyEndpointWithAuthentication(HttpStatusCode status, bool expected)
    {
        var updater = new ContainerUpdateService(Config(), new Factory(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("http://updater:8080/v1/metrics", request.RequestUri.ToString());
            Assert.Equal("Bearer test-secret", request.Headers.Authorization.ToString());
            return new(status);
        }));
        Assert.Equal(expected, await updater.IsAvailableAsync(default));
    }

    [Fact]
    public async Task StoppedUpdaterIsHiddenAndCanBeDetectedAfterStarting()
    {
        var running = false;
        var updater = new ContainerUpdateService(Config(), new Factory(_ =>
            running ? new(HttpStatusCode.OK) : throw new HttpRequestException("Connection refused")));
        Assert.False(await updater.IsAvailableAsync(default));
        running = true;
        Assert.True(await updater.IsAvailableAsync(default));
        running = false;
        Assert.False(await updater.IsAvailableAsync(default));
    }

    [Fact]
    public async Task AuthenticatesAndRejectsDuplicateSubmission()
    {
        var calls = 0;
        var updater = new ContainerUpdateService(Config(), new Factory(request =>
        {
            calls++;
            Assert.Equal("http://updater:8080/v1/update", request.RequestUri.ToString());
            Assert.Equal("Bearer test-secret", request.Headers.Authorization.ToString());
            return new(HttpStatusCode.OK);
        }));
        await updater.RequestAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.RequestAsync(default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FailedRequestCanBeRetried()
    {
        var calls = 0;
        var updater = new ContainerUpdateService(Config(), new Factory(_ => new(++calls == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)));
        await Assert.ThrowsAsync<HttpRequestException>(() => updater.RequestAsync(default));
        await updater.RequestAsync(default);
        Assert.Equal(2, calls);
    }
}
