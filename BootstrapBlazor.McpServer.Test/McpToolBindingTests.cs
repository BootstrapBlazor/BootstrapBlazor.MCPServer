// BootstrapBlazor.McpServer.Test/McpToolBindingTests.cs
// Imp-1 绑定层契约测试：锁住 GetComponentList 的 wire-schema 兼容性——可选参数（args 默认 null）不进 schema required，
// 旧客户端空参调用不得抛 ArgumentException；嵌套 { args: { version } } 形态正常绑定。
// 此前 48 测全停在方法层，正是漏掉协议层绑定才放走该缺陷。
// 路径说明（SDK 0.9.0-preview.2）：McpServerTool.Create 内部即 AIFunctionFactory.Create(method, target,
// options{SerializerOptions = McpJsonUtilities.DefaultOptions})——schema 经 ProtocolTool.InputSchema 公开断言，
// 绑定行为经同一工厂+同一序列化选项的 AIFunction 装配驱动（McpServerTool.InvokeAsync 需 RequestContext/真实服务器，不经此暴露）。
// 另含：McpService.PinVersion 空 ref 不抛（Imp-2b）、GetAvailableVersions 空输出/尾部分隔符（终审顺手项3）。
using System.Text.Json;
using BootstrapBlazor.McpServer.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

[Collection("AppSettingsFile")] // 共享 data/config.json 落盘路径，与其他文件写测试串行
public class McpToolBindingTests
{
    private static (McpService mcp, AppSettingsManager cfg) Make(AppSettingsModel st)
    {
        var cfg = new AppSettingsManager();
        cfg.SaveSettings(st); // ExtractionService 经 cfg.LoadSettings() 读回（与生产 DI 工厂一致的读取链）
        var ext = new ExtractionService(new NoopGit(), new NoopRunner(),
            (b, o) => { }, () => cfg.LoadSettings(), NullLogger<ExtractionService>.Instance);
        var mcp = new McpService(
            new DocsExtractorService(NullLogger<DocsExtractorService>.Instance),
            new AiIntegrationService(new HttpClient(), cfg, NullLogger<AiIntegrationService>.Instance),
            NullLogger<McpService>.Instance, cfg, ext);
        return (mcp, cfg);
    }

