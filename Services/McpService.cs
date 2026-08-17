// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using ModelContextProtocol.Server;

namespace BootstrapBlazor.McpServer.Services;

[McpServerToolType]
public class McpService
{
    private readonly DocsExtractorService _extractor;
    private readonly AiIntegrationService _aiService;
    private readonly ILogger<McpService> _logger;
    private readonly AppSettingsManager _settingsManager;
    private readonly ExtractionService _extraction;

    public McpService(DocsExtractorService extractor, AiIntegrationService aiService, ILogger<McpService> logger, AppSettingsManager settingsManager, ExtractionService extraction)
    {
        _extractor = extractor;
        _aiService = aiService;
        _logger = logger;
        _settingsManager = settingsManager;
        _extraction = extraction;
    }

    public class GetComponentListArgs
    {
        /// <summary>可选的目标版本（如 10.8.1）；不传则解析钉住槽（PinRef）。</summary>
        public string? Version { get; set; }
    }

    /// <summary>
    /// 获取指定版本文档集中的组件清单。
    /// 建议传入当前项目实际引用的 BootstrapBlazor 版本（如 10.8.1）；不传时使用钉住槽（PinRef），遗产模式（未配置 PinRef）使用根目录产物。
    /// </summary>
    [McpServerTool]
    public string GetComponentList(GetComponentListArgs? args = null) // Imp-1：参数可空——AIFunctionFactory 不把可选参数标 required，旧客户端空参调用绑定为 null 而非抛 ArgumentException
    {
        var settings = _settingsManager.LoadSettings();
        var root = ResolveDocsRoot(settings, args?.Version, out var notice);
        if (root == null) return notice!;
        var apiPath = Path.Combine(root, "API");
        if (!Directory.Exists(apiPath)) return WithNotice(notice, "Documentation not found.");
        var files = Directory.GetFiles(apiPath, "*.md");
        var componentNames = files.Select(Path.GetFileNameWithoutExtension).ToArray();
        return WithNotice(notice, string.Join("\n", componentNames));
    }

    public class SearchComponentArgs
    {
        public string Keyword { get; set; } = string.Empty;

        /// <summary>可选的目标版本（如 10.8.1）；不传则解析钉住槽（PinRef）。</summary>
        public string? Version { get; set; }
    }

