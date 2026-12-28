using dy.net.model.entity;
using dy.net.utils;
using Xunit;

namespace dy.net.tests.Unit;

public class LibraryTemplateTests
{
    private static DouyinVideo Video()
    {
        return new DouyinVideo
        {
            Author = "张三",
            VideoTitle = "今日午餐",
            AwemeId = "7300000000000000001",
            Resolution = "1920x1080",
            CreateTime = new DateTime(2025, 3, 5, 12, 0, 0),
            SyncTime = new DateTime(2026, 1, 1, 0, 0, 0)
        };
    }

    [Fact]
    public void Render_ReplacesAllKnownVariables()
    {
        var text = LibraryTemplate.Render("{author}-{title}-{resolution}-{date}-{id}", Video());
        Assert.Equal("张三-今日午餐-1920x1080-2025-03-05-7300000000000000001", text);
    }

    [Fact]
    public void Render_KeepsUnknownPlaceholder()
    {
        Assert.Equal("张三-{unknown}", LibraryTemplate.Render("{author}-{unknown}", Video()));
    }

    [Fact]
    public void Render_EmptyTemplateReturnsEmpty()
    {
        Assert.Equal(string.Empty, LibraryTemplate.Render("", Video()));
    }

    [Fact]
    public void Render_NullVideoReturnsEmpty()
    {
        Assert.Equal(string.Empty, LibraryTemplate.Render("{author}", null));
    }
}
