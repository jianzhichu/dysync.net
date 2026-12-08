using dy.net.utils;
using Xunit;

namespace dy.net.tests.Unit;

public class UserPathGuardTests
{
    [Theory]
    [InlineData("../appsettings.json")]
    [InlineData("..\\appsettings.json")]
    [InlineData("a/b.mp3")]
    [InlineData("a\\b.mp3")]
    [InlineData("..")]
    [InlineData(".")]
    public void ValidateFileName_RejectsPathComponents(string name)
    {
        Assert.Throws<UserPathException>(() => UserPathGuard.ValidateFileName(name, "文件"));
    }

    [Theory]
    [InlineData("silent_10.mp3")]
    [InlineData("自定义音乐.wav")]
    public void ValidateFileName_AllowsPlainNames(string name)
    {
        Assert.Equal(name, UserPathGuard.ValidateFileName(name, "文件"));
    }

    [Fact]
    public void IsUnder_UsesDirectoryBoundary()
    {
        Assert.True(UserPathGuard.IsUnder("/vol1/share/a.mp4", "/vol1/share"));
        Assert.True(UserPathGuard.IsUnder("/vol1/share", "/vol1/share"));
        Assert.False(UserPathGuard.IsUnder("/vol1/share-other/a.mp4", "/vol1/share"));
        Assert.False(UserPathGuard.IsUnder("/vol1/share/../other/a.mp4", "/vol1/share"));
    }

    [Fact]
    public void ValidateDirectory_RejectsRelativePath()
    {
        Assert.Throws<UserPathException>(() => UserPathGuard.ValidateDirectory("collect", "目录", false));
    }
}
