// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BootstrapBlazor.McpServer.Services;

/// <summary>槽状态字面量（台账折入项：新增代码不得出现裸状态字面量）。</summary>
internal static class SlotStatus
{
    public const string Extracting = "extracting";
    public const string Ready = "ready";
    public const string Failed = "failed";
}

public sealed record ExtractionResult(bool Started, bool Skipped, string SlotName, string Message);

public sealed record SlotSummary(string SlotName, string Ref, string? Commit, string? BootstrapBlazorVersion,
    DateTimeOffset ExtractedAt, string Status, bool IsPinned);

/// <summary>版本槽提取流水线（fetch/checkout/build/staging 原子替换/manifest/互斥）。单例，DI 注册于 T7。</summary>
public sealed class ExtractionService
{
    private const string BuildArguments = "build src/BootstrapBlazor/BootstrapBlazor.csproj -c Release -f net10.0 /p:LangVersion=preview /p:RunTargetFramework=bypass";

    private readonly IGitClient _git;
    private readonly IProcessRunner _runner;
    private readonly Action<string, string> _extract;
    private readonly Func<AppSettingsModel> _settings;
    private readonly ILogger<ExtractionService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ExtractionService(IGitClient git, IProcessRunner runner, Action<string, string> extract,
        Func<AppSettingsModel> settings, ILogger<ExtractionService> logger)
    {
        _git = git;
        _runner = runner;
        _extract = extract;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>互斥内跑完整提取流水线；槽 ready 且内容未变时跳过（nightly 幂等）。</summary>
    public async Task<ExtractionResult> RunAsync(string refOrVersion, bool force)
    {
        var slot = VersionSlot.SlotName(refOrVersion);
        // 台账折入项：槽名 path-safety 守卫——路径穿越/分隔符形槽名直接返回错误，不抛异常、不碰文件系统
        if (IsUnsafeSlotName(slot))
            return new ExtractionResult(false, false, slot, $"Invalid slot name '{slot}'.");

        if (!await _lock.WaitAsync(0))
            return new ExtractionResult(false, false, slot, "Extraction already in progress.");

        try
        {
            // 注记③：流水线主体放 Task.Run——互斥持有期间不阻塞调用方线程，并发测试（剧本E）真实成立
            return await Task.Run(() => RunPipeline(slot, force));
        }
        finally
        {
            _lock.Release();
        }
    }

    private ExtractionResult RunPipeline(string slot, bool force)
    {
        var st = _settings();
        var gitRef = VersionSlot.ToGitRef(slot);
        var isVersionLike = slot.StartsWith('v') && slot.Length > 1 && char.IsDigit(slot[1]);
        var existing = TryLoadManifest(st.OutputDir, slot);

        if (!force && existing is { Status: SlotStatus.Ready } && Directory.Exists(Path.Combine(st.OutputDir, slot, "API")))
        {
            if (isVersionLike)
            {
                return new ExtractionResult(false, true, slot, $"Slot '{slot}' ready (tag immutable).");
            }
            // 分支：fetch 后取远端分支 tip 与 manifest commit 比对（注记①：checkout 前的 HEAD 不代表目标 ref）
            _git.Fetch(st.LocalPath);
            var tip = _git.TipOf(st.LocalPath, gitRef);
            if (tip is not null && tip == existing.Commit)
            {
                return new ExtractionResult(false, true, slot, $"Slot '{slot}' up to date.");
            }
        }

        // 走到这里 = 需要真正提取
        if (!_git.IsValid(st.LocalPath))
        {
            _git.Clone(st.RepositoryUrl, st.LocalPath);
        }
        if (!_git.RefExists(st.LocalPath, gitRef))
        {
            _git.Fetch(st.LocalPath);
            if (!_git.RefExists(st.LocalPath, gitRef))
            {
                return new ExtractionResult(false, false, slot, $"Ref '{gitRef}' not found after fetch.");
            }
        }
        _git.Checkout(st.LocalPath, gitRef, force: true);
        var commit = _git.HeadCommit(st.LocalPath); // Clone 之后必有 HEAD，unborn 不可达
        var staging = Path.Combine(st.OutputDir, $".staging-{slot}");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        VersionSlot.SaveManifest(st.OutputDir, slot,
            (existing ?? new SlotManifest(gitRef, commit, null, DateTimeOffset.UtcNow, SlotStatus.Extracting))
            with { Status = SlotStatus.Extracting, Commit = commit });
        var exit = _runner.Run("dotnet", BuildArguments, st.LocalPath);
        if (exit != 0)
        {
            // 失败：槽目录旧产物不动（仅 manifest 改记 failed），staging 留待下轮清理
            VersionSlot.SaveManifest(st.OutputDir, slot,
                new SlotManifest(gitRef, commit, null, DateTimeOffset.UtcNow, SlotStatus.Failed, $"dotnet build exit {exit}"));
            return new ExtractionResult(false, false, slot, $"Extraction failed: dotnet build exit {exit}. Slot '{slot}' keeps previous artifacts.");
        }
        _extract(st.LocalPath, staging);
        var final = Path.Combine(st.OutputDir, slot);
        // 两步替换（删旧槽目录 + staging 改名）非单步原子：窗口内槽短暂缺失，由下轮重提自愈
        if (Directory.Exists(final)) Directory.Delete(final, true);
        Directory.Move(staging, final);
        VersionSlot.SaveManifest(st.OutputDir, slot,
            new SlotManifest(gitRef, commit, ReadBbVersion(st.LocalPath), DateTimeOffset.UtcNow, SlotStatus.Ready));
        _logger.LogInformation("Slot {Slot} extracted at commit {Commit}.", slot, commit);
        return new ExtractionResult(true, false, slot, $"Slot '{slot}' extracted (commit {commit}).");
    }

    /// <summary>【fire-and-forget】后台启动提取，立即返回提示串。对外 MCP/REST 一律经此进入，绝不 await RunAsync 挂住调用方。</summary>
    public string StartExtraction(string slot, bool force, string extraNote = "")
    {
        // Imp-2d（spec §6.2）：占用时新请求同步返回「提取已在进行中」，不再谎报 started（三渠道此前都拿启动文案）
        if (_lock.CurrentCount == 0)
            return $"Extraction already in progress for slot '{slot}'. Poll GetAvailableVersions for progress.";
        // T4 修复R2：fire-and-forget 不得吞故障——Clone/Fetch 网络失败、extract 抛出、目录替换/manifest IO 失败等
        // 若不捕获将成为 unobserved task exception（零日志零痕迹，首次 Clone 失败时槽连 manifest 都没有，列表不可见；
        // 夜间 cron 全经此进入）。捕获后记日志并尽力补写 failed manifest（写 manifest 再套 catch 防二次抛）
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await RunAsync(slot, force);
                // Imp-2c：not-found/invalid 等非 Started 拒绝结果此前被直接丢弃（零日志零 manifest）——调用方只拿到
                // 「Extraction started」而轮询永远等不到解释；这里记 Warning 作为唯一痕迹出口
                if (!result.Started)
                    _logger.LogWarning("Extraction not started for slot '{Slot}': {Message}", slot, result.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Extraction pipeline crashed for '{Slot}'.", slot);
                TryWriteFailedManifest(slot, ex);
            }
        });
        var message = $"Extraction started for slot '{slot}'. Poll GetAvailableVersions for progress.";
        return string.IsNullOrWhiteSpace(extraNote) ? message : $"{extraNote} {message}";
    }

    /// <summary>尽力补写 failed manifest（崩溃点未知故 Commit 为 null）；槽名非法/设置不可读/IO 失败时放弃，仅保留调用方日志。</summary>
    private void TryWriteFailedManifest(string slotInput, Exception ex)
    {
        try
        {
            var slot = VersionSlot.SlotName(slotInput);
            if (IsUnsafeSlotName(slot)) return;
            var st = _settings();
            VersionSlot.SaveManifest(st.OutputDir, slot,
                new SlotManifest(VersionSlot.ToGitRef(slot), null, null, DateTimeOffset.UtcNow, SlotStatus.Failed, ex.Message));
        }
        catch
        {
            // best-effort：失败仅意味着少写一份 manifest，不再抛出
        }
    }

    /// <summary>钉住并提取：先校验 ref（Imp-2b：空/路径形非法 → 返回错误文案，不写 PinRef、不落盘、不分发后台任务），
    /// 合法则保存 PinRef=槽名后启动提取（T6/T7 共享）。此前路径形 ref 先把垃圾 PinRef 写进 config 才被 RunAsync 拒绝，垃圾状态永久驻留。</summary>
    public string PinAndExtract(AppSettingsManager cfg, string refOrVersion)
    {
        var slot = VersionSlot.Normalize(refOrVersion);
        if (slot == null || IsUnsafeSlotName(slot))
            return $"Invalid ref '{refOrVersion}'. PinRef not saved.";
        var st = _settings();
        st.PinRef = slot;
        cfg.SaveSettings(st);
        return StartExtraction(slot, force: false);
    }

    /// <summary>删除槽目录；钉住槽拒绝删除（T8 用）。</summary>
    public string DeleteSlot(string slotName)
    {
        var slot = VersionSlot.SlotName(slotName);
        if (IsUnsafeSlotName(slot)) return $"Invalid slot name '{slot}'.";
        var st = _settings();
        if (slot == VersionSlot.Normalize(st.PinRef))
            return $"Slot '{slot}' is pinned and cannot be deleted. Unset PinRef first.";
        var dir = Path.Combine(st.OutputDir, slot);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        return $"Slot '{slot}' deleted.";
    }

    /// <summary>列出 OutputDir 下所有含 manifest.json 的一级目录为槽摘要。</summary>
    public List<SlotSummary> GetAvailableVersions()
    {
        var st = _settings();
        var pinned = VersionSlot.Normalize(st.PinRef);
        var list = new List<SlotSummary>();
        if (!Directory.Exists(st.OutputDir)) return list;
        foreach (var dir in Directory.EnumerateDirectories(st.OutputDir))
        {
            var name = Path.GetFileName(dir);
            var m = TryLoadManifest(st.OutputDir, name);
            if (m == null) continue; // 无 manifest / manifest 损坏 → 非槽目录（含 .staging-*），排除
            list.Add(new SlotSummary(name, m.Ref, m.Commit, m.BootstrapBlazorVersion, m.ExtractedAt, m.Status, name == pinned));
        }
        return list;
    }

    /// <summary>台账折入项：manifest 损坏（非法 JSON）按缺失（null）处理，走重新提取路径。</summary>
    private static SlotManifest? TryLoadManifest(string outputDir, string slotName)
    {
        try
        {
            return VersionSlot.LoadManifest(outputDir, slotName);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>拒绝路径穿越形槽名：纯点段（"."、".." 等）、含任意路径分隔符（"/"、"\"）或卷分隔符（":"）。
    /// T6 起对 McpService 共享（internal）：ResolveDocsRoot 命中检查复用同一守卫。
    /// T6 修复R1：补 VolumeSeparatorChar——盘符形（"c:"、"c:xxx"）被 Path.Combine 视为驱动器相对根直接原样返回，
    /// 可令文档根目录逃出 OutputDir 不变量。</summary>
    internal static bool IsUnsafeSlotName(string slot)
        => slot.Length == 0
           || slot.Trim('.').Length == 0
           || slot.Contains('/')
           || slot.Contains('\\')
           || slot.Contains(Path.VolumeSeparatorChar);

    /// <summary>注记②：读构建产物 DLL 的 FileVersion；文件缺失/读取失败返回 null。</summary>
    private static string? ReadBbVersion(string localPath)
    {
        try
        {
            var dll = Path.Combine(localPath, "src/BootstrapBlazor/bin/Release/net10.0/BootstrapBlazor.dll");
            return File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).FileVersion : null;
        }
        catch
        {
            return null;
        }
    }
}
