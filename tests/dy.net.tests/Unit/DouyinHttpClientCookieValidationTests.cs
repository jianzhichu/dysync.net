using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using System.Net;
using System.Text;
using Xunit;

namespace dy.net.tests.Unit;

public class DouyinHttpClientCookieValidationTests
{
    private const string CollectPath = "/aweme/v1/web/aweme/listcollection/";
    private const string FollowingPath = "/aweme/v1/web/user/following/list/";

    [Fact]
    public async Task CheckCookie_WithoutSecUserId_SendsSignedWebShapedCollectRequest()
    {
        const string cookie = "sessionid=abc; UIFID=cookie-uifid; s_v_web_id=verify_xyz";
        var handler = new RecordingHandler(req => Json("{\"status_code\":0,\"aweme_list\":[]}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie });

        Assert.True(valid);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(CollectPath, request.Path);
        Assert.Equal("count=10&cursor=0", request.Body);
        Assert.Equal("application/x-www-form-urlencoded; charset=UTF-8", request.ContentType);
        Assert.Equal(DouyinWebSigner.CollectReferer, request.Referer);
        Assert.Equal(cookie, request.Header("Cookie"));
        Assert.Equal("https://www.douyin.com", request.Header("Origin"));
        Assert.Equal("application/json,text/plain,*/*", request.Header("Accept").Replace(" ", ""));
        Assert.Equal("DOWNGRADE", request.Header("x-secsdk-csrf-token"));
        Assert.Equal("cookie-uifid", request.Header("uifid"));

        // 查询串与 signer 对同一批参数、同一时间戳的输出完全一致（校验表单字段剔除、参数顺序、verifyFp/fp）
        var query = request.Query;
        Assert.DoesNotContain("cursor=", query);
        Assert.DoesNotContain("count=", query);
        Assert.Contains("uifid=cookie-uifid", query);
        Assert.Contains("verifyFp=verify_xyz", query);
        Assert.Contains("fp=verify_xyz", query);
        var expected = BuildExpectedQuery(
            DouyinRequestParamManager.CreateCollectParams("0", "10").Where(p => p.Key != "count" && p.Key != "cursor"),
            "cookie-uifid", "verify_xyz", query);
        Assert.Equal(expected.Query, query);
        Assert.Equal(expected.Signature, request.Header("x-secsdk-web-signature"));
        Assert.Equal(expected.Timestamp, request.Header("x-secsdk-web-expire"));
    }

    [Fact]
    public async Task CheckCookie_SanitizesPastedCookiePrefixAndNewlines()
    {
        const string rawCookie = "Cookie: sessionid=abc;\r\n UIFID=cookie-uifid";
        const string expectedCookie = "sessionid=abc; UIFID=cookie-uifid";
        var handler = new RecordingHandler(req => Json("{\"status_code\":0,\"aweme_list\":[]}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = rawCookie });

        Assert.True(valid);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(expectedCookie, request.Header("Cookie"));
        Assert.Contains("uifid=cookie-uifid", request.Query);
    }

    [Fact]
    public async Task CheckCookie_WithoutUifidInCookie_UsesVisitorIdentity()
    {
        const string cookie = "sessionid=abc; ttwid=old-ttwid";
        var handler = new RecordingHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.Path == "/")
                return Html("<html></html>", h =>
                {
                    h.Headers.TryAddWithoutValidation("x-tt-trace-host", "fresh-uifid-123");
                    h.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "__ac_nonce=n1; path=/" });
                });
            if (req.Method == HttpMethod.Post && req.Path == "/ttwid/register")
                return Json("{}", h => h.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "ttwid=t1; Path=/" }));
            if (req.Method == HttpMethod.Post && req.Path == CollectPath)
                return Json("{\"status_code\":0,\"aweme_list\":[]}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie });

        Assert.True(valid);
        var home = Assert.Single(handler.Requests, r => r.Path == "/");
        Assert.Null(home.Header("Cookie"));

        var register = Assert.Single(handler.Requests, r => r.Path == "/ttwid/register");
        Assert.Equal("sessionid=abc; __ac_nonce=n1", register.Header("Cookie"));
        Assert.DoesNotContain("old-ttwid", register.Header("Cookie"));
        Assert.Contains("\"aid\":6383", register.Body);
        Assert.Contains("\"service\":\"www.douyin.com\"", register.Body);

        var collect = Assert.Single(handler.Requests, r => r.Path == CollectPath);
        Assert.Contains("uifid=fresh-uifid-123", collect.Query);
        Assert.Contains("ttwid=t1", collect.Header("Cookie"));
        Assert.Contains("sessionid=abc", collect.Header("Cookie"));
        Assert.Matches(@"passport_csrf_token=[0-9a-f]{32}", collect.Header("Cookie"));
        var expected = BuildExpectedQuery(
            DouyinRequestParamManager.CreateCollectParams("0", "10").Where(p => p.Key != "count" && p.Key != "cursor"),
            "fresh-uifid-123", null, collect.Query);
        Assert.Equal(expected.Query, collect.Query);
        Assert.Equal(expected.Signature, collect.Header("x-secsdk-web-signature"));
    }

