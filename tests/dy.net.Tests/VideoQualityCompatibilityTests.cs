using dy.net.model.entity;
using dy.net.model.response;
using dy.net.service;
using dy.net.utils;

namespace dy.net.Tests;

public class VideoQualityCompatibilityTests
{
    [Fact]
    public void ReplacementAndSync_RespectQualityAndEncoderFallback()
    {
        var low = new VideoBitRate { IsH265 = 0, QualityType = 1, BitRateValue = 100, PlayAddr = new() { Width = 720, Height = 1280, UrlList = new() { "https://cdn.test/720" } } };
        var high = new VideoBitRate { IsH265 = 0, QualityType = 2, BitRateValue = 300, PlayAddr = new() { Width = 1080, Height = 1920, UrlList = new() { "https://cdn.test/1080" } } };
        var video = new Video { BitRate = new() { high, null, low } };
        var config = new AppConfig { VideoQuality = 720, VideoEncoder = 265 };
        Assert.Same(low, DouyinVideoQuality.Select(video, config));
        Assert.Equal("https://cdn.test/720", WorkReplacementMediaService.VideoCandidates(video, config)[0]);
        config.VideoQuality = 1080;
        Assert.Equal("https://cdn.test/1080", WorkReplacementMediaService.VideoCandidates(video, config)[0]);
    }

    [Fact]
    public void OriginalQualityOverride_PrefersOriginalEndpointAndRetainsFallbacks()
    {
        var video = new Video { PlayAddr = new() { Uri = "original id", UrlList = new() { "https://cdn.test/fallback" } } };
        var config = new AppConfig { VideoQuality = 720 };
        Assert.Equal("https://cdn.test/fallback", DouyinVideoQuality.Candidates(video, config)[0]);
        var urls = DouyinVideoQuality.Candidates(video, config, originalQuality: true);
        Assert.Contains("video_id=original%20id", urls[0]);
        Assert.Equal("https://cdn.test/fallback", urls[1]);
        Assert.Equal(720, config.VideoQuality);
    }
}
