// BootstrapBlazor.McpServer.Test/QueryEnhancementTests.cs
// 查询体验增强（第二批⑥）：① GetComponentDocs 可选 Section 分段返回；② not-found 提示附跨槽存在性信息。
// 测试入口设计（plan Step 1 注记）：McpService 构造占位不可行（五个真实依赖）——Section 组装与跨槽文案
// 抽为 internal static 纯函数直击（ComposeDocument/EnrichNotFound，经 InternalsVisibleTo）；
// 管线与绑定层用例仿 McpToolBindingTests 装配真实 McpService（写 data/config.json，AppSettingsFile 集合串行）。
using System.Text.Json;
using BootstrapBlazor.McpServer.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

/// <summary>纯函数直击用例：不构造 McpService、不落盘配置。</summary>
public class QueryEnhancementTests
{
    private static string Tmp() => Path.Combine(Path.GetTempPath(), "qe-" + Guid.NewGuid().ToString("N"));

    private static string MakeSlotWith(string outputDir, string slot, string[] components)
    {
        var d = Path.Combine(outputDir, slot);
        Directory.CreateDirectory(Path.Combine(d, "API"));
        File.WriteAllText(Path.Combine(d, "manifest.json"), "{}");   // ListSlots 口径：一级目录含 manifest.json 即槽
        foreach (var c in components) File.WriteAllText(Path.Combine(d, "API", $"{c}.md"), $"# {c}");
        return d;
    }

    // ---- ① Section 分段：ComposeDocument 纯函数 ----

    [Fact] // 兼容红线：不传=全量，且全量格式与既有返回逐字一致
    public void Compose_Section_Null_ReturnsFullDocument_Verbally()
    {
        var full = McpService.ComposeDocument("Table", "api-body", "samples-body", null);
        Assert.Equal("# Component: Table\n\n## API\napi-body\n\n## Samples\nsamples-body", full);
        Assert.Equal(full, McpService.ComposeDocument("Table", "api-body", "samples-body", "  ")); // 空白=省略
    }

    [Theory]
    [InlineData("api", "## API", "## Samples")]
    [InlineData("samples", "## Samples", "## API")]
    [InlineData("API", "## API", "## Samples")]        // 大小写不敏感
    [InlineData(" Samples ", "## Samples", "## API")]  // trim 后归一
    public void Compose_Section_Split_ReturnsOnlyChosenSection(string section, string kept, string absent)
    {
        var r = McpService.ComposeDocument("Table", "api-body", "samples-body", section);
        Assert.Contains(kept, r);
        Assert.DoesNotContain(absent, r);
        Assert.StartsWith("# Component: Table", r);
    }

    [Fact] // 非法值不抛错，返回用法提示
    public void Compose_Section_Invalid_HintsWithoutThrow()
    {
        var r = McpService.ComposeDocument("Table", "api-body", "samples-body", "both");
        Assert.Contains("Invalid section 'both'", r);
        Assert.Contains("'api'", r);
        Assert.Contains("'samples'", r);
    }

    // ---- ② 跨槽存在性提示：EnrichNotFound 纯函数 ----

    [Fact]
    public void EnrichNotFound_HintsCrossSlotExistence_SortedOrdinal()
    {
        var o = Tmp();
        MakeSlotWith(o, "v1.0.0", Array.Empty<string>());
        MakeSlotWith(o, "v1.1.0", new[] { "RegexFilter" });
        MakeSlotWith(o, "v1.2.0", new[] { "RegexFilter" });
        var r = McpService.EnrichNotFound("RegexFilter", o, "v1.0.0");
        Assert.Contains("not found in 'v1.0.0'", r);
        Assert.Contains("It exists in: v1.1.0, v1.2.0", r);   // 槽名按字母序
    }

    [Fact]
    public void EnrichNotFound_NoSlotContains_HintsNone()
    {
        var o = Tmp();
        MakeSlotWith(o, "v1.0.0", new[] { "Table" });
        var r = McpService.EnrichNotFound("NoSuch", o, "v1.0.0");
        Assert.Contains("It does not exist in any extracted version.", r);
    }