    private static string MakeSlotDocs(string outputDir, string slot, string componentName)
    {
        var d = Path.Combine(outputDir, slot, "API");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, componentName + ".md"), "# " + componentName);
        return d;
    }

    /// <summary>与 McpServerTool.Create(Delegate) 内部装配完全一致的绑定工厂（同一 AIFunctionFactory + McpJsonUtilities.DefaultOptions）。</summary>
    private static AIFunction CreateBoundFunction(Delegate method)
        => AIFunctionFactory.Create(method, new AIFunctionFactoryOptions { SerializerOptions = McpJsonUtilities.DefaultOptions });

    private static async Task<string> InvokeTextAsync(AIFunction function, Dictionary<string, object?>? args)
    {
        var result = await function.InvokeAsync(args == null ? null : new AIFunctionArguments(args));
        var text = result as string ?? result?.ToString();
        Assert.NotNull(text);
        return text!;
    }

    [Fact] // Imp-1 核心：wire-schema 上 args 不得列为 required（旧客户端空参调用即在此抛 ArgumentException）
    public void GetComponentList_Schema_DoesNotRequireArgs()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        MakeSlotDocs(o, "v10.8.1", "Table");
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var tool = McpServerTool.Create(mcp.GetComponentList);
        var schema = tool.ProtocolTool.InputSchema;
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.True(schema.GetProperty("properties").TryGetProperty("args", out _)); // 参数形态保留（嵌套 {args:{version}}）
        Assert.False(schema.TryGetProperty("required", out var required) &&
                     required.EnumerateArray().Any(p => p.GetString() == "args"),
            "args 不得进 required：可选参数（默认 null）是空参兼容的根");
    }

    [Fact] // Imp-1 核心：旧客户端空参（arguments:{}）调用不抛异常，按钉住槽返回清单
    public async Task GetComponentList_EmptyArguments_BindsNull_DoesNotThrow()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        MakeSlotDocs(o, "v10.8.1", "Table");
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var f = CreateBoundFunction(mcp.GetComponentList);
        var text = await InvokeTextAsync(f, null); // 修复前 args 为必填 → 绑定抛 ArgumentException
        Assert.Contains("Table", text);
    }

    [Fact] // Imp-1：嵌套 { args: { version } } 形态（协议层真实 wire 形式，JsonElement）正常绑定目标版本
    public async Task GetComponentList_NestedArgs_BindsVersion()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        MakeSlotDocs(o, "v10.8.1", "Table");
        MakeSlotDocs(o, "v9.0.0", "OldButton");
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var f = CreateBoundFunction(mcp.GetComponentList);
        var text = await InvokeTextAsync(f, new Dictionary<string, object?>
        {
            ["args"] = JsonSerializer.SerializeToElement(new { version = "v9.0.0" }),
        });
        Assert.Contains("OldButton", text);
        Assert.DoesNotContain("Table", text); // 命中 v9.0.0 槽而非钉住槽
    }

    [Fact] // Imp-2b（MCP 侧）：PinVersion 空 ref 经绑定层调用返回错误文案而非抛异常，且 PinRef 不落盘
    public async Task PinVersion_EmptyRef_ReturnsErrorText_DoesNotThrow()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        var (mcp, cfg) = Make(new AppSettingsModel { PinRef = "keepme", OutputDir = o });

        var f = CreateBoundFunction(mcp.PinVersion);
        var text = await InvokeTextAsync(f, new Dictionary<string, object?>
        {
            ["args"] = JsonSerializer.SerializeToElement(new { @ref = "" }),
        });
        Assert.Contains("Invalid", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keepme", cfg.LoadSettings().PinRef); // 垃圾 PinRef 未写入 config
    }

    [Fact] // 终审顺手项3：空输出给自解释文案（含 legacy 附注）
    public void GetAvailableVersions_NoSlots_ReturnsPlaceholder()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "", OutputDir = o });
        var text = mcp.GetAvailableVersions();
        Assert.Contains("no versions extracted yet", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("legacy mode", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // 终审顺手项3：未钉住槽的行不得以 " | " 悬挂结尾；钉住槽带 [PINNED] 标记
    public void GetAvailableVersions_NoTrailingSeparator_PinsMarked()
    {
        var o = Path.Combine(Path.GetTempPath(), "bind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(o);
        VersionSlot.SaveManifest(o, "v10.8.1", new("v10.8.1", "abc1234", "10.8.1.0", DateTimeOffset.UtcNow, "ready"));
        VersionSlot.SaveManifest(o, "main", new("main", "def5678", null, DateTimeOffset.UtcNow, "ready"));
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var text = mcp.GetAvailableVersions();
        Assert.Contains("[PINNED]", text);
        Assert.Contains("v10.8.1", text);
        Assert.Contains("main", text);
        foreach (var line in text.Split('\n'))
            Assert.False(line.TrimEnd().EndsWith("|"), $"行尾悬挂分隔符: '{line}'");
    }

    /// <summary>绑定层测试用的静默 git 替身（本文件所有用例均不触达流水线）。</summary>
    private sealed class NoopGit : IGitClient
    {
        public bool IsValid(string path) => false;
        public void Clone(string sourceUrl, string workDir) { }
        public void Fetch(string workDir) { }
        public bool RefExists(string workDir, string refName) => false;
        public void Checkout(string workDir, string refName, bool force) { }
        public string HeadCommit(string workDir) => "0000000";
        public string? TipOf(string workDir, string refName) => null;
        public void CreateWorktree(string workDir, string name, string path, string commitSha) { } // 接口演进机械补齐（T1）
        public void RemoveWorktree(string workDir, string name) { }
    }

    private sealed class NoopRunner : IProcessRunner
    {
        public int Run(string fileName, string arguments, string workingDir, Action<string>? onOutput = null) => 0;
    }
}
