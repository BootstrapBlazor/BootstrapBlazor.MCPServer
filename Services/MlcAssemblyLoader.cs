// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using System.Reflection;
using System.Runtime.InteropServices;

namespace BootstrapBlazor.McpServer.Services;

/// <summary>已加载目标与其所属 MLC 上下文。用完必须 Dispose：MLC 的文件映射若滞留，
/// 会锁住目标 DLL 使下一次提取的 build 复制步骤 MSB3027 失败（v10.0.0 生产事故根因）。</summary>
public sealed record LoadedTarget(Assembly Assembly, MetadataLoadContext Context) : IDisposable
{
    public void Dispose() => Context.Dispose();
}

/// <summary>
/// MetadataLoadContext 加载器：以元数据专用 ALC 从目标目录加载 BootstrapBlazor.dll，
/// 与主程序进程内加载的 BootstrapBlazor 包版本完全隔离（多版本钉住改造坑①的根治）。
/// </summary>
public static class MlcAssemblyLoader
{
    /// <summary>加载目录下的 BootstrapBlazor.dll（三部分 resolver：目标目录 + AspNetCore.App 共享框架 + NETCore 运行时目录）。</summary>
    public static LoadedTarget? LoadBootstrapBlazor(string? dllDirectory)
    {
        var dll = dllDirectory is null ? null : Path.Combine(dllDirectory, "BootstrapBlazor.dll");
        if (dll is null || !File.Exists(dll)) return null;

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // brief 笔误修正：原代码块用索引器赋值（后者会覆盖前者，与注释「后加入者不覆盖」相反），
        // 改用 TryAdd 落实先到先得——目标目录依赖优先于框架同名 DLL，避免版本口径被框架副本污染
        void AddDir(string dir)
        {
            if (Directory.Exists(dir))
                foreach (var p in Directory.GetFiles(dir, "*.dll"))
                    paths.TryAdd(Path.GetFileName(p), p);
        }

        AddDir(dllDirectory);                                    // ① 目标目录（含其 NuGet 依赖）
        var coreDir = RuntimeEnvironment.GetRuntimeDirectory();   // ③ NETCore 运行时目录
        var sharedRoot = Path.GetFullPath(Path.Combine(coreDir, "..", ".."));   // …/shared/
        var aspNetDir = Path.Combine(sharedRoot, "Microsoft.AspNetCore.App");   // ② AspNetCore.App（IComponent/ParameterAttribute 所在）
        if (Directory.Exists(aspNetDir))
        {
            // brief 注记：版本目录必须按 Version 语义取最大——字典序会把 10.0.10 排在 10.0.9 之前
            var latest = Directory.GetDirectories(aspNetDir)
                .OrderByDescending(v => Version.TryParse(Path.GetFileName(v), out var ver) ? ver : new Version(0, 0))
                .First();
            AddDir(latest);
        }
        AddDir(coreDir);

        var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths.Values.Distinct()));
        return new LoadedTarget(mlc.LoadFromAssemblyPath(dll), mlc);
    }
}
