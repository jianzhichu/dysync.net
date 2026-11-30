using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Xunit;
namespace dy.net.tests.Unit;
public class VideoDuplicatePolicyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CustomCollectOutranksDefaultRegardlessOfGenericDedup(bool auto)
    {
        var config = new AppConfig { AutoDistinct = auto };
        var cookie = new DouyinCookie { UseCollectFolder = true };
        Assert.True(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_collects }, cookie, VideoTypeEnum.dy_custom_collect, true));
        Assert.False(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_custom_collect }, cookie, VideoTypeEnum.dy_collects, true));
    }
    [Fact]
    public void CustomCollectUsesConfiguredCollectRankAgainstOtherTypes()
    {
        var config = new AppConfig { AutoDistinct = true, PriorityLevel = "[{\"Id\":2,\"Sort\":1},{\"Id\":1,\"Sort\":2},{\"Id\":3,\"Sort\":3}]" };
        Assert.True(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_favorite }, new(), VideoTypeEnum.dy_custom_collect, true));
        Assert.False(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_custom_collect }, new(), VideoTypeEnum.dy_favorite, true));
    }
    [Fact]
    public void RecordOnlyModePreservesManuallyMovedFilesButAllowsExistingDefaultPromotion()
    {
        var config = new AppConfig { AutoDistinct = true, SkipFileExistenceCheck = true };
        var existing = new DouyinVideo { ViedoType = VideoTypeEnum.dy_collects };
        Assert.True(VideoDuplicatePolicy.ShouldDownload(config, existing, new() { UseCollectFolder = true }, VideoTypeEnum.dy_custom_collect, true));
        Assert.False(VideoDuplicatePolicy.ShouldDownload(config, existing, new() { UseCollectFolder = true }, VideoTypeEnum.dy_custom_collect, false));
    }
    [Fact]
    public void BrokenPriorityJsonUsesSafeDefaultAndExistingMixCannotBeDisplaced()
    {
        var config = new AppConfig { AutoDistinct = true, PriorityLevel = "not-json" };
        Assert.True(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_follows }, new(), VideoTypeEnum.dy_collects, true));
        Assert.False(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_mix }, new(), VideoTypeEnum.dy_favorite, true));
        Assert.False(VideoDuplicatePolicy.ShouldDownload(config, new() { ViedoType = VideoTypeEnum.dy_custom_collect }, new(), VideoTypeEnum.dy_custom_collect, true));
    }
}
