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
        Assert.Contains(typeof(DouyinReDownload), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(VideoDownloadTask), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(VideoDownloadTaskItem), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(OpenListSettings), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(EmailNotificationSettings), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(StorageMigrationTask), BusinessEntityRegistry.Types);
        Assert.Contains(typeof(OpenListDirectoryRepairItem), BusinessEntityRegistry.Types);
        var businessEntities = typeof(DouyinVideo).Assembly.GetTypes().Where(t => t.IsClass
            && t.Namespace == "dy.net.model.entity" && !t.Name.StartsWith("Qrtz") && t.GetCustomAttributes(typeof(SqlSugar.SugarTable), false).Length > 0);
        Assert.Empty(businessEntities.Except(BusinessEntityRegistry.Types));
        Assert.DoesNotContain(BusinessEntityRegistry.Types, type => type.Name.StartsWith("Qrtz"));
    }
}
