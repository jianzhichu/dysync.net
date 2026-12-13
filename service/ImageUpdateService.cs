using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using jzc.http.lib;

namespace dy.net.service;

public sealed class ImageUpdateService
{
    private readonly IHttpClientFactory clients;
    private readonly IConfiguration configuration;
    private readonly SemaphoreSlim gate = new(1, 1);
    private ImageUpdateInfo cached;
    private string cachedKey;
    private DateTimeOffset expires;
    public ImageUpdateService(IHttpClientFactory clients, IConfiguration configuration)
    { this.clients = clients; this.configuration = configuration; }
    public sealed record ImageVersion(string Tag, string Image, string Architecture, DateTimeOffset? PushedAt,
        DateTimeOffset? CreatedAt, string ImageId, DateTimeOffset? BuiltAt = null, string Digest = null, string Changelog = null);
    public sealed record VersionCatalog(string Source, string Repository, string Architecture, ImageVersion Current, List<ImageVersion> Images);
    private sealed record ApiResponse(int Code, VersionCatalog Data, string Message);
    public sealed record ImageUpdateInfo(bool CanCompare, bool HasUpdate, DateTimeOffset? CurrentBuiltAt, DateTimeOffset? LatestBuiltAt,
        string Message, DateTimeOffset? LatestPushedAt = null, string Source = null, string Repository = null, string ImageId = null,
        string Changelog = null);
    public static ImageUpdateInfo Compare(string current, string remote)
    {
        var currentTime = ParseTime(current);
        var remoteTime = ParseTime(remote);
        return new(currentTime.HasValue && remoteTime.HasValue, currentTime.HasValue && remoteTime.HasValue && remoteTime > currentTime,
            currentTime, remoteTime, !currentTime.HasValue ? "当前镜像缺少构建时间，暂时无法判断更新" : !remoteTime.HasValue ? "暂未读取到远端构建时间，暂时无法判断更新" : "");
    }
    private static DateTimeOffset? ParseTime(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;

    // Both registries are published together; Tencent is the update authority for every deployment.
    public Task<string> GetSourceAsync() => Task.FromResult("tencent");

    public async Task<VersionCatalog> GetCatalogAsync(CancellationToken token, bool force = false)
    {
        var source = await GetSourceAsync();
        var architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        var tag = configuration["tagName"]?.Trim() ?? "latest";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var client = clients.CreateClient();
        using var response = await JianZhiChuHttpHelper.GetDysyncImageVersions(client, tag, architecture, force, timeout.Token);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(timeout.Token);
        var result = JsonSerializer.Deserialize<ApiResponse>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (result?.Code != 0 || result.Data == null || result.Data.Images == null)
            throw new InvalidOperationException("镜像版本接口暂不可用，请确认 jzc.api 已更新至新版接口");
        var repository = architecture == "arm64" ? "jianzhichu/dysync_arm" : "jianzhichu/dysync";
        if (result.Data.Source != source || result.Data.Architecture != architecture || result.Data.Repository != repository)
            throw new InvalidOperationException("镜像版本接口返回了不同来源或架构的数据");
        return result.Data;
    }

    public static string DescribeFailure(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "版本服务请求过于频繁，请稍后重试",
        HttpRequestException { StatusCode: not null } http => $"版本服务返回 HTTP {(int)http.StatusCode.Value}，请检查 jzc.api 是否已更新并可访问",
        HttpRequestException => "无法连接版本服务，请检查服务器网络、DNS 或代理配置",
        OperationCanceledException => "版本服务请求超时，请稍后重试",
        JsonException => "版本服务返回的数据格式不兼容，请确认 jzc.api 已更新",
        InvalidOperationException => error.Message,
        _ => "版本查询失败，请查看后台日志中的详细原因"
    };
    public async Task<ImageUpdateInfo> CheckAsync(CancellationToken token, bool force = false)
    {
        await gate.WaitAsync(token);
        try
        {
            var currentTime = configuration["DYSYNC_BUILD_TIME"];
            var source = await GetSourceAsync();
            var key = source + ":" + configuration["tagName"] + ":" + currentTime;
            if (!force && cached != null && key == cachedKey && DateTimeOffset.UtcNow < expires) return cached;
            if (!string.Equals(configuration["tagName"], "latest", StringComparison.OrdinalIgnoreCase) || configuration["deploy"] == "fn")
                return Compare(currentTime, null);
            try
            {
                var catalog = await GetCatalogAsync(token, force);
                var remote = catalog.Current;
                cached = Compare(currentTime, remote?.BuiltAt?.ToString("O")) with
                {
                    LatestPushedAt = remote?.PushedAt,
                    Source = source,
                    Repository = catalog.Repository,
                    ImageId = remote?.ImageId,
                    Changelog = remote?.Changelog
                };
                if (remote == null) cached = cached with { Message = "所选仓库中没有当前架构的 latest 标签" };
                expires = DateTimeOffset.UtcNow.AddMinutes(5);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Serilog.Log.Warning(ex, "镜像更新检查失败，来源 {Source}，标签 {Tag}", source, configuration["tagName"]);

                // 限流或临时网络错误时保留上一次成功结果，避免把“有新版本”误报成“检查失败”。
                if (cached != null && cached.CanCompare && key == cachedKey)
                {
                    expires = DateTimeOffset.UtcNow.AddSeconds(30);
                    return cached;
                }

                cached = new(false, false, ParseTime(currentTime), null, DescribeFailure(ex), Source: source);
                expires = DateTimeOffset.UtcNow.AddSeconds(30);
            }
            cachedKey = key;
            return cached;
        }
        finally { gate.Release(); }
    }
}