    /// <summary>
    /// 按关键字搜索指定版本文档集中的组件。
    /// 建议传入当前项目实际引用的 BootstrapBlazor 版本（如 10.8.1）；不传时使用钉住槽（PinRef），遗产模式（未配置 PinRef）使用根目录产物。
    /// </summary>
    [McpServerTool]
    public string SearchComponentKeyword(SearchComponentArgs args)
    {
        var settings = _settingsManager.LoadSettings();
        var root = ResolveDocsRoot(settings, args.Version, out var notice);
        if (root == null) return notice!;
        var apiPath = Path.Combine(root, "API");
        if (!Directory.Exists(apiPath)) return WithNotice(notice, "Documentation not found at " + apiPath);

        var files = Directory.GetFiles(apiPath, "*.md");
        var results = new System.Collections.Generic.List<string>();

        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            if (content.Contains(args.Keyword, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        if (results.Count == 0) return WithNotice(notice, $"No components found matching the keyword '{args.Keyword}'.");
        return WithNotice(notice, string.Join("\n", results));
    }

    public class GetComponentDocsArgs
    {
        public string ComponentName { get; set; } = string.Empty;

        /// <summary>可选的目标版本（如 10.8.1）；不传则解析钉住槽（PinRef）。</summary>
        public string? Version { get; set; }

        /// <summary>可选的分段（api / samples，大小写不敏感）：只返回该节（节标题与全量逐字一致）；不传或空白返回全量文档；其他值返回用法提示。</summary>
        public string? Section { get; set; }
    }

    /// <summary>
    /// 根据组件名直接返回指定版本的原始文档信息（API 参数表 + 代码示例），不经过 AI 处理。
    /// 建议传入当前项目实际引用的 BootstrapBlazor 版本（如 10.8.1）；不传时使用钉住槽（PinRef），遗产模式（未配置 PinRef）使用根目录产物。
    /// 可选 section 参数支持分段返回（'api' 仅 API 节 / 'samples' 仅示例节），适用于大文档避免截断。
    /// </summary>
    [McpServerTool]
    public string GetComponentDocs(GetComponentDocsArgs args)
    {
        var settings = _settingsManager.LoadSettings();
        var root = ResolveDocsRoot(settings, args.Version, out var notice);
        if (root == null) return notice!;
        var (apiContent, sampleContent, error) = LoadComponentDocs(root, args.ComponentName, settings.OutputDir);
        if (error != null) return WithNotice(notice, error);

        return WithNotice(notice, ComposeDocument(args.ComponentName, apiContent, sampleContent, args.Section));
    }

    public class AskComponentExpertArgs
    {
        public string ComponentName { get; set; } = string.Empty;
        public string Question { get; set; } = string.Empty;

        /// <summary>可选的目标版本（如 10.8.1）；不传则解析钉住槽（PinRef）。</summary>
        public string? Version { get; set; }
    }

    /// <summary>
    /// 向 BootstrapBlazor 专家 AI 提问指定版本的组件问题（基于该版本文档回答）。
    /// 建议传入当前项目实际引用的 BootstrapBlazor 版本（如 10.8.1）；不传时使用钉住槽（PinRef），遗产模式（未配置 PinRef）使用根目录产物。
    /// </summary>
    [McpServerTool]
    public async Task<string> AskComponentExpert(AskComponentExpertArgs args)
    {
        var settings = _settingsManager.LoadSettings();
        var root = ResolveDocsRoot(settings, args.Version, out var notice);
        if (root == null) return notice!;
        var (apiContent, sampleContent, error) = LoadComponentDocs(root, args.ComponentName, settings.OutputDir);
        if (error != null) return WithNotice(notice, error);

        // 如果 AI 未启用，直接返回原始文档
        if (!settings.AiEnabled)
        {
            _logger.LogInformation("AI is disabled. Returning raw documentation for '{Component}'.", args.ComponentName);
            return WithNotice(notice, $"# Component: {args.ComponentName}\n\n## API\n{apiContent}\n\n## Samples\n{sampleContent}");
        }

        var systemPrompt = $@"You are a senior BootstrapBlazor expert. The user is asking a question about the component '{args.ComponentName}'.
Here is the official API parameter documentation for this component:
=== API START ===
{apiContent}
=== API END ===

Here are the official code samples for this component:
=== SAMPLES START ===
{sampleContent}
=== SAMPLES END ===

Based strictly on the API and examples provided above (and your general Blazor server knowledge), please answer the user's question clearly and concisely.
If writing code, ensure you use the exact parameter names listed in the API table.";

        var answer = await _aiService.AskExpertAsync(systemPrompt, args.Question);
        return WithNotice(notice, answer);
    }

    /// <summary>
    /// 列出本地已提取的文档版本槽（槽名 | BootstrapBlazor 版本 | commit | 状态 | 是否钉住）；遗产模式时附注提示。
    /// </summary>
    [McpServerTool]
    public string GetAvailableVersions()
    {
        var slots = _extraction.GetAvailableVersions();
        var legacy = string.IsNullOrWhiteSpace(_settingsManager.LoadSettings().PinRef) ? "\n(legacy mode: no PinRef configured)" : "";
        if (slots.Count == 0) return "(no versions extracted yet)" + legacy;
        // 终审顺手项：未钉住槽不再产生尾部 " | " 悬挂分隔符；
        // extractedAt（本地时间，秒精度）入列——并行验收需要批次时间戳直接判据（异会话复验建议 + 首轮终审留档 Minor）
        return string.Join("\n", slots.Select(s =>
            $"{s.SlotName} | BB {s.BootstrapBlazorVersion ?? "?"} | {s.Commit ?? "?"} | {s.Status} | {s.ExtractedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}{(s.IsPinned ? " | [PINNED]" : "")}")) + legacy;
    }

    public class PinVersionArgs
    {
        /// <summary>要钉住的 ref 或版本号（如 10.8.1、v10.8.1、main）。</summary>
        public string Ref { get; set; } = "";
    }

    /// <summary>
    /// 【状态变更操作】钉住指定 BootstrapBlazor 版本（写入 PinRef）并触发后台提取，立即返回；进度请轮询 GetAvailableVersions。
    /// 建议传入当前项目实际引用的 BootstrapBlazor 版本（如 10.8.1）。
    /// </summary>
    [McpServerTool]
    public string PinVersion(PinVersionArgs args)
    {
        // Imp-2b：校验前置到 PinAndExtract 入口（空/非法 ref 返回错误文案且不落盘），MCP 侧不再以 SlotName 抛异常
        return _extraction.PinAndExtract(_settingsManager, args.Ref);
    }

    public class ExtractVersionArgs
    {
        /// <summary>要提取的 ref 或版本号（如 10.8.1、v10.8.1、main）。</summary>
        public string Ref { get; set; } = "";
    }

    /// <summary>
    /// 【状态变更操作】强制重新提取指定版本到独立槽（不改动 PinRef），立即返回、提取后台进行；进度请轮询 GetAvailableVersions。
    /// </summary>
    [McpServerTool]
    public string ExtractVersion(ExtractVersionArgs args)
        => _extraction.StartExtraction(VersionSlot.SlotName(args.Ref), force: true);

    /// <summary>
    /// 解析文档根目录（纯函数，可测）。规则（顺序即优先级）：
    /// ① version 非空 → 归一化 → 命中槽（目录存在）→ 返回槽路径；
    /// ② PinRef 空（遗产模式）→ 忽略 version，返回 OutputDir 根目录并附 legacy notice；
    /// ③ 未命中 → 返回 null，notice 附可用槽清单；
    /// ④ version 空 → PinRef 非空且其槽存在 → 返回槽；否则返回 OutputDir 根目录（兼容未提取场景，notice=null）。
    /// </summary>
    internal static string? ResolveDocsRoot(AppSettingsModel settings, string? version, out string? notice)
    {
        notice = null;
        var outputDir = settings.OutputDir;

        if (!string.IsNullOrWhiteSpace(version))
        {
            var slot = VersionSlot.Normalize(version);
            if (slot == null || ExtractionService.IsUnsafeSlotName(slot))
            {
                // 与 T4 同一守卫（台账折入项）：路径穿越形输入不当槽名用，按未命中处理
                notice = $"Invalid version '{version}'. Available slots: {ListSlots(outputDir)}.";
                return null;
            }
            if (Directory.Exists(Path.Combine(outputDir, slot)))
                return Path.Combine(outputDir, slot);

            if (string.IsNullOrWhiteSpace(settings.PinRef))
            {
                notice = "(legacy mode: no PinRef configured; version parameter ignored, using root artifacts)";
                return outputDir;
            }

            notice = $"Version '{version}' (slot '{slot}') not found. Available slots: {ListSlots(outputDir)}. Use ExtractVersion to extract it first.";
            return null;
        }

        var pinned = VersionSlot.Normalize(settings.PinRef);
        if (pinned != null && !ExtractionService.IsUnsafeSlotName(pinned) && Directory.Exists(Path.Combine(outputDir, pinned)))
            return Path.Combine(outputDir, pinned);

        // 兼容未提取场景（含钉住槽尚未提取完成）：回落到根目录产物
        return outputDir;
    }

    /// <summary>列出 OutputDir 下的候选槽目录名（Imp-3：目录内含 manifest.json 才算槽，与 GetAvailableVersions 口径统一；
    /// 迁移期遗产根产物 API/Samples 不再列为可用槽误导 LLM；仍排除 .staging-* 等点前缀临时目录）；无候选时返回 "(none)"。</summary>
    private static string ListSlots(string outputDir)
    {
        if (!Directory.Exists(outputDir)) return "(none)";
        var names = Directory.GetDirectories(outputDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n) && !n.StartsWith('.') && File.Exists(VersionSlot.ManifestPath(outputDir, n!)))
            .ToList();
        return names.Count > 0 ? string.Join(", ", names) : "(none)";
    }

    /// <summary>notice 非空时在返回文案前附一行前缀注记（遗产模式提示等），否则原样返回。</summary>
    private static string WithNotice(string? notice, string content)
        => string.IsNullOrWhiteSpace(notice) ? content : $"{notice}\n{content}";

    /// <summary>
    /// 通用方法：根据组件名加载 API 文档和示例代码。
    /// 返回 (apiContent, sampleContent, error)，error 不为 null 时表示找不到组件。
    /// outputDir 为 OutputDir 根：组件未命中且存在槽（含 manifest.json 的一级目录）时，
    /// error 附跨槽存在性信息（EnrichNotFound）；无槽（遗产根产物）则保持原样文案。
    /// </summary>
    private (string apiContent, string sampleContent, string? error) LoadComponentDocs(string root, string componentName, string outputDir)
    {
        var apiDir = Path.Combine(root, "API");
        var samplesDir = Path.Combine(root, "Samples");

        var apiFile = Path.Combine(apiDir, $"{componentName}.md");
        var sampleFile = Path.Combine(samplesDir, $"{componentName}.md");

        // 如果精确匹配失败，做大小写不敏感的 fuzzy 搜索（兼容 AjaxService 等服务类）
        if (!File.Exists(apiFile) && !File.Exists(sampleFile))
        {
            if (Directory.Exists(apiDir))
            {
                var fuzzyApi = Directory.GetFiles(apiDir, "*.md")
                    .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(componentName, StringComparison.OrdinalIgnoreCase));
                if (fuzzyApi != null) apiFile = fuzzyApi;
            }

            if (Directory.Exists(samplesDir))
            {
                var fuzzySample = Directory.GetFiles(samplesDir, "*.md")
                    .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(componentName, StringComparison.OrdinalIgnoreCase));
                if (fuzzySample != null) sampleFile = fuzzySample;
            }

            if (!File.Exists(apiFile) && !File.Exists(sampleFile))
            {
                // 显式守卫（审核折入①）：无槽可扫（遗产根产物）→ 原样文案，零附加；
                // 遗产用例 NotFound_LegacyMode 的 Assert.Equal 逐字断言依赖此分支，不得移除。
                var error = HasAnySlot(outputDir)
                    ? EnrichNotFound(componentName, outputDir, CurrentSlotOrRoot(root))
                    : $"Component '{componentName}' not found in documentation.";
                return (string.Empty, string.Empty, error);
            }
        }

