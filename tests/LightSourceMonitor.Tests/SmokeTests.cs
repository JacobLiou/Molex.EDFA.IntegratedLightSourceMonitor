using Xunit;

namespace LightSourceMonitor.Tests;

public class SmokeTests
{
    [Fact]
    public void TestHostLoadsReferencedAssemblies()
    {
        // 占位冒烟：验证 x86 测试宿主能加载被测程序集（x86 PE 标记）。
        var driverSettings = new LightSourceMonitor.Models.DriverSettings();
        Assert.NotNull(driverSettings);
        Assert.Equal("Simulated", driverSettings.Mode);
    }
}