    [Fact] // 跨槽 fuzzy 与主路径同规则：文件名 OrdinalIgnoreCase
    public void EnrichNotFound_CrossSlotMatch_IsOrdinalIgnoreCase()
    {
        var o = Tmp();
        MakeSlotWith(o, "v1.0.0", Array.Empty<string>());
        MakeSlotWith(o, "v1.1.0", new[] { "regexfilter" });   // 文件名小写
        var r = McpService.EnrichNotFound("RegexFilter", o, "v1.0.0");
        Assert.Contains("It exists in: v1.1.0", r);
    }

    [Fact] // Samples 子目录同样计入存在性；缺 API/Samples 子目录的槽静默跳过不抛
    public void EnrichNotFound_SamplesDirCounts_AndPartialSlotsSkipped()
    {
        var o = Tmp();
        MakeSlotWith(o, "v1.0.0", Array.Empty<string>());
        var samplesOnly = Path.Combine(o, "v1.1.0", "Samples");   // 仅 Samples 命中（无 API 子目录）
        Directory.CreateDirectory(samplesOnly);
        File.WriteAllText(Path.Combine(samplesOnly, "Table.md"), "# Table");
        File.WriteAllText(Path.Combine(o, "v1.1.0", "manifest.json"), "{}");
        Directory.CreateDirectory(Path.Combine(o, "v1.2.0"));     // 有 manifest 但无 API/Samples 子目录 → 静默跳过不抛
        File.WriteAllText(Path.Combine(o, "v1.2.0", "manifest.json"), "{}");

        var r = McpService.EnrichNotFound("Table", o, "v1.0.0");
        Assert.Contains("It exists in: v1.1.0", r);
    }
}

/// <summary>管线级/绑定层用例：仿 McpToolBindingTests 装配真实 McpService（经 data/config.json 落盘，须串行）。</summary>
[Collection("AppSettingsFile")] // 共享 data/config.json 落盘路径，与其他文件写测试串行
public class QueryEnhancementPipelineTests
{
    private static string Tmp() => Path.Combine(Path.GetTempPath(), "qe-" + Guid.NewGuid().ToString("N"));

    private static string MakeSlotWith(string outputDir, string slot, string[] components)
    {
        var d = Path.Combine(outputDir, slot);
        Directory.CreateDirectory(Path.Combine(d, "API"));
        File.WriteAllText(Path.Combine(d, "manifest.json"), "{}");   // ListSlots 口径：一级目录含 manifest.json 即槽
        foreach (var c in components) File.WriteAllText(Path.Combine(d, "API", $"{c}.md"), $"# {c}");
        return d;
    }

    private static (McpService mcp, AppSettingsManager cfg) Make(AppSettingsModel st)
    {
        var cfg = new AppSettingsManager();
        cfg.SaveSettings(st); // McpService 经 cfg.LoadSettings() 读回（与生产 DI 工厂一致的读取链）
        var ext = new ExtractionService(new NoopGit(), new NoopRunner(),
            (b, o) => { }, () => cfg.LoadSettings(), NullLogger<ExtractionService>.Instance);
        var mcp = new McpService(
            new DocsExtractorService(NullLogger<DocsExtractorService>.Instance),
            new AiIntegrationService(new HttpClient(), cfg, NullLogger<AiIntegrationService>.Instance),
            NullLogger<McpService>.Instance, cfg, ext);
        return (mcp, cfg);
    }

    // ---- Section 经 GetComponentDocs 管线 ----

