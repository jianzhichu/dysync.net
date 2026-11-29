using dy.net.model.entity;
using dy.net.model.response;

namespace dy.net.utils;

public static class DouyinVideoQuality
{
        public static VideoBitRate Select(Video video, AppConfig config)
        {
            if (video?.BitRate == null || !video.BitRate.Any())
                return null;

            var preferredH265 = config?.VideoEncoder == 265;
            var targetQuality = config?.VideoQuality ?? 0; // 0=原画, 1080=1080P超清, 720=720P高清

            var validStreams = video.BitRate
                .Where(v => v != null && v.PlayAddr?.UrlList?.Any(url => !string.IsNullOrWhiteSpace(url)) == true)
                .ToList();

            if (!validStreams.Any()) return null;

            VideoBitRate MatchStream(bool useH265, int quality)
            {
                var query = validStreams.Where(v => v.IsH265 == (useH265 ? 1 : 0));

                if (quality == 1080)
                {
                    var hit = query.Where(v => v.QualityType == 2 || v.PlayAddr.Height >= 1080 || v.PlayAddr.Width >= 1080)
                                   .OrderByDescending(v => v.BitRateValue)
                                   .FirstOrDefault();
                    if (hit != null) return hit;
                }
                else if (quality == 720)
                {
                    var hit = query.Where(v => v.QualityType == 1 ||
                                               ((v.PlayAddr.Height >= 720 && v.PlayAddr.Height < 1080) ||
                                                (v.PlayAddr.Width >= 720 && v.PlayAddr.Width < 1080)))
                                   .OrderByDescending(v => v.BitRateValue)
                                   .FirstOrDefault();
                    if (hit != null) return hit;
                }

                // 原画或该档位未指定时：返回该编码下码率最高项
                return query.OrderByDescending(v => v.BitRateValue).FirstOrDefault();
            }

            // 优先按用户所选编码和画质匹配，若拿不到（例如无265），严格保证自动回退到264
            return MatchStream(preferredH265, targetQuality)
                ?? MatchStream(!preferredH265, targetQuality)
                ?? validStreams.OrderByDescending(v => v.BitRateValue).FirstOrDefault();
        }

    public static List<string> Candidates(Video video, AppConfig config = null, bool originalQuality = false)
    {
        var effective = new AppConfig { VideoEncoder = config?.VideoEncoder, VideoQuality = originalQuality ? 0 : config?.VideoQuality ?? 0 };
        var selected = Select(video, effective);
        var urls = new List<string>();
        if (effective.VideoQuality == 0)
        {
            var uri = video?.PlayAddr?.Uri ?? selected?.PlayAddr?.Uri
                ?? video?.BitRate?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x?.PlayAddr?.Uri))?.PlayAddr?.Uri;
            if (!string.IsNullOrWhiteSpace(uri))
                urls.Add($"https://www.iesdouyin.com/aweme/v1/play/?video_id={System.Uri.EscapeDataString(uri)}&ratio=default&watermark=0&source=PackSourceEnum_PUBLISH");
        }
        urls.AddRange(selected?.PlayAddr?.UrlList ?? new List<string>());
        urls.AddRange((video?.BitRate ?? new List<VideoBitRate>()).Where(x => x != null)
            .OrderBy(x => x.IsH265 == (effective.VideoEncoder == 265 ? 1 : 0) ? 0 : 1)
            .ThenByDescending(x => x.BitRateValue).SelectMany(x => x.PlayAddr?.UrlList ?? new List<string>()));
        urls.AddRange(video?.PlayAddr?.UrlList ?? new List<string>());
        return urls.Where(x => System.Uri.TryCreate(x, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
            .Distinct(StringComparer.Ordinal).Take(12).ToList();
    }
}
