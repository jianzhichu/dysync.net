using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Xunit;

namespace dy.net.tests.Unit;

public class LibraryStorageTests
{
    private static LibrarySetting Setting(bool enabled = true, string layout = "author", string priority = "root")
    {
        return new LibrarySetting
        {
            Id = "default",
            UnifiedRootEnabled = enabled,
            UnifiedRootPath = "/app/all",
            Layout = layout,
            SavePathPriority = priority
        };
    }

    [Fact]
    public void ResolveUnifiedBase_DisabledReturnsNull()
    {
        var result = LibraryStorage.ResolveUnifiedBase(Setting(false), VideoTypeEnum.dy_collects, new DateTime(2025, 3, 5), "张三", false);
        Assert.Null(result);
    }

    [Fact]
    public void ResolveUnifiedBase_NotApplicableTypeReturnsNull()
    {
        Assert.Null(LibraryStorage.ResolveUnifiedBase(Setting(), VideoTypeEnum.dy_mix, new DateTime(2025, 3, 5), "张三", false));
        Assert.Null(LibraryStorage.ResolveUnifiedBase(Setting(), VideoTypeEnum.dy_series, new DateTime(2025, 3, 5), "张三", false));
    }

    [Fact]
    public void ResolveUnifiedBase_AuthorLayoutIncludesAuthorFolder()
    {
        var result = LibraryStorage.ResolveUnifiedBase(Setting(), VideoTypeEnum.dy_collects, new DateTime(2025, 3, 5), "张三", false);
        Assert.Equal(Path.Combine("/app/all", "张三"), result);
    }

    [Fact]
    public void ResolveUnifiedBase_MonthAndFlatLayouts()
    {
        var month = LibraryStorage.ResolveUnifiedBase(Setting(layout: "month"), VideoTypeEnum.dy_favorite, new DateTime(2025, 3, 5), "张三", false);
        Assert.Equal(Path.Combine("/app/all", "2025-03"), month);
        var flat = LibraryStorage.ResolveUnifiedBase(Setting(layout: "flat"), VideoTypeEnum.dy_follows, new DateTime(2025, 3, 5), "张三", false);
        Assert.Equal("/app/all", flat);
    }

    [Fact]
    public void ResolveUnifiedBase_CustomPriorityKeepsCustomAuthorOnOldRoot()
    {
        Assert.Null(LibraryStorage.ResolveUnifiedBase(Setting(priority: "custom"), VideoTypeEnum.dy_collects, new DateTime(2025, 3, 5), "自定义夹", true));
        Assert.NotNull(LibraryStorage.ResolveUnifiedBase(Setting(priority: "root"), VideoTypeEnum.dy_collects, new DateTime(2025, 3, 5), "自定义夹", true));
        Assert.NotNull(LibraryStorage.ResolveUnifiedBase(Setting(priority: "custom"), VideoTypeEnum.dy_collects, new DateTime(2025, 3, 5), "张三", false));
    }

    [Fact]
    public void ResolveRecycleBase_PrefersExplicitPathThenUnifiedRootThenSourceRoot()
    {
        var custom = Setting();
        custom.RecyclePath = "/data/recycle";
        Assert.Equal("/data/recycle", LibraryStorage.ResolveRecycleBase(custom, "/app/collect"));
        Assert.Equal("/app/all", LibraryStorage.ResolveRecycleBase(Setting(enabled: true), "/app/collect"));
        Assert.Equal("/app/collect", LibraryStorage.ResolveRecycleBase(Setting(enabled: false), "/app/collect"));
    }

    [Fact]
    public void Normalize_FixesInvalidLayoutAndPriority()
    {
        var setting = LibraryStorage.Normalize(new LibrarySetting { Layout = "weird", SavePathPriority = "x" });
        Assert.Equal("author", setting.Layout);
        Assert.Equal("root", setting.SavePathPriority);
        Assert.Equal("/app/all", setting.UnifiedRootPath);
    }

    [Fact]
    public void LibraryTemplate_RendersRemarkPlaceholder()
    {
        var video = new DouyinVideo { Author = "张三", VideoTitle = "今日午餐", AwemeId = "123", CreateTime = new DateTime(2025, 3, 5) };
        Assert.Equal("张三-老王-123", LibraryTemplate.Render("{author}-{remark}-{id}", video, "老王"));
        Assert.Equal("张三-123", LibraryTemplate.Render("{author}-{remark}-{id}", video));
    }

    [Fact]
    public void LibraryTemplate_SupportsLegacySystemPlaceholders()
    {
        var video = new DouyinVideo { Author = "张三", VideoTitle = "今日午餐", AwemeId = "123", Resolution = "720x1036", CreateTime = new DateTime(2025, 3, 5) };
        Assert.Equal("张三-今日午餐-720x1036", LibraryTemplate.Render("{Author}-{VideoTitle}-{Resolution}", video, null, "-"));
        Assert.Equal("张三-20250305", LibraryTemplate.Render("{Author}-{ReleaseTime}", video, null, "-"));
        // 未指定分隔符时保留模板里的字面连接符
        Assert.Equal("张三+20250305", LibraryTemplate.Render("{Author}+{ReleaseTime}", video));
    }

    [Fact]
    public void LibraryTemplate_Folder_DefaultTitleAndComboTemplate()
    {
        var video = new DouyinVideo { Author = "张三", VideoTitle = "蜀道难++20220603+720×1036", AwemeId = "123", CreateTime = new DateTime(2022, 6, 3) };
        Assert.Equal("蜀道难20220603720×1036", LibraryTemplate.RenderFolder("{title}", video, null, "张三", "fallback"));
        Assert.Equal("2022-06-03-张三-蜀道难20220603720×1036", LibraryTemplate.RenderFolder("{date}-{author}-{title}", video, null, "张三", "fallback"));
    }

