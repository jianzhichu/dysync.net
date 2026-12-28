using System.Text;
using System.Text.RegularExpressions;
using dy.net.model.entity;

namespace dy.net.utils
{
    /// <summary>
    /// 库管理命名模板渲染：文件与文件夹共用同一套占位符（大小写都识别）。
    /// 变量：{author} {remark} {title} {id} {date} {year} {month} {resolution}。
    /// 渲染后统一折叠重复分隔符、去掉首尾分隔符；名称按 UTF-8 100 字节封顶，超长时优先压缩标题段。
    /// </summary>
    public static class LibraryTemplate
    {
        public const int MaxNameBytes = 100;
        private static readonly Regex PlaceholderRegex = new(@"(?<key>\{[a-zA-Z0-9_]+\})", RegexOptions.Compiled);
        private static readonly Regex IllegalFolderChars = new(@"[^\u4e00-\u9fa5a-zA-Z0-9\-_+×.]", RegexOptions.Compiled);
        private static readonly Regex RepeatedSeparator = new(@"([\-_+])\1+", RegexOptions.Compiled);

        public static string Render(string template, DouyinVideo video, string remark = null, string separator = null)
        {
            if (string.IsNullOrWhiteSpace(template) || video == null)
            {
                return string.Empty;
            }

            var created = video.CreateTime == default ? video.SyncTime : video.CreateTime;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["author"] = video.Author ?? string.Empty,
                ["remark"] = remark ?? string.Empty,
                ["title"] = video.VideoTitle ?? string.Empty,
                ["videotitle"] = video.VideoTitle ?? string.Empty,
                ["id"] = video.AwemeId ?? string.Empty,
                ["awemeid"] = video.AwemeId ?? string.Empty,
                ["date"] = created == default ? string.Empty : created.ToString("yyyy-MM-dd"),
                ["releasetime"] = created == default ? string.Empty : created.ToString("yyyyMMdd"),
                ["year"] = created == default ? string.Empty : created.ToString("yyyy"),
                ["month"] = created == default ? string.Empty : created.ToString("MM"),
                ["resolution"] = video.Resolution ?? string.Empty
            };
            var rendered = ReplacePlaceholders(template, values);
            rendered = CollapseSeparators(rendered, separator);
            return rendered;
        }

        /// <summary>
        /// 渲染作品文件夹名称：默认模板 {title}。空占位符与值内标点会被清理，重复分隔符折叠，超过 100 字节优先缩短标题。
        /// 返回空字符串表示无法生成，由调用方沿用原目录名或回退。
        /// </summary>
        public static string RenderFolder(string template, DouyinVideo video, string remark, string authorOverride, string fallback)
        {
            if (video == null)
            {
                return fallback ?? string.Empty;
            }

            var created = video.CreateTime == default ? video.SyncTime : video.CreateTime;
            var title = CleanValue(video.VideoTitle);
            var author = CleanValue(string.IsNullOrWhiteSpace(authorOverride) ? video.Author : authorOverride);
            var remarkValue = CleanValue(remark);
            var resolution = CleanValue(video.Resolution);
            return RenderFolderCore(
                template,
                title,
                author,
                remarkValue,
                video.AwemeId ?? string.Empty,
                created,
                resolution,
                fallback);
        }

        public static string RenderFolder(
            string template,
            string title,
            string author,
            string remark,
            string awemeId,
            DateTime publishTime,
            string resolution,
            string fallback)
        {
            return RenderFolderCore(
                template,
                CleanValue(title),
                CleanValue(author),
                CleanValue(remark),
                awemeId ?? string.Empty,
                publishTime,
                CleanValue(resolution),
                fallback);
        }

        private static string RenderFolderCore(
            string template,
            string title,
            string author,
            string remark,
            string awemeId,
            DateTime publishTime,
            string resolution,
            string fallback)
        {
            var tpl = string.IsNullOrWhiteSpace(template) ? "{title}" : template.Trim();
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["title"] = title,
                ["videotitle"] = title,
                ["author"] = author,
                ["remark"] = remark,
                ["id"] = awemeId,
                ["awemeid"] = awemeId,
                ["date"] = publishTime == default ? string.Empty : publishTime.ToString("yyyy-MM-dd"),
                ["releasetime"] = publishTime == default ? string.Empty : publishTime.ToString("yyyyMMdd"),
                ["year"] = publishTime == default ? string.Empty : publishTime.ToString("yyyy"),
                ["month"] = publishTime == default ? string.Empty : publishTime.ToString("MM"),
                ["resolution"] = resolution
            };

