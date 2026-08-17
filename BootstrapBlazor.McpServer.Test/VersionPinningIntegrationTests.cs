// BootstrapBlazor.McpServer.Test/VersionPinningIntegrationTests.cs
// T9 版本固定性端到端集成测试（离线双版本夹具）。锁定属性：某版本的提取产物与该版本目标程序集的组件集精确一致——
// 不漏（确实存在的都在）、不串版本（更新版本的组件不出现）、不串宿主（坑①哨兵：宿主 10.3.2 的真实组件绝不出现）。
// 链路全真实：现场 dotnet build 夹具（FrameworkReference 免 NuGet）→ LayOutBbRepo 摆 repo 结构 →
// DocsExtractorService.Extract（T5 MLC 化，正是本测试要压的链路）→ McpService.ResolveDocsRoot（internal，InternalsVisibleTo）。
// 第二测用 AppSettingsModel 直构、不经 {BaseDirectory}/data/config.json → 无需 [Collection("AppSettingsFile")]。
using System.Diagnostics;
using System.Reflection;
using BootstrapBlazor.McpServer.Services;
using Microsoft.Extensions.Logging.Abstractions;

public class VersionPinningIntegrationTests
{
    /// <summary>两测试复用同一批真实提取产物（xunit 同类内串行执行；Lazy 使夹具编译+提取只发生一次）。</summary>
    private static readonly Lazy<(string Output, string V1Slot, string V2Slot)> Slots = new(PrepareSlots);

