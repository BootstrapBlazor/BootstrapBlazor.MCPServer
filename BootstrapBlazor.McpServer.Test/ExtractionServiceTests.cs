// BootstrapBlazor.McpServer.Test/ExtractionServiceTests.cs
// 全部用 fake（FakeGit/FakeRunner）+ 真实临时目录，离线，不碰真 git/build/extractor。
using BootstrapBlazor.McpServer.Services;
using Microsoft.Extensions.Logging.Abstractions;

public class ExtractionServiceTests
{
    private static (ExtractionService svc, FakeGit git, FakeRunner runner) Make(AppSettingsModel settings)
    {
        var git = new FakeGit(); var runner = new FakeRunner(); var output = Path.Combine(Path.GetTempPath(), "ext-t-" + Guid.NewGuid().ToString("N"));
        settings.OutputDir = output;
        var svc = new ExtractionService(git, runner, (b, o) => Directory.CreateDirectory(Path.Combine(o, "API")),
            () => settings, NullLogger<ExtractionService>.Instance);
        return (svc, git, runner);
    }

    [Fact] // 剧本A：tag 且槽 ready 且非 force → 跳过，零 git 调用
    public async Task TagSlotReady_SkipsNightly()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        Directory.CreateDirectory(Path.Combine(s.OutputDir, "v10.8.1", "API"));
        VersionSlot.SaveManifest(s.OutputDir, "v10.8.1", new("v10.8.1", "abc1234", "10.8.1.0", DateTimeOffset.UtcNow, "ready"));
        var r = await svc.RunAsync("v10.8.1", force: false);
        Assert.True(r.Skipped); Assert.Equal(0, git.Calls.Count);  // brief 笔误修正：Calls 为调用名列表，计数用 .Count
    }

    [Fact] // 剧本B：branch 且 commit 未变 → 跳过（注记①：fetch 后经 TipOf 与 manifest commit 比对）
    public async Task BranchSameCommit_Skips_AfterFetchCompares()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        git.HeadCommitResult = "abc1234";
        git.TipOfResult = "abc1234";  // 注记①：跳过比对走 TipOf，fake 提供 TipOfResult
        Directory.CreateDirectory(Path.Combine(s.OutputDir, "main", "API"));
        VersionSlot.SaveManifest(s.OutputDir, "main", new("main", "abc1234", null, DateTimeOffset.UtcNow, "ready"));
        var r = await svc.RunAsync("main", force: false);
        Assert.True(r.Skipped); Assert.Contains("Fetch", string.Join(",", git.Calls));
    }

    [Fact] // 剧本C：force → 全流程 + staging 原子替换 + manifest ready
    public async Task Force_RunsPipeline_AndWritesReadyManifest()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        git.HeadCommitResult = "def5678"; runner.ExitCode = 0;
        var r = await svc.RunAsync("10.8.1", force: true);
        Assert.False(r.Skipped); Assert.Equal("v10.8.1", r.SlotName);
        Assert.True(File.Exists(VersionSlot.ManifestPath(s.OutputDir, "v10.8.1")));
        Assert.Equal("ready", VersionSlot.LoadManifest(s.OutputDir, "v10.8.1")!.Status);
        Assert.True(Directory.Exists(Path.Combine(s.OutputDir, "v10.8.1", "API"))); // staging 已替换为槽
        Assert.False(Directory.Exists(Path.Combine(s.OutputDir, ".staging-v10.8.1")));
    }

    [Fact] // 剧本D：build 失败 → 槽产物保留旧 manifest 不被 ready 覆盖，记 failed
    public async Task BuildFailure_KeepsOldSlot_MarksFailed()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        runner.ExitCode = 1; git.HeadCommitResult = "aaa0000";
        var r = await svc.RunAsync("main", force: true);
        Assert.Contains("failed", r.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("failed", VersionSlot.LoadManifest(s.OutputDir, "main")!.Status);
    }

    [Fact] // 剧本E：互斥——第二个并发请求立即返回"已在进行"
    public async Task Concurrent_SecondCallReturnsBusy()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        runner.Delay = TimeSpan.FromSeconds(2); git.HeadCommitResult = "x";
        var first = svc.RunAsync("main", force: true);
        var second = await svc.RunAsync("v10.8.1", force: true);
        Assert.Contains("in progress", second.Message, StringComparison.OrdinalIgnoreCase);
        await first;
    }

    [Fact] // 剧本F：ref 本地不存在 → 先 Fetch 再检查，fetch 后仍不存在 → 错误信息含 "not found"
    public async Task UnknownRef_TriggersFetch_ThenCheckoutOrError()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        git.RefExistsResult = false;  // fetch 前后都不存在
        var r = await svc.RunAsync("v9.9.9", force: true);
        Assert.False(r.Started);
        Assert.False(r.Skipped);
        Assert.Contains("Fetch", string.Join(",", git.Calls));  // fetch 被调用
        Assert.Contains("not found", r.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // 台账折入项2：path-safety 守卫——拒绝路径穿越形槽名，返回错误而不抛异常
    public async Task UnsafeSlotName_ReturnsErrorWithoutThrowing()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        var r = await svc.RunAsync("../evil", force: true);
        Assert.False(r.Started); Assert.False(r.Skipped);
        Assert.Contains("invalid", r.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, git.Calls.Count);
    }

    [Fact] // 台账折入项1：manifest 损坏按缺失处理 → 不跳过，走重新提取路径
    public async Task CorruptManifest_TreatedAsMissing_RunsPipeline()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        git.HeadCommitResult = "def5678"; runner.ExitCode = 0;
        Directory.CreateDirectory(Path.Combine(s.OutputDir, "v10.8.1", "API"));
        File.WriteAllText(VersionSlot.ManifestPath(s.OutputDir, "v10.8.1"), "{ not valid json !!");
        var r = await svc.RunAsync("v10.8.1", force: false);
        Assert.False(r.Skipped); Assert.True(r.Started);
        Assert.Equal("ready", VersionSlot.LoadManifest(s.OutputDir, "v10.8.1")!.Status);
    }

    [Fact]
    public void GetAvailableVersions_ListsManifestSlots_MarksPinned()
    {
        var s = new AppSettingsModel(); var (svc, _, _) = Make(s);
        s.PinRef = "v10.8.1";
        VersionSlot.SaveManifest(s.OutputDir, "v10.8.1", new("v10.8.1", "abc1234", "10.8.1.0", DateTimeOffset.UtcNow, "ready"));
        VersionSlot.SaveManifest(s.OutputDir, "dev", new("dev", "def5678", null, DateTimeOffset.UtcNow, "extracting"));
        Directory.CreateDirectory(Path.Combine(s.OutputDir, ".staging-junk")); // 无 manifest → 排除
        Directory.CreateDirectory(Path.Combine(s.OutputDir, "plain"));         // 无 manifest → 排除

        var list = svc.GetAvailableVersions();
        Assert.Equal(2, list.Count);
        var pinned = Assert.Single(list, v => v.IsPinned);
        Assert.Equal("v10.8.1", pinned.SlotName);
        Assert.Equal("ready", pinned.Status);
        var dev = Assert.Single(list, v => v.SlotName == "dev");
        Assert.Equal("extracting", dev.Status);
    }

    [Fact]
    public void DeleteSlot_RefusesPinnedSlot()
    {
        var s = new AppSettingsModel(); var (svc, _, _) = Make(s);
        s.PinRef = "v10.8.1";
        VersionSlot.SaveManifest(s.OutputDir, "v10.8.1", new("v10.8.1", "abc1234", null, DateTimeOffset.UtcNow, "ready"));
        var msg = svc.DeleteSlot("v10.8.1");
        Assert.Contains("pinned", msg, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(Path.Combine(s.OutputDir, "v10.8.1"))); // 槽未被删除
    }

    [Fact]
    public void DeleteSlot_RemovesUnpinnedSlot()
    {
        var s = new AppSettingsModel(); var (svc, _, _) = Make(s);
        VersionSlot.SaveManifest(s.OutputDir, "dev", new("dev", "abc1234", null, DateTimeOffset.UtcNow, "ready"));
        svc.DeleteSlot("dev");
        Assert.False(Directory.Exists(Path.Combine(s.OutputDir, "dev")));
    }

    [Fact]
    public void PinAndExtract_SavesPinRef_AndStartsExtraction()
    {
        var s = new AppSettingsModel(); var (svc, _, _) = Make(s);
        var cfg = new AppSettingsManager();
        var msg = svc.PinAndExtract(cfg, "10.8.1");
        Assert.Contains("Extraction started", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("v10.8.1", cfg.LoadSettings().PinRef);
    }

    [Fact] // GitSyncInvocable 分派：PinRef 非空 → 走槽流水线，不进遗产 clone-or-pull 分支
    public async Task GitSync_WithPinRef_DispatchesToPipeline_SkipsLegacy()
    {
        var s = new AppSettingsModel(); var (svc, _, _) = Make(s);
        s.PinRef = "v10.8.1";
        s.LocalPath = Path.Combine(Path.GetTempPath(), "ext-repo-" + Guid.NewGuid().ToString("N")); // 不存在
        var cfg = new AppSettingsManager();
        cfg.SaveSettings(s);
        var invocable = new GitSyncInvocable(NullLogger<GitSyncInvocable>.Instance,
            new DocsExtractorService(NullLogger<DocsExtractorService>.Instance), cfg, svc);

        await invocable.Invoke();

        Assert.False(Directory.Exists(s.LocalPath)); // 遗产分支会 Directory.CreateDirectory → 未进遗产
        // 分派确已发生：轮询等待后台流水线写出 manifest（fire-and-forget）
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!File.Exists(VersionSlot.ManifestPath(s.OutputDir, "v10.8.1")) && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.True(File.Exists(VersionSlot.ManifestPath(s.OutputDir, "v10.8.1")));
    }

    /// <summary>记录全部调用名；可用 *Result 属性控制返回值。</summary>
    private sealed class FakeGit : IGitClient
    {
        public List<string> Calls { get; } = new();
        public bool IsValidResult { get; set; } = true;
        public bool RefExistsResult { get; set; } = true;
        public string HeadCommitResult { get; set; } = "0000000";
        public string? TipOfResult { get; set; }

        public bool IsValid(string path) { Calls.Add("IsValid"); return IsValidResult; }
        public void Clone(string sourceUrl, string workDir) { Calls.Add("Clone"); }
        public void Fetch(string workDir) { Calls.Add("Fetch"); }
        public bool RefExists(string workDir, string refName) { Calls.Add("RefExists"); return RefExistsResult; }
        public void Checkout(string workDir, string refName, bool force) { Calls.Add("Checkout"); }
        public string HeadCommit(string workDir) { Calls.Add("HeadCommit"); return HeadCommitResult; }
        public string? TipOf(string workDir, string refName) { Calls.Add("TipOf"); return TipOfResult; }
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public int ExitCode { get; set; } = 0;
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;
        public List<string> Calls { get; } = new();

        public int Run(string fileName, string arguments, string workingDir, Action<string>? onOutput = null)
        {
            Calls.Add($"{fileName} {arguments}");
            if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
            return ExitCode;
        }
    }
}
