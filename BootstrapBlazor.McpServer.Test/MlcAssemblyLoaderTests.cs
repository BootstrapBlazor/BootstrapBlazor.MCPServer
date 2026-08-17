// BootstrapBlazor.McpServer.Test/MlcAssemblyLoaderTests.cs
// 目标 = 测试 bin 目录里的 BootstrapBlazor.dll（主项目 NuGet 依赖随 ProjectReference 复制，
// 自带 IComponent 派生类型，满足 spec §8「带框架依赖基类」）
using BootstrapBlazor.McpServer.Services;

public class MlcAssemblyLoaderTests
{
    private static string BinDir => Path.GetDirectoryName(typeof(MlcAssemblyLoaderTests).Assembly.Location)!;

    [Fact]
    public void LoadBootstrapBlazor_ResolvesComponentTypes()
    {
        using var result = MlcAssemblyLoader.LoadBootstrapBlazor(BinDir);
        Assert.NotNull(result);
        var asm = result!.Assembly;
        Assert.Equal("BootstrapBlazor", asm.GetName().Name);
        // GetTypes() 本身能成功 = resolver 三部分齐备（缺 AspNetCore.App 时在枚举类型处即抛解析异常）
        var anchor = asm.GetTypes().First(t => t.Name == "Divider");   // 非泛型公开组件（N1：Table 是泛型 Table`1，裸名不存在；Divider 已实证存在且 public 非抽象）
        // IComponent 定义在框架 Microsoft.AspNetCore.Components.dll——经组件类型的接口链反查，
        // 不能在 BootstrapBlazor.dll 的 GetTypes() 里找（那里只有本程序集类型）
        var iComponent = anchor.GetInterfaces().Concat(anchor.GetInterfaces().SelectMany(i => i.GetInterfaces()))
            .FirstOrDefault(i => i.FullName == "Microsoft.AspNetCore.Components.IComponent");
        Assert.NotNull(iComponent);
        var components = asm.GetTypes().Where(t => t.IsPublic && !t.IsAbstract && iComponent!.IsAssignableFrom(t)).ToList();
        Assert.True(components.Count > 50);
        Assert.Contains(components, t => t.Name == "Divider");
    }

    [Fact]
    public void DisposedContext_ReleasesFileMapping()
    {
        // 热修 #2 回归锁：Dispose 后必须能以写权限打开目标 DLL——未释放的 MLC 映射
        // 会让下一次提取的 build 复制步骤 MSB3027 锁死（v10.0.0 生产事故形态）。
        // 目标用临时副本：T9 哨兵在同进程对测试 bin 原件做 Assembly.LoadFrom（进程级锁、
        // 设计如此），对原件断言写权限会被其合法持有挡住
        var dir = Path.Combine(Path.GetTempPath(), "mlc-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.Copy(Path.Combine(BinDir, "BootstrapBlazor.dll"), Path.Combine(dir, "BootstrapBlazor.dll"));
        try
        {
            var result = MlcAssemblyLoader.LoadBootstrapBlazor(dir);
            Assert.NotNull(result);
            result!.Dispose();
            using var fs = File.Open(Path.Combine(dir, "BootstrapBlazor.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            Assert.True(fs.Length > 0);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void LoadBootstrapBlazor_MissingDir_ReturnsNull()
        => Assert.Null(MlcAssemblyLoader.LoadBootstrapBlazor(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"))));
}