    private static (string Output, string V1Slot, string V2Slot) PrepareSlots()
    {
        // 哨兵确定性武装（T9 修复R1）：生产恒真前提是宿主 BB 已在进程内（Program.cs AddBootstrapBlazor()），
        // 而本测试链路（Extract 只触框架类型、Program.Main 不执行）从不加载宿主 BB——若 T5 被回退为旧
        // in-proc 代码（GetAssemblies.FirstOrDefault ?? LoadFrom(夹具 DLL)），隔离跑本类会假阴性。
        // 此处显式 LoadFrom 测试宿主 bin 的宿主包副本，注入该前提：绿路径零影响（MLC 分支不查进程内），
        // 且绿测即活体证明 MLC 压过进程内宿主副本；T5 回退时哨兵必红（宿主 Table/Divider 串入产物）。
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "BootstrapBlazor.dll"));

        var v1 = LayOutBbRepo(BuildFixture("BBFake.V1"), new[] { "ComponentA" });
        var v2 = LayOutBbRepo(BuildFixture("BBFake.V2"), new[] { "ComponentA", "ComponentB" });
        var output = Path.Combine(Path.GetTempPath(), "out-" + Guid.NewGuid().ToString("N"));
        var extractor = new DocsExtractorService(NullLogger<DocsExtractorService>.Instance);

        var v1Slot = Path.Combine(output, "v1.0.0");
        var v2Slot = Path.Combine(output, "v2.0.0");
        extractor.Extract(v1, v1Slot);
        extractor.Extract(v2, v2Slot);
        // Imp-3 口径对齐：生产槽必含 manifest.json（流水线 RunPipeline 落盘）；本夹具直调 Extract 绕过流水线，
        // 补齐以还原槽不变量（ListSlots/GetAvailableVersions 只认含 manifest 的目录）
        VersionSlot.SaveManifest(output, "v1.0.0", new("v1.0.0", "fxv1c0m", "1.0.0", DateTimeOffset.UtcNow, "ready"));
        VersionSlot.SaveManifest(output, "v2.0.0", new("v2.0.0", "fxv2c0m", "2.0.0", DateTimeOffset.UtcNow, "ready"));
        return (output, v1Slot, v2Slot);
    }

    /// <summary>现场编译夹具假 BootstrapBlazor 程序集（AssemblyName=BootstrapBlazor，仅 FrameworkReference，离线零 NuGet）。</summary>
    private static string BuildFixture(string fixtureName)
    {
        var src = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);
        var outDir = Path.Combine(Path.GetTempPath(), "fx-" + Guid.NewGuid().ToString("N"));
        var psi = new ProcessStartInfo("dotnet", $"build \"{src}\" -c Release -o \"{outDir}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true   // brief 增强：仅重定向 stderr（stdout 未重定向，无管道死锁），失败时附可诊断信息
        };
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"fixture dotnet build failed (exit {p.ExitCode}): {stderr}");
        return outDir;
    }

    /// <summary>摆成提取器期望的 basePath（repo 检出且构建完成后）结构。</summary>
    private static string LayOutBbRepo(string dllDir, string[] sampleNames)
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "bb-" + Guid.NewGuid().ToString("N"));
        var bin = Path.Combine(baseDir, "src/BootstrapBlazor/bin/Release/net10.0");
        Directory.CreateDirectory(bin);   // 递归创建全部父目录（src/BootstrapBlazor 随之就位，brief 后置的显式 Create 冗余故省去）
        foreach (var f in Directory.GetFiles(dllDir)) File.Copy(f, Path.Combine(bin, Path.GetFileName(f)));
        // XML 成员名须过 Extract 的硬过滤 StartsWith("P:BootstrapBlazor.Components.")，故前缀保持 Components.Fakes
        // （夹具真实命名空间是 BootstrapBlazor.Fakes，summary key 对不上仅致说明列回退 "-"，不影响文件名断言）
        File.WriteAllText(Path.Combine(baseDir, "src/BootstrapBlazor/BootstrapBlazor.xml"),
            "<?xml version=\"1.0\"?><doc><members>" +
            string.Join("", sampleNames.Select(n => $"<member name=\"P:BootstrapBlazor.Components.Fakes.{n}.Title\"><summary>fake {n}</summary></member>")) +
            "</members></doc>");
        Directory.CreateDirectory(Path.Combine(baseDir, "src/BootstrapBlazor.Server/Components/Samples"));
        Directory.CreateDirectory(Path.Combine(baseDir, "src/BootstrapBlazor.Server/Locales"));
        File.WriteAllText(Path.Combine(baseDir, "src/BootstrapBlazor.Server/Locales/zh-CN.json"), "{}");
        // 注意：{"src":{}} 而非 {}——Extract 无 try/catch 地 GetProperty("src")，{} 必抛 KeyNotFoundException（第三轮 plan 审核实证）
        File.WriteAllText(Path.Combine(baseDir, "src/BootstrapBlazor.Server/docs.json"), """{"src":{}}""");
        return baseDir;
    }

    [Fact]
    public void Extraction_Reflects_Exactly_The_TargetAssembly_Version()
    {
        var (_, v1Slot, v2Slot) = Slots.Value;

        var v1Api = Directory.GetFiles(Path.Combine(v1Slot, "API"), "*.md").Select(Path.GetFileNameWithoutExtension).ToList();
        var v2Api = Directory.GetFiles(Path.Combine(v2Slot, "API"), "*.md").Select(Path.GetFileNameWithoutExtension).ToList();

        Assert.Contains("ComponentA", v1Api);                                            // 不漏
        Assert.DoesNotContain("ComponentB", v1Api);                                      // 不串版本（更新版本的组件不出现）
        Assert.Contains("ComponentA", v2Api);
        Assert.Contains("ComponentB", v2Api);                                            // v2 双组件齐
        Assert.DoesNotContain("Table", v1Api);
        Assert.DoesNotContain("Divider", v1Api);                                         // 不串宿主 10.3.2（坑①哨兵）
        // md 参数表确实来自本夹具的程序集反射（[Parameter] Title 行），非陈旧/空文件
        Assert.Contains("| Title |", File.ReadAllText(Path.Combine(v1Slot, "API", "ComponentA.md")));
        // 本夹具 bin 无任何 NuGet 依赖 → 同时实证 MlcAssemblyLoader 三部分 resolver（目标目录 + AspNetCore.App + 运行时目录；缺框架目录时本测试必红）
    }

    [Fact]
    public void ResolveDocsRoot_Routes_RealSlots_EndToEnd()
    {
        var (output, v1Slot, v2Slot) = Slots.Value;   // 产物来自真实提取链路（非 T6 单测的手摆目录）
        var settings = new AppSettingsModel { PinRef = "v1.0.0", OutputDir = output };   // 直构，不经文件

        Assert.Equal(v1Slot, McpService.ResolveDocsRoot(settings, null, out _));         // version 缺省 → 钉住 v1.0.0 槽
        Assert.Equal(v2Slot, McpService.ResolveDocsRoot(settings, "2.0.0", out _));      // 裸版本号归一化命中
        Assert.Equal(v2Slot, McpService.ResolveDocsRoot(settings, "v2.0.0", out _));     // v 前缀直命中
        Assert.Null(McpService.ResolveDocsRoot(settings, "7.0.0", out var notice));      // 未命中 → null + 可用槽清单
        Assert.NotNull(notice);
        Assert.Contains("v1.0.0", notice);
        Assert.Contains("v2.0.0", notice);
    }
}
