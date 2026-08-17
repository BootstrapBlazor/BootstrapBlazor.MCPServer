// BootstrapBlazor.McpServer.Test/McpServiceVersionTests.cs
// T6：ResolveDocsRoot 纯函数五用例（槽解析/归一化/未命中清单/遗产模式/钉住槽缺失回落）。
// 离线，仅真实临时目录，不构造 McpService（其 AI/extractor 依赖不做行为断言）。
using BootstrapBlazor.McpServer.Services;

public class McpServiceVersionTests
{
    private static AppSettingsModel Settings(string pinRef, string outputDir) => new() { PinRef = pinRef, OutputDir = outputDir };

    private static string MakeSlot(string outputDir, string slot)
    {
        var d = Path.Combine(outputDir, slot);
        Directory.CreateDirectory(Path.Combine(d, "API"));
        File.WriteAllText(Path.Combine(d, "API", "Table.md"), "# Table");
        // Imp-3：ListSlots 改为「目录内含 manifest.json 才算槽」——notice 清单测试须以真实槽口径造夹具
        VersionSlot.SaveManifest(outputDir, slot, new(slot, "abc1234", null, DateTimeOffset.UtcNow, "ready"));
        return d;
    }

    [Fact]
    public void Version_Null_UsesPinnedSlot()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        MakeSlot(o, "v10.8.1");
        var root = McpService.ResolveDocsRoot(Settings("v10.8.1", o), null, out _);
        Assert.Equal(Path.Combine(o, "v10.8.1"), root);
    }

    [Fact]
    public void Version_BareNumber_Normalizes()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        MakeSlot(o, "v10.8.1");
        var root = McpService.ResolveDocsRoot(Settings("v10.8.1", o), "10.8.1.0", out _);
        Assert.Equal(Path.Combine(o, "v10.8.1"), root);
    }

    [Fact]
    public void UnknownVersion_ReturnsNullWithErrorListingSlots()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        MakeSlot(o, "v10.8.1"); MakeSlot(o, "main");
        var root = McpService.ResolveDocsRoot(Settings("v10.8.1", o), "7.0.0", out var notice);
        Assert.Null(root);
        Assert.NotNull(notice);
        Assert.Contains("v10.8.1", notice);
        Assert.Contains("main", notice);
    }

    [Fact]
    public void LegacyMode_IgnoresVersion_WithNotice()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(o, "API"));
        var root = McpService.ResolveDocsRoot(Settings("", o), "10.8.1", out var notice);
        Assert.Equal(o, root);
        Assert.NotNull(notice);
        Assert.Contains("legacy", notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoPinRefSlot_FallsBackToRootArtifacts()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(o, "API"));
        var root = McpService.ResolveDocsRoot(Settings("v10.9.0", o), null, out _);   // v10.9.0 槽不存在
        Assert.Equal(o, root);
    }

    [Theory] // T6 修复R1：路径穿越/盘符形 version 一律按非法处理，root 不得逃出 OutputDir
    [InlineData("c:")]    // 盘符形：Path.Combine(outputDir, "c:") 直接返回 "c:"（驱动器相对根），旧守卫漏放
    [InlineData("..")]    // 纯点段
    [InlineData("a/b")]   // 含路径分隔符
    public void UnsafeVersion_ReturnsNullWithInvalidNotice(string version)
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        MakeSlot(o, "v10.8.1");
        var root = McpService.ResolveDocsRoot(Settings("v10.8.1", o), version, out var notice);
        Assert.Null(root);
        Assert.NotNull(notice);
        Assert.Contains("Invalid", notice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("v10.8.1", notice); // notice 附可用槽清单
    }

    [Fact] // Imp-3：notice 清单与 GetAvailableVersions 口径统一——迁移期遗产根产物（无 manifest 的 API/Samples）不得列为可用槽误导 LLM
    public void NoticeListing_ExcludesLegacyDirs_WithoutManifest()
    {
        var o = Path.Combine(Path.GetTempPath(), "mcp6-" + Guid.NewGuid().ToString("N"));
        MakeSlot(o, "v10.8.1");
        Directory.CreateDirectory(Path.Combine(o, "API"));     // 遗产根产物（旧版 OutputDir 根目录结构）
        Directory.CreateDirectory(Path.Combine(o, "Samples"));

        var root = McpService.ResolveDocsRoot(Settings("v10.8.1", o), "7.0.0", out var notice);

        Assert.Null(root);
        Assert.Contains("v10.8.1", notice);
        Assert.DoesNotContain("API", notice);
        Assert.DoesNotContain("Samples", notice);
    }
}