    [Fact] // 兼容红线：不传 Section = 既有全量返回逐字不变；显式 null 等价
    public void GetComponentDocs_Section_Omitted_Or_Null_ReturnsFullDocument_Verbally()
    {
        var o = Tmp(); MakeSlotWith(o, "v10.8.1", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var omitted = mcp.GetComponentDocs(new() { ComponentName = "Table" });
        var explicitNull = mcp.GetComponentDocs(new() { ComponentName = "Table", Section = null });
        var expected = "# Component: Table\n\n## API\n# Table\n\n## Samples\nNo sample code available.";
        Assert.Equal(expected, omitted);   // 与既有全量格式逐字一致
        Assert.Equal(omitted, explicitNull);
    }

    [Fact] // 分段经管线生效（钉住槽命中，notice=null 前缀）
    public void GetComponentDocs_Section_Api_ReturnsOnlyApiPart()
    {
        var o = Tmp(); MakeSlotWith(o, "v10.8.1", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var r = mcp.GetComponentDocs(new() { ComponentName = "Table", Section = "api" });
        Assert.StartsWith("# Component: Table", r);
        Assert.Contains("## API", r);
        Assert.DoesNotContain("## Samples", r);
    }

    [Fact] // 非法分段经管线返回用法提示，不抛错
    public void GetComponentDocs_Section_Invalid_HintsWithoutThrow()
    {
        var o = Tmp(); MakeSlotWith(o, "v10.8.1", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var r = mcp.GetComponentDocs(new() { ComponentName = "Table", Section = "both" });
        Assert.Contains("Invalid section 'both'", r);
        Assert.Contains("'api'", r);
        Assert.Contains("'samples'", r);
    }

    // ---- not-found 跨槽提示经管线（GetComponentDocs/AskComponentExpert 共享 LoadComponentDocs，均流经）----

    [Fact] // 组件存在于其他槽 → 提示槽名清单（按字母序）
    public void NotFound_HintsCrossSlotExistence()
    {
        var o = Tmp();
        MakeSlotWith(o, "v1.0.0", Array.Empty<string>());
        MakeSlotWith(o, "v1.1.0", new[] { "RegexFilter" });
        MakeSlotWith(o, "v1.2.0", new[] { "RegexFilter" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v1.0.0", OutputDir = o });

        var r = mcp.GetComponentDocs(new() { ComponentName = "RegexFilter", Version = "v1.0.0" });
        Assert.Contains("not found", r);
        Assert.Contains("It exists in: v1.1.0, v1.2.0", r);   // 槽名按字母序
    }

    [Fact] // 版本有效但任何槽都没有该组件 → 明确「不存在于任何已提取版本」
    public void NotFound_NoSlotContains_HintsNone()
    {
        var o = Tmp(); MakeSlotWith(o, "v1.0.0", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v1.0.0", OutputDir = o });

        var r = mcp.GetComponentDocs(new() { ComponentName = "NoSuch", Version = "v1.0.0" });
        Assert.Contains("It does not exist in any extracted version.", r);
    }

    [Fact] // 遗产模式（无槽可扫）→ 原样文案，逐字断言（依赖外层显式「无槽→原样」守卫）
    public void NotFound_LegacyMode_KeepsOriginalWording()
    {
        var o = Tmp(); Directory.CreateDirectory(Path.Combine(o, "API"));     // 遗产根产物，无槽
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "", OutputDir = o });

        var r = mcp.GetComponentDocs(new() { ComponentName = "NoSuch" });
        Assert.Equal("Component 'NoSuch' not found in documentation.", r);     // 原样，零附加
    }

    // ---- 绑定层（wire 兼容锁定，仿 McpToolBindingTests 装配）----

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

    [Fact] // DTO 新增可空属性不破坏既有绑定：args 只含 componentName 调用成功并返回全量
    public async Task GetComponentDocs_DtoNewProperty_BindingStillWorks()
    {
        var o = Tmp(); MakeSlotWith(o, "v10.8.1", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var f = CreateBoundFunction(mcp.GetComponentDocs);
        var text = await InvokeTextAsync(f, new Dictionary<string, object?>
        {
            ["args"] = JsonSerializer.SerializeToElement(new { componentName = "Table" }),
        });
        Assert.Contains("## API", text);
        Assert.Contains("## Samples", text);
    }

    [Fact] // section 经 wire 层绑定（camelCase → Section）生效，只返回所选分段
    public async Task GetComponentDocs_Section_WireBinding_Applies()
    {
        var o = Tmp(); MakeSlotWith(o, "v10.8.1", new[] { "Table" });
        var (mcp, _) = Make(new AppSettingsModel { PinRef = "v10.8.1", OutputDir = o });

        var f = CreateBoundFunction(mcp.GetComponentDocs);
        var text = await InvokeTextAsync(f, new Dictionary<string, object?>
        {
            ["args"] = JsonSerializer.SerializeToElement(new { componentName = "Table", section = "api" }),
        });
        Assert.Contains("## API", text);
        Assert.DoesNotContain("## Samples", text);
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
