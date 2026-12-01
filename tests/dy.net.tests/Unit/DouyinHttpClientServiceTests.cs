using dy.net.service;
using System.Net;
using Xunit;

namespace dy.net.tests.Unit;

public class DouyinHttpClientServiceTests
{
    private const string VideoUrl = "https://example.test/video.mp4";

    [Fact]
    public async Task RetriesWhenResponseBodyStallsAfterPartialDownload()
    {
        byte[] expected = { 1, 2, 3 };
        var requests = 0;
        using var service = new DouyinHttpClientService(new ClientFactory(() =>
            ++requests == 1 ? new StalledStream() : new MemoryStream(expected)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var path = Path.Combine(Path.GetTempPath(), $"dysync-download-{Guid.NewGuid():N}.mp4");

        try
        {
            var result = await service.DownloadAsync(VideoUrl, path, "test=1",
                cancellationToken: cancellation.Token,
                streamTimeout: TimeSpan.FromMilliseconds(300),
                maxRetryCount: 2,
                initialRetryDelay: TimeSpan.Zero);

            Assert.True(result.Success);
            Assert.Equal(2, requests);
            Assert.Equal(expected, await File.ReadAllBytesAsync(result.ActualSavePath));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task CompletesWhenDataKeepsArrivingBeyondTheIdleTimeout()
    {
        byte[] expected = { 1, 2, 3, 4, 5, 6 };
        using var service = new DouyinHttpClientService(new ClientFactory(() => new SlowStream(expected)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var path = Path.Combine(Path.GetTempPath(), $"dysync-download-{Guid.NewGuid():N}.mp4");

        try
        {
            var result = await service.DownloadAsync(VideoUrl, path, "test=1",
                cancellationToken: cancellation.Token,
                streamTimeout: TimeSpan.FromMilliseconds(500),
                maxRetryCount: 1);

            Assert.True(result.Success);
            Assert.Equal(expected, await File.ReadAllBytesAsync(result.ActualSavePath));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class ClientFactory(Func<Stream> openBody) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(openBody));
    }

    private sealed class Handler(Func<Stream> openBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(openBody())
            });
        }
    }

    private sealed class StalledStream() : MemoryStream(new byte[] { 42 })
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (Position < Length)
                return await base.ReadAsync(buffer, offset, count, cancellationToken);

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class SlowStream(byte[] data) : MemoryStream(data)
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (Position == Length)
                return 0;

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            return await base.ReadAsync(buffer, offset, Math.Min(count, 1), cancellationToken);
        }
    }
}
