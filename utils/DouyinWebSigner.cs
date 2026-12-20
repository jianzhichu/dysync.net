using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace dy.net.utils
{
    /// <summary>
    /// 抖音网页端 ArgusSecurityPlugin 风控网关签名（x-secsdk-web-signature）与 Cookie / uifid 处理。
    ///
    /// 2026-08 起 listcollection 等接口前加了该风控网关：请求形状不对或缺少签名会返回 200 纯文本
    /// blocked 或 403 Blocked by ArgusSecurityPlugin Validate Error。签名算法（已用线上访客请求验证）：
    ///   signature = md5("${uifid}_${timestamp}_${SALT}_${query}")
    /// 其中 query 依次为：原参数 → verifyFp/fp（Cookie 含 s_v_web_id 时）→ uifid → timestamp，
    /// 编码规则与网页一致（保留 ~*-._，转义 ! ' ( ) 等）。
    /// </summary>
    public static class DouyinWebSigner
    {
        /// <summary>网页签名固定盐值。</summary>
        public const string SecSdkSalt = "A96D855A08C0A9707F8BEF0D9A527E4E";

        /// <summary>抖音网页 Origin。</summary>
        public const string DouyinOrigin = "https://www.douyin.com";

        /// <summary>收藏列表在网页 favorite_collection 标签页下真实请求的 Referer。</summary>
        public const string CollectReferer = "https://www.douyin.com/user/self?from_tab_name=main&showTab=favorite_collection";

        /// <summary>关注列表在网页「喜欢」标签页下真实请求的 Referer。</summary>
        public const string FollowingReferer = "https://www.douyin.com/user/self?showTab=like";

        /// <summary>Cookie 中可能存放 uifid 的字段（按优先级；比较时忽略大小写）。</summary>
        private static readonly string[] UifidCookieNames =
        {
            "uifid", "uifid_temp", "uifidtemp", "UIFID", "UIFID_TEMP", "UIFIDTEMP"
        };

        /// <summary>参数模板里的签名占位符：组装前剔除，由签名逻辑统一追加真实值。</summary>
        private static readonly HashSet<string> PlaceholderKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "uifid", "verifyFp", "fp", "x-secsdk-web-expire", "x-secsdk-web-signature"
        };

        /// <summary>一次签名计算的输入与结果。</summary>
        public sealed class SignedQuery
        {
            /// <summary>最终查询参数（含签名参数）。</summary>
            public List<KeyValuePair<string, string>> Parameters { get; set; } = new List<KeyValuePair<string, string>>();

            /// <summary>最终查询串（未做 URL 前缀拼接）。</summary>
            public string Query { get; set; } = string.Empty;

            /// <summary>签名值；无 uifid 未签名时为空。</summary>
            public string Signature { get; set; } = string.Empty;

            /// <summary>签名时间戳（秒）。</summary>
            public string Timestamp { get; set; } = string.Empty;

            /// <summary>参与签名的 uifid。</summary>
            public string Uifid { get; set; } = string.Empty;

            /// <summary>需要附加到请求头的签名字段（uifid / x-secsdk-web-signature / x-secsdk-web-expire）。</summary>
            public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
        }

        /// <summary>
        /// 规范化 sec_user_id：去掉首尾空白；支持直接粘贴主页链接 / 含 sec_uid 的分享文案，从中提取加密 ID。
        /// </summary>
        public static string NormalizeSecUserId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var text = raw.Trim();
            var match = Regex.Match(text, @"/user/([A-Za-z0-9_\-.]+)");
            if (match.Success)
                return match.Groups[1].Value;

            match = Regex.Match(text, @"[?&]sec_uid=([A-Za-z0-9_\-.]+)");
            if (match.Success)
                return match.Groups[1].Value;

            if (text.Any(char.IsWhiteSpace))
            {
                var tokens = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var token = tokens.FirstOrDefault(t => t.StartsWith("MS4wLjAB", StringComparison.Ordinal))
                    ?? tokens.FirstOrDefault(t => t.Length >= 20 && t.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'));
                if (!string.IsNullOrEmpty(token))
                    return token;
            }

            return text;
        }

        /// <summary>清洗用户粘贴的 Cookie：去掉误带的 "Cookie:" 前缀、字面量 \r\n 和真实换行。</summary>
        public static string SanitizeCookieString(string cookie)
        {
            if (string.IsNullOrWhiteSpace(cookie))
                return string.Empty;

            var text = cookie.Replace("\\r\\n", string.Empty).Trim();
            if (text.StartsWith("cookie", StringComparison.OrdinalIgnoreCase))
            {
                var index = 6;
                while (index < text.Length && char.IsWhiteSpace(text[index]))
                    index++;
                if (index < text.Length && text[index] == ':')
                    text = text.Substring(index + 1).TrimStart();
            }
            return text.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        }

        /// <summary>解析 Cookie 字符串（保留顺序；同名只取第一次出现的值）。</summary>
        public static Dictionary<string, string> ParseCookieMap(string cookie)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(cookie))
                return map;

            foreach (var part in cookie.Split(';'))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0)
                    continue;
                var name = part.Substring(0, idx).Trim();
                var value = part.Substring(idx + 1).Trim();
                if (!string.IsNullOrEmpty(name) && !map.ContainsKey(name))
                    map[name] = value;
            }
            return map;
        }

        /// <summary>把 Cookie Map 重新拼成 Cookie 请求头。</summary>
        public static string CookieMapToString(Dictionary<string, string> cookieMap)
        {
            if (cookieMap == null || cookieMap.Count == 0)
                return string.Empty;
            return string.Join("; ", cookieMap.Select(kv => kv.Key + "=" + kv.Value));
        }

        /// <summary>按优先级从 Cookie 中取 uifid（忽略大小写）。</summary>
        public static string PickUifid(Dictionary<string, string> cookieMap)
        {
            if (cookieMap == null)
                return string.Empty;

            foreach (var name in UifidCookieNames)
            {
                if (cookieMap.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value))
                    return value;
            }

            var lowerNames = new HashSet<string>(UifidCookieNames.Select(n => n.ToLowerInvariant()));
            foreach (var pair in cookieMap)
            {
                if (!string.IsNullOrEmpty(pair.Value) && lowerNames.Contains(pair.Key.ToLowerInvariant()))
                    return pair.Value;
            }
            return string.Empty;
        }

        /// <summary>把上游响应的 Set-Cookie 合并进 Cookie Map（默认只补缺失字段；overwrite=true 时覆盖同名旧值）。</summary>
        public static void MergeSetCookies(Dictionary<string, string> cookieMap, IEnumerable<string> setCookieHeaders, bool overwrite)
        {
            if (cookieMap == null || setCookieHeaders == null)
                return;

            foreach (var line in setCookieHeaders)
            {
                if (string.IsNullOrEmpty(line))
                    continue;
                var first = line.Split(';')[0];
                var idx = first.IndexOf('=');
                if (idx <= 0)
                    continue;
                var name = first.Substring(0, idx).Trim();
                var value = first.Substring(idx + 1).Trim();
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value))
                    continue;
                if (overwrite || !cookieMap.ContainsKey(name))
                    cookieMap[name] = value;
            }
        }

        /// <summary>与网页签名算法里的 quote(value, safe='*-._') 等价：保留 ~*-._，转义 ! ' ( )。</summary>
        public static string EncodeQueryComponent(string value)
        {
            var encoded = Uri.EscapeDataString(value ?? string.Empty);
            // JS encodeURIComponent 不转义 *，而 .NET Uri.EscapeDataString 会转成 %2A
            return encoded.Replace("%2A", "*");
        }

        /// <summary>按网页签名编码规则拼接查询串。</summary>
        public static string EncodePairs(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            if (pairs == null)
                return string.Empty;
            return string.Join("&", pairs.Select(p => EncodeQueryComponent(p.Key) + "=" + EncodeQueryComponent(p.Value)));
        }

        /// <summary>该参数名是否属于签名占位符（组装前剔除，由签名逻辑下发真实值）。</summary>
        public static bool IsPlaceholderKey(string key)
        {
            return key != null && PlaceholderKeys.Contains(key);
        }

        /// <summary>生成带网页签名的查询串和请求头；uifid 为空时按未签名返回。</summary>
        /// <param name="parameters">原始查询参数（不含签名相关参数）。</param>
        /// <param name="uifid">Cookie 或访客上下文里的 uifid。</param>
        /// <param name="sVWebId">Cookie 里的 s_v_web_id；存在时会追加 verifyFp / fp 参与签名。</param>
        /// <param name="timestamp">可选的秒级时间戳，便于单元测试固定结果。</param>
        public static SignedQuery SignQuery(
            IEnumerable<KeyValuePair<string, string>> parameters,
            string uifid,
            string sVWebId = null,
            long? timestamp = null)
        {
            var ts = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
            var cleaned = (parameters ?? Enumerable.Empty<KeyValuePair<string, string>>())
                .Select(p => new KeyValuePair<string, string>(p.Key ?? string.Empty, p.Value ?? string.Empty))
                .ToList();

            if (string.IsNullOrEmpty(uifid))
            {
                return new SignedQuery
                {
                    Parameters = cleaned,
                    Query = EncodePairs(cleaned),
                    Timestamp = ts
                };
            }

            var signPairs = cleaned.ToList();
            bool Has(string key) => signPairs.Any(p => string.Equals(p.Key, key, StringComparison.Ordinal));

            if (!string.IsNullOrEmpty(sVWebId))
            {
                if (!Has("verifyFp")) signPairs.Add(new KeyValuePair<string, string>("verifyFp", sVWebId));
                if (!Has("fp")) signPairs.Add(new KeyValuePair<string, string>("fp", sVWebId));
            }
            if (!Has("uifid")) signPairs.Add(new KeyValuePair<string, string>("uifid", uifid));
            if (!Has("timestamp")) signPairs.Add(new KeyValuePair<string, string>("timestamp", ts));

            var query = EncodePairs(signPairs);
            var signature = Md5Hex($"{uifid}_{ts}_{SecSdkSalt}_{query}");
            var finalPairs = signPairs
                .Concat(new[] { new KeyValuePair<string, string>("x-secsdk-web-signature", signature) })
                .ToList();

            return new SignedQuery
            {
                Parameters = finalPairs,
                Query = EncodePairs(finalPairs),
                Signature = signature,
                Timestamp = ts,
                Uifid = uifid,
                Headers = new Dictionary<string, string>
                {
                    ["uifid"] = uifid,
                    ["x-secsdk-web-signature"] = signature,
                    ["x-secsdk-web-expire"] = ts
                }
            };
        }

        /// <summary>判断上游返回是否被 Argus 风控网关拦截（403 Validate Error 或 200 纯文本 blocked）。</summary>
        public static bool IsGatewayBlocked(HttpStatusCode statusCode, string body)
        {
            var text = (body ?? string.Empty).Trim();
            if (text.Contains("ArgusSecurityPlugin", StringComparison.OrdinalIgnoreCase))
                return true;
            return (int)statusCode == 200 && string.Equals(text, "blocked", StringComparison.Ordinal);
        }

        private static string Md5Hex(string text)
        {
            using var md5 = MD5.Create();
            var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(text));
            var builder = new StringBuilder(hash.Length * 2);
            foreach (var b in hash)
                builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }
    }
}