    [Fact]
    public void LibraryTemplate_Folder_FoldsRepeatedSeparators()
    {
        var video = new DouyinVideo { Author = "张三", VideoTitle = "蜀道难", CreateTime = new DateTime(2022, 6, 3) };
        // 空占位符会产生连续分隔符，统一折叠
        Assert.Equal("2022-06-03-张三", LibraryTemplate.RenderFolder("{date}-{remark}-{author}", video, null, "张三", "fallback"));
    }

    [Fact]
    public void LibraryTemplate_Folder_TruncatesOver100BytesByCompressingTitle()
    {
        var video = new DouyinVideo { Author = "张三", VideoTitle = new string('长', 80), CreateTime = new DateTime(2022, 6, 3) };
        var folder = LibraryTemplate.RenderFolder("{date}-{author}-{title}", video, null, "张三", "fallback");
        var bytes = System.Text.Encoding.UTF8.GetBytes(folder);
        Assert.True(bytes.Length <= LibraryTemplate.MaxNameBytes, "字节数 " + bytes.Length);
        Assert.StartsWith("2022-06-03-张三-", folder);
        Assert.EndsWith("长", folder);
    }

    [Fact]
    public void Normalize_FillsNewDefaultsAndClampsPlayback()
    {
        var setting = LibraryStorage.Normalize(new LibrarySetting
        {
            FolderNameTemplate = "",
            AuthorRenamePolicy = "weird",
            PlaybackSpeed = 10
        });
        Assert.Equal("{title}", setting.FolderNameTemplate);
        Assert.Equal("notify", setting.AuthorRenamePolicy);
        Assert.True(setting.PlaybackAutoNext);
        Assert.True(setting.PlaybackMuted);
        Assert.Equal(3.0, setting.PlaybackSpeed);

        var auto = LibraryStorage.Normalize(new LibrarySetting { AuthorRenamePolicy = "auto_name", FolderNameTemplate = "{date}-{author}-{title}" });
        Assert.Equal("auto_name", auto.AuthorRenamePolicy);
        Assert.Equal("{date}-{author}-{title}", auto.FolderNameTemplate);
    }

    [Fact]
    public void VideoTitleGenerator_FoldsRepeatedSeparators()
    {
        var data = new VideoTitleDataTemplate { VideoTitle = "午餐", Author = "张三", Remark = "", Id = "1", ReleaseTime = new DateTime(2025, 3, 5) };
        Assert.Equal("张三-午餐-20250305", VideoTitleGenerator.Generate("{Author}-{Remark}-{VideoTitle}-{ReleaseTime}", data, separator: "-"));
        Assert.Equal("张三-午餐-20250305", VideoTitleGenerator.Generate("{Author}-{Remark}-{VideoTitle}-{ReleaseTime}", data));

        // 标题里自带的重复 + 也要折叠（蜀道难++20220603+720x1036 -> 蜀道难+20220603+720x1036）
        var oldStyle = new VideoTitleDataTemplate { VideoTitle = "蜀道难++20220603+720x1036", Id = "1" };
        // 系统文件名模板先按既有清洗规则去掉标题里的符号，故 ++ 不残留
        Assert.Equal("蜀道难20220603720x1036", VideoTitleGenerator.Generate("{VideoTitle}", oldStyle, separator: "-"));
        Assert.Equal("蜀道难+20220603+720x1036", LibraryTemplate.CollapseSeparators("蜀道难++20220603+720x1036"));
        Assert.Equal("蜀道难+20220603+720x1036", LibraryTemplate.Render("{title}", new DouyinVideo { VideoTitle = "蜀道难++20220603+720x1036" }, null, "-"));
    }

    [Fact]
    public void VideoTitleGenerator_RendersRemarkPlaceholder()
    {
        var data = new VideoTitleDataTemplate { VideoTitle = "午餐", Author = "张三", Remark = "备注王", Id = "1", ReleaseTime = new DateTime(2025, 3, 5) };
        Assert.Equal("备注王-午餐-20250305", VideoTitleGenerator.Generate("{Remark}-{VideoTitle}-{ReleaseTime}", data));
    }

    [Fact]
    public void Perceptual_ComparesHashesAndDuration()
    {
        var a = new PerceptualInfo { DurationMs = 10000, Hash1 = "0000000000000000", Hash2 = "ffffffffffffffff", Hash3 = "0000000000000000" };
        var b = new PerceptualInfo { DurationMs = 10400, Hash1 = "0000000000000001", Hash2 = "fffffffffffffffe", Hash3 = "0000000000000000" };
        var c = new PerceptualInfo { DurationMs = 10000, Hash1 = "ffffffffffffffff", Hash2 = "0000000000000000", Hash3 = "ffffffffffffffff" };
        var far = new PerceptualInfo { DurationMs = 20000, Hash1 = "0000000000000000", Hash2 = "ffffffffffffffff", Hash3 = "0000000000000000" };

        Assert.Equal(1, VideoPerceptual.Hamming("0000000000000000", "0000000000000001"));
        Assert.True(VideoPerceptual.AreSimilar(a, b));
        Assert.False(VideoPerceptual.AreSimilar(a, c));
        Assert.False(VideoPerceptual.AreSimilar(a, far));
    }
}
