using dy.net.Controllers;
using dy.net.extension;
using dy.net.model.dto;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace dy.net.tests.Unit;

/// <summary>
/// 回归测试：getmp3 是匿名接口，必须只允许播放应用数据目录下的音频文件，
/// 不能通过 ../、反斜杠或绝对路径读取其他文件（审核退回的直接原因）。
/// </summary>
public class ConfigControllerMp3Tests : IDisposable
{
    private readonly string _root;
    private readonly string _originalDataFolder;

    public ConfigControllerMp3Tests()
    {
        _root = Path.Combine(Path.GetTempPath(), "dysync-mp3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "ok.mp3"), "x");

        _originalDataFolder = ServiceExtension.FnDataFolder;
        ServiceExtension.FnDataFolder = _root;
    }

    public void Dispose()
    {
        ServiceExtension.FnDataFolder = _originalDataFolder;
        try { Directory.Delete(_root, recursive: true); } catch { /* 测试清理失败不影响结论 */ }
    }

    private static ConfigController CreateController()
        => new(null, null, null, null, null, null, null, null, null, null);

    [Theory]
    [InlineData("../ok.mp3")]
    [InlineData("..\\ok.mp3")]
    [InlineData("/etc/passwd")]
    [InlineData("appsettings.json")]
    [InlineData("ok.txt")]
    public async Task GetMp3_RejectsTraversalAndNonAudio(string name)
    {
        var result = await CreateController().GetMp3(name);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<DouyinApiResponse<object>>(ok.Value);
        Assert.NotEqual(ResponseCode.Success, response.Code);
    }

    [Fact]
    public async Task GetMp3_RejectsExistingMp3OutsideRoot()
    {
        var outside = Path.Combine(
            Path.GetDirectoryName(_root)!,
            Path.GetFileName(_root) + "-outside.mp3");
        File.WriteAllText(outside, "secret");

        try
        {
            // 相对穿越
            var relative = await CreateController().GetMp3(
                ".." + Path.DirectorySeparatorChar + Path.GetFileName(outside));
            var relativeOk = Assert.IsType<OkObjectResult>(relative);
            Assert.NotEqual(ResponseCode.Success,
                Assert.IsType<DouyinApiResponse<object>>(relativeOk.Value).Code);

            // 绝对路径
            var absolute = await CreateController().GetMp3(outside);
            var absoluteOk = Assert.IsType<OkObjectResult>(absolute);
            Assert.NotEqual(ResponseCode.Success,
                Assert.IsType<DouyinApiResponse<object>>(absoluteOk.Value).Code);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task GetMp3_AllowsFileInsideDataFolder()
    {
        var result = await CreateController().GetMp3("ok.mp3");

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("ok.mp3", file.FileDownloadName);
        file.FileStream.Dispose();
    }
}
