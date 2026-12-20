using dy.net.model.entity;
using dy.net.model.response;
using dy.net.utils;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Serilog;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace dy.net.service
{
    public class DouyinHttpClientService : IDisposable
    {
        private readonly IHttpClientFactory _clientFactory;
        private readonly JsonSerializerSettings _jsonSettings=new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore,
                MissingMemberHandling = MissingMemberHandling.Ignore
            };
        private bool _disposedValue;

        public DouyinHttpClientService(IHttpClientFactory clientFactory)
        {
            _clientFactory = clientFactory;
        }

        /// <summary>
        /// 异步获取HTTP响应消息（优化版）
        /// </summary>
        private async Task<HttpResponseMessage> GetHttpResponseMessage(
            HttpMethod httpMethod,
            string requestUrl,
            Dictionary<string, string> requestParameters,
            string refererValue,
            string cookie)
        {
            string fullUrl = requestUrl;
            if (requestParameters != null && requestParameters.Count > 0)
            {
                fullUrl = QueryHelpers.AddQueryString(
                    requestUrl,
                    requestParameters.ToDictionary(
                        kv => kv.Key,
                        kv => new StringValues(kv.Value)
                    )
                );
            }

            using var requestMessage = new HttpRequestMessage(httpMethod, fullUrl);

            if (!string.IsNullOrEmpty(refererValue) && Uri.IsWellFormedUriString(refererValue, UriKind.Absolute))
            {
                requestMessage.Headers.Referrer = new Uri(refererValue);
            }

            cookie = DouyinWebSigner.SanitizeCookieString(cookie);
            if (!string.IsNullOrEmpty(cookie))
            {
                requestMessage.Headers.TryAddWithoutValidation("Cookie", cookie);
            }

            // 优化：移除using，由IHttpClientFactory管理生命周期
            var httpClient = _clientFactory.CreateClient(DouyinRequestParamManager.DY_HTTP_CLIENT);
            return await httpClient.SendAsync(
                requestMessage,
                HttpCompletionOption.ResponseHeadersRead);
        }

        #region 网页签名请求（ArgusSecurityPlugin 风控网关）

        /// <summary>单次接口请求结果。</summary>
        private sealed class DouyinApiResult
        {
            public HttpStatusCode StatusCode { get; set; }
            public string Body { get; set; } = string.Empty;
            public bool IsBlocked { get; set; }
            public bool IsSuccess => (int)StatusCode >= 200 && (int)StatusCode < 300;
        }

        /// <summary>签名会话：uifid + 实际发送用的 Cookie。</summary>
        private sealed class DouyinSession
        {
            public string Uifid { get; set; } = string.Empty;
            public string Cookie { get; set; } = string.Empty;
            /// <summary>cookie = uifid 取自用户 Cookie；visitor = 自动获取的访客身份。</summary>
            public string UifidSource { get; set; } = "cookie";
        }

        /// <summary>
        /// 发送带网页签名（x-secsdk-web-signature）的抖音接口请求：
        /// 1. uifid 优先取 Cookie；没有时自动获取访客身份（首页 x-tt-trace-host + 注册 ttwid）；
        /// 2. Cookie 里的 uifid 被网关拦截时，改用访客身份重试一次。
        /// </summary>
        private async Task<DouyinApiResult> SendSignedApiRequestAsync(
            HttpMethod method,
            string path,
            IEnumerable<KeyValuePair<string, string>> parameters,
            string referer,
            string cookie,
            IReadOnlyCollection<string> formFieldNames = null,
            string csrfToken = null)
        {
            // 兼容用户复制时带上 "Cookie:" 前缀或换行的情况，否则 Cookie 头不合法会误判为未登录
            cookie = DouyinWebSigner.SanitizeCookieString(cookie);
            var source = (parameters ?? Enumerable.Empty<KeyValuePair<string, string>>()).ToList();
            var formFields = formFieldNames ?? Array.Empty<string>();
            var formPairs = formFields
                .Select(name =>
                {
                    var hit = source.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.Ordinal));
                    return new KeyValuePair<string, string>(name, hit.Value ?? string.Empty);
                })
                .ToList();
            var querySource = formFields.Count == 0
                ? source
                : source.Where(p => !formFields.Contains(p.Key)).ToList();
            var body = formPairs.Count > 0 ? DouyinWebSigner.EncodePairs(formPairs) : null;
            var signable = querySource
                .Where(p => !DouyinWebSigner.IsPlaceholderKey(p.Key))
                .Select(p => new KeyValuePair<string, string>(p.Key, p.Value ?? string.Empty))
                .ToList();

            var cookieMap = DouyinWebSigner.ParseCookieMap(cookie);
            var session = new DouyinSession
            {
                Uifid = DouyinWebSigner.PickUifid(cookieMap),
                Cookie = cookie,
                UifidSource = "cookie"
            };

            if (string.IsNullOrEmpty(session.Uifid))
            {
                try
                {
                    var visitor = await FetchVisitorIdentityAsync(cookie);
                    if (visitor != null && !string.IsNullOrEmpty(visitor.Uifid))
                        session = visitor;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "获取抖音访客身份失败，将使用未签名请求，path={Path}", path);
                }
            }

            var result = await SendSignedApiRequestOnceAsync(method, path, signable, session, referer, body, csrfToken);

            if (result.IsBlocked && session.UifidSource == "cookie")
            {
                try
                {
                    var visitor = await FetchVisitorIdentityAsync(cookie);
                    if (visitor != null && !string.IsNullOrEmpty(visitor.Uifid))
                    {
                        var retryResult = await SendSignedApiRequestOnceAsync(method, path, signable, visitor, referer, body, csrfToken);
                        if (!retryResult.IsBlocked)
                            return retryResult;
                        Log.Warning("使用访客身份重试后仍被抖音网关拦截，path={Path}", path);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "使用访客身份重试失败，path={Path}", path);
                }
            }

            return result;
        }

        private async Task<DouyinApiResult> SendSignedApiRequestOnceAsync(
            HttpMethod method,
            string path,
            IEnumerable<KeyValuePair<string, string>> signableParameters,
            DouyinSession session,
            string referer,
            string body,
            string csrfToken)
        {
            var cookieMap = DouyinWebSigner.ParseCookieMap(session.Cookie);
            cookieMap.TryGetValue("s_v_web_id", out var sVWebId);
            var signed = DouyinWebSigner.SignQuery(signableParameters, session.Uifid, sVWebId);
            var fullPath = string.IsNullOrEmpty(signed.Query) ? path : path + "?" + signed.Query;

            using var requestMessage = new HttpRequestMessage(method, fullPath);
            requestMessage.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            requestMessage.Headers.TryAddWithoutValidation("Origin", DouyinWebSigner.DouyinOrigin);

            if (!string.IsNullOrEmpty(referer) && Uri.IsWellFormedUriString(referer, UriKind.Absolute))
            {
                requestMessage.Headers.Referrer = new Uri(referer);
            }

            if (!string.IsNullOrEmpty(session.Cookie))
            {
                requestMessage.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
            }

            foreach (var header in signed.Headers)
            {
                requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (!string.IsNullOrEmpty(body))
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/x-www-form-urlencoded; charset=UTF-8");
                requestMessage.Content = content;
                if (!string.IsNullOrEmpty(csrfToken))
                {
                    requestMessage.Headers.TryAddWithoutValidation("x-secsdk-csrf-token", csrfToken);
                }
            }

            var httpClient = _clientFactory.CreateClient(DouyinRequestParamManager.DY_HTTP_CLIENT);
            using var response = await httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead);
            var responseBody = await response.Content.ReadAsStringAsync();
            return new DouyinApiResult
            {
                StatusCode = response.StatusCode,
                Body = responseBody,
                IsBlocked = DouyinWebSigner.IsGatewayBlocked(response.StatusCode, responseBody)
            };
        }

        /// <summary>
        /// 获取访客身份（无需登录 Cookie 也能通过网关）：
        /// GET 首页取响应头 x-tt-trace-host 作为 uifid 并合并 Set-Cookie；
        /// POST /ttwid/register 注册新的 ttwid；补齐 passport_csrf_token。原有登录 Cookie 字段保持不变。
        /// </summary>
        private async Task<DouyinSession> FetchVisitorIdentityAsync(string cookie)
        {
            var cookieMap = DouyinWebSigner.ParseCookieMap(cookie);
            // 旧 ttwid 会让 /ttwid/register 不再下发新值，先移除以便重新注册
            cookieMap.Remove("ttwid");
            cookieMap.Remove("__ac_nonce");

            var httpClient = _clientFactory.CreateClient(DouyinRequestParamManager.DY_HTTP_CLIENT);

            string uifid;
            using (var homeRequest = new HttpRequestMessage(HttpMethod.Get, "/"))
            {
                homeRequest.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                homeRequest.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
                using var homeResponse = await httpClient.SendAsync(homeRequest, HttpCompletionOption.ResponseHeadersRead);
                DouyinWebSigner.MergeSetCookies(cookieMap, ReadSetCookieHeaders(homeResponse), true);
                uifid = ReadFirstHeader(homeResponse, "x-tt-trace-host");
            }

            if (string.IsNullOrEmpty(uifid))
                return null;

            const string registerPayload = "{\"aid\":6383,\"service\":\"www.douyin.com\",\"region\":\"cn\",\"need_t\":1,\"migrate_priority\":0,\"cb_url_protocol\":\"https\",\"domain\":\".douyin.com\"}";
            try
            {
                using var registerRequest = new HttpRequestMessage(HttpMethod.Post, "/ttwid/register");
                registerRequest.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                var cookieHeader = DouyinWebSigner.CookieMapToString(cookieMap);
                if (!string.IsNullOrEmpty(cookieHeader))
                {
                    registerRequest.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                }
                var registerContent = new ByteArrayContent(Encoding.UTF8.GetBytes(registerPayload));
                registerContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
                registerRequest.Content = registerContent;

                using var registerResponse = await httpClient.SendAsync(registerRequest, HttpCompletionOption.ResponseHeadersRead);
                DouyinWebSigner.MergeSetCookies(cookieMap, ReadSetCookieHeaders(registerResponse), true);
            }
            catch (Exception ex)
            {
                // 拿不到 ttwid 时继续使用现有 Cookie
                Log.Warning(ex, "注册抖音访客 ttwid 失败，继续使用现有 Cookie");
            }

            if (!cookieMap.TryGetValue("passport_csrf_token", out var csrfToken) || string.IsNullOrEmpty(csrfToken))
            {
                var randomBytes = new byte[16];
                RandomNumberGenerator.Fill(randomBytes);
                cookieMap["passport_csrf_token"] = Convert.ToHexString(randomBytes).ToLowerInvariant();
            }

            return new DouyinSession
            {
                Uifid = uifid,
                Cookie = DouyinWebSigner.CookieMapToString(cookieMap),
                UifidSource = "visitor"
            };
        }

        private static IEnumerable<string> ReadSetCookieHeaders(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                return values;
            return Array.Empty<string>();
        }

        private static string ReadFirstHeader(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out var values))
            {
                var first = values.FirstOrDefault();
                if (!string.IsNullOrEmpty(first))
                    return first.Trim();
            }
            return string.Empty;
        }

        private T DeserializeJson<T>(string body) where T : class
        {
            if (string.IsNullOrWhiteSpace(body))
                return null;
            using var reader = new JsonTextReader(new StringReader(body));
            return JsonSerializer.Create(_jsonSettings).Deserialize<T>(reader);
        }

        #endregion

        #region 收藏夹相关方法（保留原有逻辑，仅优化资源释放）
        public async Task<DouyinVideoInfoResponse> SyncCollectVideos(string cursor, string count, string cookie)
        {
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                // 按当前网页真实请求发送：路径带末尾斜杠、count/cursor 放表单 Body、携带页面 Referer 与网页签名
                var requestParameters = DouyinRequestParamManager.CreateCollectParams(cursor, count);
                var result = await SendSignedApiRequestAsync(
                    HttpMethod.Post,
                    "/aweme/v1/web/aweme/listcollection/",
                    requestParameters,
                    DouyinWebSigner.CollectReferer,
                    cookie,
                    formFieldNames: new[] { "count", "cursor" },
                    csrfToken: "DOWNGRADE");

                if (result.IsBlocked)
                {
                    Log.Error("SyncCollectVideos blocked by douyin gateway, status={StatusCode}", result.StatusCode);
                    return null;
                }
                if (!result.IsSuccess)
                {
                    Log.Error($"SyncCollectVideos fail: {result.StatusCode}");
                    return null;
                }

                var model = DeserializeJson<DouyinVideoInfoResponse>(result.Body);
                if (model == null)
                    Log.Error($"SyncCollectVideos fail, data is null");
                return model;
            }
            catch (Exception ex)
            {
                Log.Error($"SyncCollectVideos error: {ex.Message}", ex);
                return null;
            }
        }

        public async Task<DouyinCollectListResponse> SyncCollectFolderList(string cookie, string cursor)
        {
            if (string.IsNullOrWhiteSpace(cookie))
            {
                Log.Error("cookie为空，无法获取收藏夹列表 ");
                return null;
            }

            try
            {
                var requestUrl = "/aweme/v1/web/collects/list";
                var refererValue = "https://www.douyin.com/user/self?from_tab_name=main&showSubTab=favorite_folder&showTab=favorite_collection";

                var requestParameters = DouyinRequestParamManager.CreateCollectListParams(cursor, "10");

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinCollectListResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncCollectFolderList fail, data is null");
                    return model;
                }
                else
                {
                    Log.Error("SyncCollectFolderList ,{StatusCode}", response.StatusCode);
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error("SyncCollectFolderList ,{error}", ex);
                return null;
            }
        }

        public async Task<DouyinVideoInfoResponse> SyncCollectVideosByCollectId(string cursor, string count, string cookie, string collectsId)
        {
            if (string.IsNullOrWhiteSpace(collectsId))
                throw new ArgumentException($"“{nameof(collectsId)}”不能为 null 或空。", nameof(collectsId));
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                var requestUrl = "/aweme/v1/web/collects/video/list";
                var refererValue = "https://www.douyin.com/user/self?from_tab_name=main&showSubTab=favorite_folder&showTab=favorite_collection";

                var requestParameters = DouyinRequestParamManager.CreateFolderCollectParams(
                    collectsId, cursor, "15");

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinVideoInfoResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncCollectVideosByCollectId fail: data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncCollectVideosByCollectId fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"SyncCollectVideosByCollectId error: {ex.Message}", ex);
                return null;
            }
        }
        #endregion

        #region 合集相关方法
        public async Task<DouyinMixListResponse> SyncMixList(string cookie, string cursor)
        {
            if (string.IsNullOrWhiteSpace(cookie))
            {
                Log.Error("cookie为空，无法获取收藏夹列表 ");
                return null;
            }

            try
            {
                var requestUrl = "/aweme/v1/web/mix/listcollection";
                var refererValue = "https://www.douyin.com/user/self?";

                var requestParameters = DouyinRequestParamManager.CreateMixListParams(cursor, "10");

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinMixListResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncMixList fail, data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncMixList : {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error("SyncMixList ,{error}", ex);
                return null;
            }
        }

        public async Task<DouyinVideoInfoResponse> SyncMixViedosByMixId(string cursor, string count, string cookie, string mixId)
        {
            if (string.IsNullOrWhiteSpace(mixId))
                throw new ArgumentException($"“{nameof(mixId)}”不能为 null 或空。", nameof(mixId));
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                var requestUrl = "/aweme/v1/web/mix/aweme";
                var refererValue = "https://www.douyin.com/user/self?";

                var requestParameters = DouyinRequestParamManager.CreateMixVideoParams(
                    mixId, cursor, "15");

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinVideoInfoResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncMixViedosByMixId fail:data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncMixViedosByMixId fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"SyncMixViedosByMixId error: {ex.Message}", ex);
                return null;
            }
        }
        #endregion

        #region 短剧相关方法
        public async Task<DouyinSeriesListResponse> SyncSeriesList(string cookie, string cursor)
        {
            if (string.IsNullOrWhiteSpace(cookie))
            {
                Log.Error("cookie为空，无法获取收藏夹列表 ");
                return null;
            }

            try
            {
                var requestUrl = "/aweme/v1/web/series/collections";
                var refererValue = "https://www.douyin.com/user/self?";

                var requestParameters = DouyinRequestParamManager.CreateSeriesListParams(cursor, "15");

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinSeriesListResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncShortList fail, data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncShortList fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error("SyncShortList ,{error}", ex);
                return null;
            }
        }

        public async Task<DouyinVideoInfoResponse> SyncSeriesViedosByMSeriesId(string cursor, string count, string cookie, string seriesId)
        {
            if (string.IsNullOrWhiteSpace(seriesId))
                throw new ArgumentException($"“{nameof(seriesId)}”不能为 null 或空。", nameof(seriesId));
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                var requestUrl = "/aweme/v1/web/series/aweme";
                var refererValue = "https://www.douyin.com/user/self?";

                var requestParameters = DouyinRequestParamManager.CreateSeriesVideoParams(
                    seriesId, cursor, count);

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinVideoInfoResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncSeriesViedosByMSeriesId fail:data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncSeriesViedosByMSeriesId fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"SyncSeriesViedosByMSeriesId error: {ex.Message}", ex);
                return null;
            }
        }
        #endregion

        #region 喜欢/博主/关注相关方法
        public async Task<DouyinVideoInfoResponse> SyncFavoriteVideos(string count, string cursor, string secUserId, string cookie)
        {
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(secUserId))
                throw new ArgumentException($"“{nameof(secUserId)}”不能为 null 或空。", nameof(secUserId));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                var requestUrl = "/aweme/v1/web/aweme/favorite";
                var refererValue = "https://www.douyin.com/user/self?showTab=like";

                var requestParameters = DouyinRequestParamManager.CreateFavoriteParams(
                    secUserId, cursor, count);

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinVideoInfoResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncFavoriteVideos fail, data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncFavoriteVideos fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"SyncFavoriteVideos error: {ex.Message}", ex);
                return null;
            }
        }

        public async Task<DouyinVideoInfoResponse> SyncUpderPostVideos(string count, string cursor, string secUserId, string cookie)
        {
            if (string.IsNullOrWhiteSpace(cursor))
                throw new ArgumentException($"“{nameof(cursor)}”不能为 null 或空。", nameof(cursor));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(secUserId))
                throw new ArgumentException($"“{nameof(secUserId)}”不能为 null 或空。", nameof(secUserId));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                var requestUrl = "/aweme/v1/web/aweme/post";
                var refererValue = "https://www.douyin.com/user/";

                var requestParameters = DouyinRequestParamManager.CreatePostParams(
                    secUserId, cursor, count);

                using var response = await GetHttpResponseMessage(HttpMethod.Get, requestUrl, requestParameters, refererValue, cookie);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream);
                    using var jsonReader = new JsonTextReader(reader);
                    var model = JsonSerializer.Create(_jsonSettings).Deserialize<DouyinVideoInfoResponse>(jsonReader);
                    if (model == null)
                        Log.Error($"SyncUpderPostVideos fail, data is null");
                    return model;
                }
                else
                {
                    Log.Error($"SyncUpderPostVideos StatusCode fail: {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"SyncUpderPostVideos error: {ex.Message}", ex);
                return null;
            }
        }

        public async Task<DouyinFollowInfoResponse> SyncMyFollows(string count, string offset, string secUserId, string cookie)
        {
            if (string.IsNullOrWhiteSpace(offset))
                throw new ArgumentException($"“{nameof(offset)}”不能为 null 或空。", nameof(offset));
            if (string.IsNullOrWhiteSpace(count))
                throw new ArgumentException($"“{nameof(count)}”不能为 null 或空。", nameof(count));
            if (string.IsNullOrWhiteSpace(secUserId))
                throw new ArgumentException($"“{nameof(secUserId)}”不能为 null 或空。", nameof(secUserId));
            if (string.IsNullOrWhiteSpace(cookie))
                throw new ArgumentException($"“{nameof(cookie)}”不能为 null 或空。", nameof(cookie));

            try
            {
                // 路径带末尾斜杠并附加网页签名，与网页端真实请求一致
                var requestParameters = DouyinRequestParamManager.CreateMyFollowParams(
                    DouyinWebSigner.NormalizeSecUserId(secUserId), offset, count);
                var result = await SendSignedApiRequestAsync(
                    HttpMethod.Get,
                    "/aweme/v1/web/user/following/list/",
                    requestParameters,
                    DouyinWebSigner.FollowingReferer,
                    cookie);

                if (result.IsBlocked)
                {
                    Log.Error("SyncMyFollows blocked by douyin gateway, status={StatusCode}", result.StatusCode);
                    return null;
                }
                if (!result.IsSuccess)
                {
                    Log.Error($"SyncMyFollows fail: {result.StatusCode}");
                    return null;
                }

                return DeserializeJson<DouyinFollowInfoResponse>(result.Body);
            }
            catch (Exception ex)
            {
                Log.Error($"SyncMyFollows error: {ex.Message}", ex);
                // 优化：抛出前确保资源释放，使用包装异常保留原始堆栈
                throw new InvalidOperationException("获取关注列表失败", ex);
            }
        }
        #endregion

        #region Cookie检查
        public async Task<bool> CheckCookie(DouyinCookie douyinCookie)
        {
            if (douyinCookie == null || string.IsNullOrWhiteSpace(douyinCookie.Cookies))
                return false;

            try
            {
                if (!string.IsNullOrWhiteSpace(douyinCookie.SecUserId))
                {
                    try
                    {
                        var res = await SyncMyFollows("1", "0", douyinCookie.SecUserId, douyinCookie.Cookies);
                        if (res != null && res.StatusCode == 0)
                            return true;
                        Log.Warning("关注列表校验Cookie未通过，status={StatusCode}，改用收藏列表校验", res?.StatusCode);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "关注列表校验Cookie异常，改用收藏列表校验");
                    }
                }

                var collectRes = await SyncCollectVideos("0", "10", douyinCookie.Cookies);
                return collectRes != null && collectRes.StatusCode == 0;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "检查Cookie有效性失败");
                return false;
            }
        }
        #endregion

        #region 下载相关（优化内存管理）
        public async Task<(bool Success, string ActualSavePath)> DownloadAsync(
           string videoUrl,
           string savePath,
           string cookie,
           List<string> otherUrls = null,
           CancellationToken cancellationToken = default,
           TimeSpan? streamTimeout = null,
           int maxRetryCount = 3,
           TimeSpan? initialRetryDelay = null)
        {
            // 优化1：隔离外部列表，避免引用泄漏
            var retryUrls = new List<string> { videoUrl };
            if (otherUrls != null && otherUrls.Any())
            {
                retryUrls.AddRange(otherUrls);
                maxRetryCount = Math.Min(maxRetryCount, retryUrls.Count); // 防止溢出
            }

            int retryCount = 0;
            var retryDelay = initialRetryDelay ?? TimeSpan.FromSeconds(1);
            streamTimeout ??= TimeSpan.FromSeconds(60);

            while (retryCount < maxRetryCount)
            {
                string currentUrl = retryUrls[retryCount % retryUrls.Count];
                try
                {
                    return await TryDownloadOnceAsync(currentUrl, savePath, cookie, cancellationToken, streamTimeout.Value);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Log.Information($"下载被取消：{videoUrl}");
                    return (false, savePath);
                }
                catch (Exception ex) when (IsRetryableException(ex, cancellationToken))
                {
                    var attempt = retryCount + 1;
                    var hasMoreAttempts = attempt < maxRetryCount;
                    var isNetworkFailure = IsNetworkFailure(ex);
                    if (isNetworkFailure)
                        LogNetworkFailure(ex, currentUrl, attempt, maxRetryCount, hasMoreAttempts);

                    if (!hasMoreAttempts)
                    {
                        if (!isNetworkFailure)
                            Log.Error(ex, $"下载失败：已达最大尝试次数 {maxRetryCount}，URL={videoUrl}");
                        CleanupIncompleteFile(savePath);
                        return (false, savePath);
                    }

                    retryCount++;
                    var delay = TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds * Math.Pow(2, retryCount - 1));
                    if (!isNetworkFailure)
                        Log.Warning(ex, $"下载失败（第{attempt}/{maxRetryCount}次尝试）：{currentUrl}，将在{delay.TotalSeconds:F1}秒后重试");

                    try
                    {
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Log.Information($"重试等待被取消：{videoUrl}");
                        return (false, savePath);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"下载失败（不可重试）：{videoUrl}");
                    CleanupIncompleteFile(savePath);
                    return (false, savePath);
                }
            }

            Log.Error($"下载失败：已达最大重试次数 {maxRetryCount}，URL={videoUrl}");
            return (false, savePath);
        }

        private async Task<(bool Success, string ActualSavePath)> TryDownloadOnceAsync(
            string videoUrl,
            string savePath,
            string cookie,
            CancellationToken cancellationToken,
            TimeSpan streamTimeout)
        {
            string actualSavePath = savePath;
            string detectedExtension = string.Empty;

            // 确保目录存在
            var directory = Path.GetDirectoryName(savePath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 清理已存在的文件
            CleanupIncompleteFile(savePath);

            // 优化2：使用using包裹下载专用HttpClient（工厂创建的Client仍可using，释放内部handler）
            using var httpClient = _clientFactory.CreateClient(DouyinRequestParamManager.DY_HTTP_CLIENT_DOWN);
            try
            {
                // 配置请求头
                httpClient.DefaultRequestHeaders.Remove("Cookie"); // 先移除再添加，避免重复
                httpClient.DefaultRequestHeaders.Add("Cookie", cookie);
                httpClient.Timeout = TimeSpan.FromMinutes(5);

                // 优化3：使用HttpCompletionOption.ResponseHeadersRead，不缓存整个响应
                using var response = await httpClient.GetAsync(
                    videoUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                // 检测文件类型
                var ext = Path.GetExtension(savePath);
                if (ext == ".mp3")
                {
                    var contentType = response.Content.Headers.ContentType?.MediaType;
                    if (!string.IsNullOrEmpty(contentType))
                    {
                        if (contentType.Contains("audio/mp4") || contentType.Contains("audio/m4a"))
                            detectedExtension = "m4a";
                        else if (contentType.Contains("audio/mpeg") || contentType.Contains("audio/mp3"))
                            detectedExtension = "mp3";
                        else if (contentType.Contains("video/mp4"))
                            detectedExtension = "mp4";
                    }
                }

                // 修正保存路径
                if (!string.IsNullOrEmpty(detectedExtension))
                {
                    actualSavePath = Path.ChangeExtension(actualSavePath, detectedExtension.Trim('.'));
                    CleanupIncompleteFile(actualSavePath);
                }

                // 优化4：流式写入文件，且使用ArrayPool复用缓冲区（减少大对象分配）
                using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var fileStream = new FileStream(
                    actualSavePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 8192,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(8192); // 复用缓冲区
                try
                {
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    while (true)
                    {
                        // ResponseHeadersRead 只对响应头应用 HttpClient.Timeout，响应体需要独立的空闲超时。
                        int bytesRead;
                        readTimeout.CancelAfter(streamTimeout);
                        try
                        {
                            bytesRead = await responseStream.ReadAsync(buffer, 0, buffer.Length, readTimeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException ex) when (readTimeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException($"流读取超时（{streamTimeout.TotalSeconds}秒无数据）", ex);
                        }
                        finally
                        {
                            readTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        }

                        if (bytesRead == 0)
                            break;

                        await fileStream.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
                    }

                    await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(buffer); // 归还缓冲区
                }

                return (true, actualSavePath);
            }
            catch
            {
                CleanupIncompleteFile(actualSavePath);
                throw;
            }
            finally
            {
                //httpClient.DefaultRequestHeaders.Clear(); // 清空请求头，帮助GC
            }
        }

        private static bool IsRetryableException(Exception ex, CancellationToken cancellationToken)
        {
            if (ex is OperationCanceledException)
                return !cancellationToken.IsCancellationRequested;

            if (ex is HttpRequestException || ex is TimeoutException || ex is IOException)
                return true;

            if (ex is AggregateException aggregateException)
                return aggregateException.InnerExceptions.Any(inner => IsRetryableException(inner, cancellationToken));

            return ex.InnerException != null && IsRetryableException(ex.InnerException, cancellationToken);
        }

        private static void LogNetworkFailure(Exception ex, string url, int attempt, int maxAttempts, bool willRetry)
        {
            var host = Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? $"{uri.Host}:{(uri.IsDefaultPort ? (uri.Scheme == Uri.UriSchemeHttps ? 443 : 80) : uri.Port)}"
                : "未知主机";
            var action = willRetry ? "稍后重试" : "不再重试";
            var socketException = FindException<SocketException>(ex);
            var socketDetail = socketException == null
                ? "连接或请求超时"
                : $"SocketError={socketException.SocketErrorCode}";

            var message = $"下载网络连接异常：本机网络不通或目标主机不可达，目标={host}，{socketDetail}，尝试={attempt}/{maxAttempts}，{action}";
            if (willRetry)
                Log.Warning(ex, message);
            else
                Log.Error(ex, message);
        }

        private static bool IsNetworkFailure(Exception ex)
        {
            if (FindException<SocketException>(ex) != null)
                return true;

            var httpException = FindException<HttpRequestException>(ex);
            if (httpException != null && httpException.StatusCode == null)
                return true;

            return ex is OperationCanceledException && FindException<TimeoutException>(ex) != null;
        }

        private static TException FindException<TException>(Exception ex) where TException : Exception
        {
            if (ex is TException match)
                return match;

            if (ex is AggregateException aggregateException)
            {
                foreach (var inner in aggregateException.InnerExceptions)
                {
                    var aggregateMatch = FindException<TException>(inner);
                    if (aggregateMatch != null)
                        return aggregateMatch;
                }
            }

            return ex.InnerException == null ? null : FindException<TException>(ex.InnerException);
        }

        private static void CleanupIncompleteFile(string savePath)
        {
            if (File.Exists(savePath))
            {
                try
                {
                    File.Delete(savePath);
                }
                catch (IOException ex)
                {
                    Log.Error(ex, $"清理无效文件失败：{savePath}（可能被占用）");
                }
            }
        }
        #endregion

        #region IDisposable 实现（优化版）
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    // 释放托管资源：仅清理本类创建的托管资源（此处无）
                }

                // 释放非托管资源：本类无非托管资源
                // 优化：移除强制GC调用，让GC自动管理

                _disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }
        #endregion
    }
}
