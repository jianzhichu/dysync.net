using System.Net.Http.Headers;

namespace dy.net.service;

/// <summary>Triggers a dedicated Watchtower instance; Docker access stays outside the app.</summary>
public sealed class ContainerUpdateService
{
    private readonly IConfiguration configuration;
    private readonly IHttpClientFactory clients;
    private readonly SemaphoreSlim gate = new(1, 1);
    private DateTimeOffset? lastRequested;

    public ContainerUpdateService(IConfiguration configuration, IHttpClientFactory clients)
    { this.configuration = configuration; this.clients = clients; }

    public bool Enabled => configuration["deploy"] != "fn"
        && string.Equals(configuration["tagName"], "latest", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(configuration["DYSYNC_UPDATER_URL"], UriKind.Absolute, out var url)
        && (url.Scheme == "http" || url.Scheme == "https")
        && !string.IsNullOrWhiteSpace(configuration["DYSYNC_UPDATER_TOKEN"]);

    /// <summary>Uses the read-only metrics endpoint, never the update endpoint, to probe availability.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken token)
    {
        if (!Enabled) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                configuration["DYSYNC_UPDATER_URL"].TrimEnd('/') + "/v1/metrics");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration["DYSYNC_UPDATER_TOKEN"]);
            using var client = clients.CreateClient();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException)
        { return false; }
    }

    public async Task RequestAsync(CancellationToken token)
    {
        if (!Enabled) throw new InvalidOperationException("当前部署未启用一键更新");
        if (!await gate.WaitAsync(0, token)) throw new InvalidOperationException("更新请求正在提交，请稍候");
        try
        {
            if (lastRequested.HasValue && DateTimeOffset.UtcNow - lastRequested.Value < TimeSpan.FromMinutes(2))
                throw new InvalidOperationException("更新请求已提交，请稍候再试");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                configuration["DYSYNC_UPDATER_URL"].TrimEnd('/') + "/v1/update");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration["DYSYNC_UPDATER_TOKEN"]);
            using var client = clients.CreateClient();
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            lastRequested = DateTimeOffset.UtcNow;
        }
        finally { gate.Release(); }
    }
}
