// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using Microsoft.AspNetCore.Components;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BootstrapBlazor.McpServer.Services;

public class DocsExtractorService
{
    // 经 assembly 所在上下文按全名解析的两个框架类型（MLC 下 Type 实例不与进程内 typeof 互通）
    private const string IComponentFullName = "Microsoft.AspNetCore.Components.IComponent";
    private const string ParameterAttributeFullName = "Microsoft.AspNetCore.Components.ParameterAttribute";

    private readonly ILogger<DocsExtractorService> _logger;
    private Dictionary<string, string> _localizerDict = new();

    public DocsExtractorService(ILogger<DocsExtractorService> logger)
    {
        _logger = logger;
    }

    public void Extract(string basePath, string outputDir)
    {
        _logger.LogInformation("BootstrapBlazor RAG Extractor started for basePath: {BasePath}", basePath);

        string docsJsonPath = Path.Combine(basePath, "src/BootstrapBlazor.Server/docs.json");
        string xmlPath = Path.Combine(basePath, "src/BootstrapBlazor/BootstrapBlazor.xml");
        string samplesPath = Path.Combine(basePath, "src/BootstrapBlazor.Server/Components/Samples");
        string localePath = Path.Combine(basePath, "src/BootstrapBlazor.Server/Locales/zh-CN.json");
        string? dllPath = Path.Combine(basePath, "src/BootstrapBlazor/bin/Release/net10.0/BootstrapBlazor.dll");

        if (!File.Exists(dllPath))
        {
            dllPath = Directory.GetFiles(Path.Combine(basePath, "src/BootstrapBlazor/bin"), "BootstrapBlazor.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (dllPath == null)
            {
                _logger.LogWarning("BootstrapBlazor.dll not found. The project must be built first before extraction.");
                return;
            }
        }

        Directory.CreateDirectory(Path.Combine(outputDir, "API"));
        Directory.CreateDirectory(Path.Combine(outputDir, "Samples"));

        // 0. Load Localization Dictionary
        _logger.LogInformation("Loading Localization Dictionary...");
        _localizerDict.Clear();
        if (File.Exists(localePath))
        {
            var localeJson = File.ReadAllText(localePath);
            var localeDoc = JsonDocument.Parse(localeJson);
            foreach (var classNode in localeDoc.RootElement.EnumerateObject())
            {
                var className = classNode.Name.Split('.').Last();
                foreach (var keyNode in classNode.Value.EnumerateObject())
                {
                    var dictKey = $"{className}:{keyNode.Name}";
                    _localizerDict[dictKey] = keyNode.Value.GetString() ?? "";
                }
            }
        }

        // 1. Process XML for API
        _logger.LogInformation("Processing API...");
        var summaryDict = new Dictionary<string, string>();
        if (File.Exists(xmlPath))
        {
            try
            {
                var xmlDoc = XDocument.Load(xmlPath);
                var members = xmlDoc.Descendants("member")
                    .Select(x => new
                    {
                        Name = x.Attribute("name")?.Value ?? "",
                        Summary = x.Element("summary")?.Value.Trim() ?? ""
                    })
                    .Where(x => x.Name.StartsWith("P:BootstrapBlazor.Components."));

                foreach (var m in members)
                {
                    var parts = m.Name.Substring("P:".Length).Split('.');
                    if (parts.Length >= 2)
                    {
                        var propName = parts[parts.Length - 1];
                        var typeName = string.Join(".", parts.Take(parts.Length - 1).Skip(2));
                        var key = $"{typeName}.{propName}";
                        if (!summaryDict.ContainsKey(key))
                        {
                            summaryDict[key] = Regex.Replace(m.Summary.Replace("\n", " "), @"\s+", " ").Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load XML documentation.");
            }
        }

        // Use Reflection to get components
        try
        {
            // 反射源 MLC 优先：按目标目录经 MetadataLoadContext 加载 BootstrapBlazor.dll，
            // 令查询口径跟随被提取版本而非主程序包版本（多版本钉住坑①根治）；
            // 目标 DLL 缺失时回退现状（进程内已加载程序集 → LoadFrom），旧场景零回归
            var targetDir = Path.GetDirectoryName(dllPath);
            // 热修 #2：MLC 上下文必须随提取段结束释放（using 范围 = 本 try 块）——不 Dispose 的文件映射
            // 会锁住目标 DLL，下一次提取的 build 复制被 MSB3027 锁死；所有 Type 访问均在下方 API 段内完成，
            // Dispose 前无逃逸引用（Samples 段只读文件，不触反射类型）
            using var mlcScope = MlcAssemblyLoader.LoadBootstrapBlazor(targetDir);
            // 三级回退均落空时抛出，由下方既有 catch 记日志后继续 Samples 段——
            // 与旧码 LoadFrom 抛异常被 catch 的控制流一致（实际不可达：dllPath 存在性已前置校验）
            var assembly = mlcScope?.Assembly
                           ?? AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BootstrapBlazor")
                           ?? (dllPath != null && File.Exists(dllPath) ? Assembly.LoadFrom(dllPath) : null)
                           ?? throw new InvalidOperationException($"Failed to load BootstrapBlazor assembly from {targetDir}.");

            var allTypes = assembly.GetTypes();

            // IComponent 经 assembly 所在上下文按全名解析：MLC 下定义于框架 Microsoft.AspNetCore.Components.dll，
            // 由组件类型的接口链反查（引用程序集已随锚点解析进同一 MLC，不能在 BootstrapBlazor.dll 自身找）；
            // in-proc 分支反查结果即 typeof(IComponent)（运行时 Type 实例规范化唯一），保持原语义
            var iComponent = ResolveContextType(allTypes, assembly, IComponentFullName, typeof(IComponent));

            var componentTypes = allTypes
                .Where(t => t.IsPublic && !t.IsAbstract && iComponent.IsAssignableFrom(t));

            foreach (var type in componentTypes)
            {
                // MLC 不支持实例化 Attribute，统一走 CustomAttributeData 按全名比对；
                // in-proc 下 AttributeType 即 typeof(ParameterAttribute)，行为等价
                var parameters = type.GetProperties()
                    .Where(p => p.GetCustomAttributesData().Any(d => d.AttributeType.FullName == ParameterAttributeFullName))
                    .ToList();

                if (parameters.Any())
                {
                    var typeName = type.Name;
                    if (type.IsGenericType)
                    {
                        typeName = typeName.Split('`')[0];
                    }

                    var mdPath = Path.Combine(outputDir, "API", $"{typeName}.md");
                    using var writer = new StreamWriter(mdPath);
                    writer.WriteLine($"# 组件 API: {typeName}");
                    writer.WriteLine();
                    writer.WriteLine($"| 参数名 | 类型 | 说明 |");
                    writer.WriteLine($"| --- | --- | --- |");

                    foreach (var p in parameters)
                    {
                        var propType = p.PropertyType.Name;
                        if (p.PropertyType.IsGenericType)
                        {
                            propType = p.PropertyType.Name.Split('`')[0] + "<T>";
                        }
                        var key = $"{type.Name}.{p.Name}";
                        if (type.IsGenericType)
                        {
                            key = $"{type.Name.Split('`')[0]}`{type.GetGenericArguments().Length}.{p.Name}";
                        }

                        var summary = summaryDict.ContainsKey(key) ? summaryDict[key] : "-";
                        summary = Regex.Replace(summary, "<.*?>", "");
                        writer.WriteLine($"| {p.Name} | `{propType}` | {summary} |");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load assembly or extract parameters.");
        }

        // 2. Process docs.json for Samples
        _logger.LogInformation("Processing Samples...");
        if (File.Exists(docsJsonPath))
        {
            var docsJson = File.ReadAllText(docsJsonPath);
            var docsDoc = JsonDocument.Parse(docsJson);
            var srcObj = docsDoc.RootElement.GetProperty("src");

            foreach (var prop in srcObj.EnumerateObject())
            {
                var folderKey = prop.Name;
                var folderVal = prop.Value.GetString();
                if (string.IsNullOrEmpty(folderVal)) continue;

                var relPath = string.Join(Path.DirectorySeparatorChar.ToString(), folderVal.Split('\\', '/'));
                var razorPath = Path.Combine(samplesPath, relPath + ".razor");
                var csPath = Path.Combine(samplesPath, relPath + ".razor.cs");

                if (!File.Exists(razorPath)) continue;

                // 用 folderVal 的最后一段类名推断组件名（Buttons→Button, Ajaxs→Ajax）
                var sampleClassName = folderVal!.Contains('/') ? folderVal.Split('/').Last() : folderVal;
                // 去掉末尾的 's'（示例类通常以 s 结尾），与 API 文件名一致
                var componentKey = sampleClassName.EndsWith('s') && sampleClassName.Length > 2 ? sampleClassName[..^1] : sampleClassName;
                var mdPath = Path.Combine(outputDir, "Samples", $"{componentKey}.md");
                // docs.json 条目可含分隔符（如 Charts\Bar），componentKey 会带出嵌套相对路径；
                // 上游此处从未创建子目录，旧版被 Invoke 的整体 catch 静默吞掉——槽流水线会如实记 failed，故写前必须建目录
                var mdDir = Path.GetDirectoryName(mdPath);
                if (!string.IsNullOrEmpty(mdDir)) Directory.CreateDirectory(mdDir);
                using var writer = new StreamWriter(mdPath);
                writer.WriteLine($"# {folderKey} 示例 (Samples)");
                writer.WriteLine();

                var razorContent = File.ReadAllText(razorPath);
                var className = Path.GetFileNameWithoutExtension(razorPath);
                razorContent = CleanLocalization(razorContent, className);
                razorContent = CleanAttributeTable(razorContent, outputDir);

                razorContent = Regex.Replace(razorContent, @"@inject IStringLocalizer.*?$|@inject IOptions.*?$", "", RegexOptions.Multiline);
                razorContent = Regex.Replace(razorContent, @"@\(\(MarkupString\)(.*?)\)", "$1");
                razorContent = Regex.Replace(razorContent, @"\n\s*\n", "\n\n");

                writer.WriteLine($"## 示例: {Path.GetFileName(razorPath)}");
                writer.WriteLine("```html");
                writer.WriteLine(razorContent.Trim());
                writer.WriteLine("```");
                writer.WriteLine();

                if (File.Exists(csPath))
                {
                    var csContent = File.ReadAllText(csPath);
                    csContent = CleanLocalization(csContent, className);

                    writer.WriteLine($"## 后台代码: {Path.GetFileName(csPath)}");
                    writer.WriteLine("```csharp");
                    writer.WriteLine(csContent.Trim());
                    writer.WriteLine("```");
                    writer.WriteLine();
                }
            }
        }
        else
        {
            _logger.LogWarning("docs.json not found.");
        }

        _logger.LogInformation("Done! RAG Datasets created in {OutputDir}.", outputDir);
    }

    /// <summary>
    /// 经 assembly 所在上下文按全名解析框架类型：先查 assembly 自身，再经组件类型的接口链反查
    /// （GetInterfaces 已含基类链上实现的全部接口）。MLC 与 in-proc 两上下文统一走全名查找；
    /// in-proc 下解析结果即 typeof(...)（运行时 Type 实例规范化唯一），保持原语义；
    /// 均未命中时回退 runtimeFallback，与旧码「无匹配 → 零组件产出」行为一致。
    /// </summary>
    private static Type ResolveContextType(Type[] allTypes, Assembly assembly, string fullTypeName, Type runtimeFallback)
        => assembly.GetType(fullTypeName, throwOnError: false)
           ?? allTypes.SelectMany(t => t.GetInterfaces()).FirstOrDefault(i => i.FullName == fullTypeName)
           ?? runtimeFallback;

    private string CleanLocalization(string content, string className)
    {
        var replaced = Regex.Replace(content, @"@?Localizer\[""(.*?)""\](\.Value)?", match =>
        {
            var key = match.Groups[1].Value;
            var dictKey = $"{className}:{key}";
            if (_localizerDict.TryGetValue(dictKey, out var value))
            {
                return value.Replace("\"", "'");
            }
            return match.Value;
        });

        replaced = Regex.Replace(replaced, @"@?LocalizerFoo\[nameof\(context\.(.*?)\)\]\.Value", "context.$1");

        return replaced;
    }

    private string CleanAttributeTable(string content, string outputDir)
    {
        var replaced = Regex.Replace(content, @"<AttributeTable[\s\S]*?Type=""@?typeof\((.*?)(?:<.*?>)?\)""[\s\S]*?(?:/>|></AttributeTable>)", match =>
        {
            var componentName = match.Groups[1].Value;
            var apiPath = Path.Combine(outputDir, "API", $"{componentName}.md");
            if (File.Exists(apiPath))
            {
                var apiContent = File.ReadAllText(apiPath);
                return apiContent.Trim();
            }
            return match.Value;
        });

        return replaced;
    }
}