        if (!Directory.Exists(apiDir))
        {
            return (string.Empty, string.Empty, "Documentation directory not found.");
        }

        var apiContent = File.Exists(apiFile) ? File.ReadAllText(apiFile) : "No API documentation available.";
        var sampleContent = File.Exists(sampleFile) ? File.ReadAllText(sampleFile) : "No sample code available.";
        return (apiContent, sampleContent, null);
    }

    /// <summary>
    /// 组装 GetComponentDocs 返回文案（纯函数，可测）。section null/空白 → 全量（与既有返回逐字一致）；
    /// "api"/"samples"（大小写不敏感）→ 仅该节（节标题与全量逐字一致）；其他值 → 用法提示（不抛错）。
    /// </summary>
    internal static string ComposeDocument(string name, string api, string samples, string? section)
    {
        var s = section?.Trim().ToLowerInvariant();
        return s switch
        {
            null or "" => $"# Component: {name}\n\n## API\n{api}\n\n## Samples\n{samples}",
            "api" => $"# Component: {name}\n\n## API\n{api}",
            "samples" => $"# Component: {name}\n\n## Samples\n{samples}",
            _ => $"Invalid section '{section}'. Use 'api' or 'samples', or omit for the full document."
        };
    }

    /// <summary>
    /// not-found 跨槽存在性提示（纯函数，可测；调用前提：OutputDir 下至少存在一个槽）。
    /// 遍历 outputDir 下含 manifest.json 的槽（与 ListSlots 同口径），检查 API/Samples 子目录中
    /// 文件名 OrdinalIgnoreCase 匹配 componentName 的文档（与主路径 fuzzy 同规则）；槽名按 Ordinal 字母序列出。
    /// </summary>
    internal static string EnrichNotFound(string componentName, string outputDir, string currentSlotOrRoot)
    {
        var hits = Directory.EnumerateDirectories(outputDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n) && !n.StartsWith('.'))
            .Where(n => File.Exists(VersionSlot.ManifestPath(outputDir, n!)))
            .Where(n => SlotContainsComponent(Path.Combine(outputDir, n!), componentName))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        return hits.Count > 0
            ? $"Component '{componentName}' not found in '{currentSlotOrRoot}'. It exists in: {string.Join(", ", hits)}."
            : $"Component '{componentName}' not found in '{currentSlotOrRoot}'. It does not exist in any extracted version.";
    }

    /// <summary>outputDir 下是否存在至少一个槽（含 manifest.json 的一级目录，与 ListSlots 同口径）；不存在目录时安全返回 false。</summary>
    private static bool HasAnySlot(string outputDir)
        => Directory.Exists(outputDir)
           && Directory.EnumerateDirectories(outputDir)
               .Select(Path.GetFileName)
               .Any(n => !string.IsNullOrEmpty(n) && !n.StartsWith('.') && File.Exists(VersionSlot.ManifestPath(outputDir, n!)));

    /// <summary>槽内是否存在指定组件的文档：扫描 API/Samples 子目录 *.md，文件名 OrdinalIgnoreCase 匹配；
    /// 子目录缺失的槽静默跳过（Directory.EnumerateFiles 对不存在目录会抛异常）。</summary>
    private static bool SlotContainsComponent(string slotDir, string componentName)
    {
        foreach (var sub in new[] { "API", "Samples" })
        {
            var dir = Path.Combine(slotDir, sub);
            if (!Directory.Exists(dir)) continue;
            if (Directory.EnumerateFiles(dir, "*.md").Any(f =>
                    Path.GetFileNameWithoutExtension(f).Equals(componentName, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    /// <summary>当前查询目标的人类可读标签：root 为槽（目录内含 manifest.json）时取槽名，否则（OutputDir 根产物）为 "root"。</summary>
    private static string CurrentSlotOrRoot(string root)
        => File.Exists(Path.Combine(root, "manifest.json")) ? Path.GetFileName(root) : "root";
}
