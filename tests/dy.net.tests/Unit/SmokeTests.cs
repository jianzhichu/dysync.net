using dy.net.model.entity;
using Xunit;

namespace dy.net.tests.Unit;

public class SmokeTests
{
    /// <summary>
    /// 冒烟：实体白名单注册完整（同时验证测试项目能引用主项目并跑起来）
    /// </summary>
    [Fact]
    public void BusinessEntityRegistry_ContainsCoreEntities()
    {
        Assert.Contains(typeof(DouyinVideo), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(DouyinCookie), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(AdminUserInfo), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(AudioExport), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryOperation), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryTombstone), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryHash), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibrarySetting), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryRecycle), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryTask), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(FollowRemark), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(LibraryPerceptual), BusinessEntityRegistry.Types);
        Assert.Equal(21, BusinessEntityRegistry.Types.Length);
    }
}