    [Fact]
    public async Task CheckCookie_WhenCookieUifidIsBlocked_RetriesOnceWithVisitorIdentity()
    {
        const string cookie = "sessionid=abc; UIFID=stale-uifid";
        var blocked = false;
        var handler = new RecordingHandler(req =>
        {
            if (req.Path == CollectPath)
            {
                if (!blocked)
                {
                    blocked = true;
                    return Plain(HttpStatusCode.OK, "blocked");
                }
                return Json("{\"status_code\":0,\"aweme_list\":[]}");
            }
            if (req.Method == HttpMethod.Get && req.Path == "/")
                return Html("<html></html>", h =>
                {
                    h.Headers.TryAddWithoutValidation("x-tt-trace-host", "visitor-uifid-456");
                    h.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "__ac_nonce=n2; path=/" });
                });
            if (req.Method == HttpMethod.Post && req.Path == "/ttwid/register")
                return Json("{}", h => h.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "ttwid=t2; Path=/" }));
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie });

        Assert.True(valid);
        var collectRequests = handler.Requests.Where(r => r.Path == CollectPath).ToList();
        Assert.Equal(2, collectRequests.Count);
        Assert.Contains("uifid=stale-uifid", collectRequests[0].Query);
        Assert.Contains("uifid=visitor-uifid-456", collectRequests[1].Query);
        Assert.Contains("ttwid=t2", collectRequests[1].Header("Cookie"));
        Assert.Contains("__ac_nonce=n2", collectRequests[1].Header("Cookie"));
        Assert.Contains("sessionid=abc", collectRequests[1].Header("Cookie"));
        Assert.NotEqual(collectRequests[0].Header("x-secsdk-web-signature"), collectRequests[1].Header("x-secsdk-web-signature"));
    }

    [Fact]
    public async Task CheckCookie_ReturnsFalseWhenBlockedAndVisitorIdentityUnavailable()
    {
        const string cookie = "sessionid=abc; UIFID=stale-uifid";
        var handler = new RecordingHandler(req =>
        {
            if (req.Path == CollectPath)
                return Plain(HttpStatusCode.OK, "blocked");
            if (req.Method == HttpMethod.Get && req.Path == "/")
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie });

        Assert.False(valid);
        Assert.Single(handler.Requests, r => r.Path == CollectPath);
    }

    [Fact]
    public async Task CheckCookie_WithoutSecUserId_ReturnsFalseForGuestStatusCode()
    {
        const string cookie = "sessionid=expired; UIFID=guest-uifid";
        var handler = new RecordingHandler(req => Json("{\"status_code\":5,\"aweme_list\":null}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie });

        Assert.False(valid);
        Assert.Equal(CollectPath, Assert.Single(handler.Requests).Path);
    }

    [Fact]
    public async Task CheckCookie_WithSecUserId_SendsSignedFollowingRequest()
    {
        const string cookie = "sessionid=abc; UIFID=u1";
        const string secUserId = "MS4wLjABAAAA_test-uid";
        var handler = new RecordingHandler(req => Json(
            "{\"status_code\":0,\"followings\":[],\"has_more\":false,\"offset\":0}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie, SecUserId = secUserId });

        Assert.True(valid);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(FollowingPath, request.Path);
        Assert.Null(request.Body);
        Assert.Equal(DouyinWebSigner.FollowingReferer, request.Referer);
        Assert.Equal(cookie, request.Header("Cookie"));
        Assert.Equal("u1", request.Header("uifid"));
        Assert.Contains("sec_user_id=" + secUserId, request.Query);
        Assert.Contains("offset=0", request.Query);
        Assert.Contains("count=1", request.Query);

        var expected = BuildExpectedQuery(
            DouyinRequestParamManager.CreateMyFollowParams(secUserId, "0", "1"), "u1", null, request.Query);
        Assert.Equal(expected.Query, request.Query);
        Assert.Equal(expected.Signature, request.Header("x-secsdk-web-signature"));
        Assert.Equal(expected.Timestamp, request.Header("x-secsdk-web-expire"));
    }

    [Fact]
    public async Task CheckCookie_WithSecUserId_TrimsAndNormalizesSecUserId()
    {
        const string cookie = "sessionid=abc; UIFID=u1";
        const string rawSecUserId = " https://www.douyin.com/user/MS4wLjABAAAA_from-link?from_tab_name=main ";
        var handler = new RecordingHandler(req => Json(
            "{\"status_code\":0,\"followings\":[],\"has_more\":false,\"offset\":0}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie, SecUserId = rawSecUserId });

        Assert.True(valid);
        Assert.Contains("sec_user_id=MS4wLjABAAAA_from-link", Assert.Single(handler.Requests).Query);
    }

    [Fact]
    public async Task CheckCookie_WhenFollowingRejected_FallsBackToCollect()
    {
        const string cookie = "sessionid=abc; UIFID=u1";
        var handler = new RecordingHandler(req =>
        {
            if (req.Path == FollowingPath)
                return Json("{\"status_code\":8,\"status_msg\":\"用户未登录\"}");
            if (req.Path == CollectPath)
                return Json("{\"status_code\":0,\"aweme_list\":[]}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie, SecUserId = "MS4wLjABAAAA_test-uid" });

        Assert.True(valid);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(FollowingPath, handler.Requests[0].Path);
        Assert.Equal(CollectPath, handler.Requests[1].Path);
        Assert.Equal("count=10&cursor=0", handler.Requests[1].Body);
    }

    [Fact]
    public async Task CheckCookie_WhenFollowingFailsAndCollectNotLoggedIn_ReturnsFalse()
    {
        const string cookie = "sessionid=expired; UIFID=u1";
        var handler = new RecordingHandler(req =>
        {
            if (req.Path == FollowingPath)
                return Json("{\"status_code\":8}");
            if (req.Path == CollectPath)
                return Json("{\"status_code\":5,\"aweme_list\":null}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie, SecUserId = "MS4wLjABAAAA_test-uid" });

        Assert.False(valid);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task CheckCookie_WithSecUserId_ReturnsFalseForNotLoggedInStatusCode()
    {
        const string cookie = "sessionid=expired; UIFID=u1";
        var handler = new RecordingHandler(req =>
        {
            if (req.Path == FollowingPath)
                return Json("{\"status_code\":8,\"status_msg\":\"用户未登录\"}");
            if (req.Path == CollectPath)
                return Json("{\"status_code\":5,\"aweme_list\":null}");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        var valid = await service.CheckCookie(new DouyinCookie { Cookies = cookie, SecUserId = "MS4wLjABAAAA_test-uid" });

        Assert.False(valid);
        Assert.Equal(FollowingPath, handler.Requests[0].Path);
        Assert.Equal(CollectPath, handler.Requests[1].Path);
    }

    [Fact]
    public async Task CheckCookie_ReturnsFalseWhenServiceIsEmpty()
    {
        var handler = new RecordingHandler(req => Json("{\"status_code\":0}"));
        using var service = new DouyinHttpClientService(new FakeFactory(handler));

        Assert.False(await service.CheckCookie(null));
        Assert.False(await service.CheckCookie(new DouyinCookie { Cookies = " " }));
        Assert.Empty(handler.Requests);
    }

    private static DouyinWebSigner.SignedQuery BuildExpectedQuery(
        IEnumerable<KeyValuePair<string, string>> signableParameters,
        string uifid,
        string sVWebId,
        string actualQuery)
    {
        const string marker = "&timestamp=";
        var markerIndex = actualQuery.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex > 0, "查询串缺少 timestamp 参数");
        var timestampStart = markerIndex + marker.Length;
        var timestampEnd = actualQuery.IndexOf('&', timestampStart);
        var timestamp = long.Parse(actualQuery.Substring(timestampStart, timestampEnd - timestampStart));
        return DouyinWebSigner.SignQuery(signableParameters, uifid, sVWebId, timestamp);
    }

    private static HttpResponseMessage Json(string json, Action<HttpResponseMessage> configure = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        configure?.Invoke(response);
        return response;
    }

    private static HttpResponseMessage Html(string html, Action<HttpResponseMessage> configure = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };
        configure?.Invoke(response);
        return response;
    }

    private static HttpResponseMessage Plain(HttpStatusCode statusCode, string text)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(text, Encoding.UTF8, "text/plain")
        };
    }

    private sealed class FakeFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public FakeFactory(HttpMessageHandler handler)
        {
            _client = new HttpClient(handler, disposeHandler: false)
            {
                BaseAddress = new Uri("https://www.douyin.com")
            };
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<CapturedRequest, HttpResponseMessage> _respond;

        public RecordingHandler(Func<CapturedRequest, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<CapturedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var captured = new CapturedRequest
            {
                Method = request.Method,
                Path = request.RequestUri?.AbsolutePath ?? string.Empty,
                Query = (request.RequestUri?.Query ?? string.Empty).TrimStart('?'),
                Body = body,
                ContentType = request.Content?.Headers.ContentType?.ToString(),
                Referer = request.Headers.Referrer?.OriginalString,
                Headers = request.Headers.ToDictionary(
                    h => h.Key,
                    h => string.Join(",", h.Value),
                    StringComparer.OrdinalIgnoreCase)
            };
            Requests.Add(captured);
            return _respond(captured);
        }
    }

    private sealed class CapturedRequest
    {
        public HttpMethod Method { get; set; }
        public string Path { get; set; }
        public string Query { get; set; }
        public string Body { get; set; }
        public string ContentType { get; set; }
        public string Referer { get; set; }
        public Dictionary<string, string> Headers { get; set; } = new();

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }
}