            string Build(Dictionary<string, string> map)
            {
                var raw = ReplacePlaceholders(tpl, map);
                raw = raw.Replace(" ", string.Empty).Replace("\t", string.Empty);
                raw = IllegalFolderChars.Replace(raw, string.Empty);
                raw = RepeatedSeparator.Replace(raw, "$1");
                raw = raw.Trim('-', '_', '+', '.');
                return raw;
            }

            if (Encoding.UTF8.GetByteCount(Build(values)) <= MaxNameBytes)
            {
                var fast = Build(values);
                return string.IsNullOrWhiteSpace(fast) ? NormalizeFallback(fallback) : fast;
            }

            // 超长时优先压缩标题段，作者、日期、分辨率等短字段尽量保留
            var originalTitle = values["title"];
            var titleChars = originalTitle.ToCharArray().ToList();
            while (titleChars.Count > 0)
            {
                titleChars.RemoveAt(titleChars.Count - 1);
                values["title"] = new string(titleChars.ToArray());
                var candidate = Build(values);
                if (Encoding.UTF8.GetByteCount(candidate) <= MaxNameBytes)
                {
                    return string.IsNullOrWhiteSpace(candidate) ? NormalizeFallback(fallback) : candidate;
                }
            }

            values["title"] = string.Empty;
            var withoutTitle = Build(values);
            var truncated = TruncateUtf8(withoutTitle, MaxNameBytes).Trim('-', '_', '+', '.');
            return string.IsNullOrWhiteSpace(truncated) ? NormalizeFallback(fallback) : truncated;
        }

        private static string NormalizeFallback(string fallback)
        {
            if (string.IsNullOrWhiteSpace(fallback))
            {
                return string.Empty;
            }

            var cleaned = IllegalFolderChars.Replace(fallback.Replace(" ", string.Empty), string.Empty);
            cleaned = RepeatedSeparator.Replace(cleaned, "$1").Trim('-', '_', '+', '.');
            return TruncateUtf8(cleaned, MaxNameBytes);
        }

        private static string CleanValue(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return string.Empty;
            }

            return Regex.Replace(input, @"[^\u4e00-\u9fa5a-zA-Z0-9×]", string.Empty).Replace(" ", string.Empty);
        }

        public static string ReplacePlaceholders(string template, IDictionary<string, string> values)
        {
            if (string.IsNullOrEmpty(template))
            {
                return string.Empty;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in values)
            {
                var key = pair.Key.Trim('{', '}').ToLowerInvariant();
                map[key] = pair.Value ?? string.Empty;
            }

            return PlaceholderRegex.Replace(template, match =>
            {
                var key = match.Groups["key"].Value.Trim('{', '}').ToLowerInvariant();
                return map.TryGetValue(key, out var value) ? value : match.Value;
            });
        }

        /// <summary>
        /// 折叠重复分隔符：指定分隔符时按整串分段、丢弃空段后重拼；未指定时按常见分隔符（+ - _）折叠连续重复并去首尾。
        /// </summary>
        public static string CollapseSeparators(string input, string separator = null)
        {
            if (string.IsNullOrEmpty(input))
            {
                return input ?? string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(separator))
            {
                var sep = separator.Trim();
                if (sep.Length > 0)
                {
                    // 字段内容里自带的重复 + - _ 也一并折叠（例如标题含 ++ 或 --）
                    input = RepeatedSeparator.Replace(input, "$1");
                    var parts = input.Split(new[] { sep }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(p => p.Trim())
                        .Where(p => p.Length > 0)
                        .ToList();
                    var joined = string.Join(sep, parts);
                    while (joined.StartsWith(sep, StringComparison.Ordinal))
                    {
                        joined = joined.Substring(sep.Length);
                    }

                    while (joined.EndsWith(sep, StringComparison.Ordinal))
                    {
                        joined = joined.Substring(0, joined.Length - sep.Length);
                    }

                    return joined;
                }
            }

            var collapsed = RepeatedSeparator.Replace(input, "$1");
            return collapsed.Trim('+', '-', '_');
        }

        public static string TruncateUtf8(string input, int maxBytes)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            var bytes = Encoding.UTF8.GetBytes(input);
            if (bytes.Length <= maxBytes)
            {
                return input;
            }

            var boundary = Math.Max(0, maxBytes);
            while (boundary > 0 && (bytes[boundary] & 0xC0) == 0x80)
            {
                boundary--;
            }

            return Encoding.UTF8.GetString(bytes, 0, boundary);
        }
    }
}
