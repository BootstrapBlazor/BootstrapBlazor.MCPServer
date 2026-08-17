// BootstrapBlazor.McpServer.Test/ExtractionServiceTests.cs
// 全部用 fake（FakeGit/FakeRunner）+ 真实临时目录，离线，不碰真 git/build/extractor；
// 标注「真实 git」的用例例外：本地源仓库路径 clone/fetch，同样离线。
using System.Collections.Concurrent;
using BootstrapBlazor.McpServer.Services;
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

[Collection("AppSettingsFile")] // 与 VersionsApiTests 共享 data/config.json 落盘路径，串行避免并行写互踩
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
        Assert.Empty(git.CreateWorktreeCalls); // T2 扩展断言：跳过路径零 worktree 调用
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

    [Fact] // 剧本E 语义级改造（T2 并行提取）：旧全局锁下异槽亦互斥；新语义异槽并行、同槽第二次立即 busy 且文案带槽名
    public async Task SameSlot_SecondCall_BusyWithSlotName()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        runner.HoldCount = 1; // 挂起首个 build 直至 Release()，期间持着 v1.0.0 的槽锁
        var first = svc.RunAsync("v1.0.0", force: true);
        await WaitUntil(() => runner.EnteredCount >= 1, "first build should have entered");

        var second = await svc.RunAsync("v1.0.0", force: true);
        Assert.False(second.Started);
        Assert.Contains("Extraction already in progress for slot 'v1.0.0'.", second.Message);

        runner.Release();
        Assert.True((await first).Started);
    }

    [Fact] // T2 并行成立（spec §1 目标）：槽 A build 挂起进行中，异槽 B 同时 RunAsync 不被阻塞、完整跑通
    public async Task DifferentSlots_ExtractInParallel()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        runner.HoldCount = 1;
        var a = svc.RunAsync("v1.0.0", force: true);
        await WaitUntil(() => runner.EnteredCount >= 1, "first build should have entered");

        var b = await svc.RunAsync("v2.0.0", force: true); // 异槽：不被 A 的进行中状态阻塞
        Assert.True(b.Started);

        runner.Release();
        Assert.True((await a).Started);
        Assert.Equal(2, git.CreateWorktreeCalls.Count); // 两槽各自开了独立 worktree
    }

    [Fact] // T2 坑②锁死（spec §6）：worktree committish 必为 TipOf 解析的 SHA（非裸槽名/本地分支名）；
    // manifest.Commit 共用同一次解析（build 后不得二次 TipOf）
    public async Task BranchSlot_WorktreeCommitish_IsTipOfSha()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        git.TipOfResult = "deadbeef";
        var r = await svc.RunAsync("main", force: true);
        Assert.True(r.Started);
        var call = Assert.Single(git.CreateWorktreeCalls);
        Assert.Equal("deadbeef", call.Committish);                 // 非 "main"
        Assert.Equal("wt-main", call.Name);                        // 注册名约定 wt-{slot}
        Assert.Equal(call.Path, Assert.Single(runner.WorkingDirs)); // build 工作目录即 worktree
        Assert.Equal("deadbeef", VersionSlot.LoadManifest(s.OutputDir, "main")!.Commit);
        Assert.Equal(1, git.Calls.Count(c => c == "TipOf"));       // 提取路径唯一解析点，恰一次
    }

    [Fact] // T2 生命周期（spec §4.1）：成功与失败路径 Create→Remove 各一次（即用即删，成败都删）
    public async Task WorktreeRemoved_OnSuccessAndFailure()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        Assert.True((await svc.RunAsync("v9.9.9", force: true)).Started);
        Assert.Single(git.CreateWorktreeCalls);
        Assert.Equal(1, git.RemoveWorktreeCalls);

        var s2 = new AppSettingsModel(); var (svc2, git2, runner2) = Make(s2);
        runner2.ExitCode = 1; // build 失败
        var bad = await svc2.RunAsync("v9.9.8", force: true);
        Assert.False(bad.Started);
        Assert.Equal("failed", VersionSlot.LoadManifest(s2.OutputDir, "v9.9.8")!.Status);
        Assert.Single(git2.CreateWorktreeCalls);
        Assert.Equal(1, git2.RemoveWorktreeCalls); // 失败路径同样删除 worktree
    }

    [Fact] // T2 tag ready 跳过路径零 worktree 调用（夜间幂等不碰 worktree）
    public async Task TagReadySkip_NoWorktreeCalls()
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        Directory.CreateDirectory(Path.Combine(s.OutputDir, "v10.8.1", "API"));
        VersionSlot.SaveManifest(s.OutputDir, "v10.8.1", new("v10.8.1", "abc1234", "10.8.1.0", DateTimeOffset.UtcNow, "ready"));
        var r = await svc.RunAsync("v10.8.1", force: false);
        Assert.True(r.Skipped);
        Assert.Empty(git.CreateWorktreeCalls);
        Assert.Equal(0, git.RemoveWorktreeCalls);
    }

    [Fact] // T2 锁序与容量（spec §4.3/§6）：Clone/Fetch 均在 fetch 锁窗口（fake 时序无 OVERLAP）；
    // clone 双检恰一次；并发上限 2——前两个 in-flight 时第三个排队、放行后完成（信号验证，不做精确计时）
    public async Task FetchClone_Serialized_And_CapacityQueues()
    {
        // 场景1：clone 双检 + 串行——挂起首个 Clone（锁内挂住）期间让第二槽读到 IsValid=false；
        // 无锁实现会交叠（OVERLAP）/双 Clone，正确实现下第二槽进锁重验 IsValid=true 不再 Clone
        var s1 = new AppSettingsModel(); var (svc1, git1, _) = Make(s1);
        git1.IsValidResult = false; git1.CloneFlipsValid = true; git1.HoldFirstMutation = true;
        var a1 = svc1.RunAsync("v1.0.0", force: true);
        var a2 = svc1.RunAsync("v2.0.0", force: true);
        await WaitUntil(() => string.Join(",", git1.Timeline).Contains("Clone:enter")
            && git1.Calls.Count(c => c == "IsValid") >= 3,
            "first clone entered in-lock and second slot passed its pre-check");
        git1.ReleaseMutation();
        Assert.True((await a1).Started);
        Assert.True((await a2).Started);
        Assert.Equal(1, git1.Calls.Count(c => c == "Clone")); // 双检：进锁重验后第二次不 Clone
        Assert.DoesNotContain("OVERLAP", string.Join(",", git1.Timeline));

        // 场景2：fetch 串行——RefExists=false 两槽都须 fetch，无交叠
        var s2 = new AppSettingsModel(); var (svc2, git2, _) = Make(s2);
        git2.RefExistsResult = false; git2.HoldFirstMutation = true;
        var b1 = svc2.RunAsync("v1.0.0", force: true);
        var b2 = svc2.RunAsync("v2.0.0", force: true);
        await WaitUntil(() => string.Join(",", git2.Timeline).Contains("Fetch:enter")
            && git2.Calls.Count(c => c == "RefExists") >= 2,
            "first fetch entered in-lock and second slot passed its pre-check");
        git2.ReleaseMutation();
        var r1 = await b1; var r2 = await b2;
        Assert.Contains("not found", r1.Message + r2.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, git2.Calls.Count(c => c == "Fetch"));
        Assert.DoesNotContain("OVERLAP", string.Join(",", git2.Timeline));

        // 场景3：并发上限 2——前两个 build 挂起 in-flight，第三个在容量处排队不进入；放行后完成
        var s3 = new AppSettingsModel(); var (svc3, _, runner3) = Make(s3);
        runner3.HoldCount = 2;
        var t1 = svc3.RunAsync("v1.0.0", force: true);
        var t2 = svc3.RunAsync("v2.0.0", force: true);
        var t3 = svc3.RunAsync("v3.0.0", force: true);
        await WaitUntil(() => runner3.EnteredCount >= 2, "two builds in flight");
        await Task.Delay(300); // 稳定窗：第三槽若不受容量约束必已进入（正确实现下停在 2）
        Assert.Equal(2, runner3.EnteredCount);
        runner3.Release();
        Assert.True((await t1).Started);
        Assert.True((await t2).Started);
        Assert.True((await t3).Started);
        Assert.Equal(2, runner3.MaxInFlight); // 峰值恰为上限 2：不多（无越限）不少（真并行）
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

    [Theory] // Imp-2b：空/路径形 ref → 错误文案且不落盘（此前垃圾 PinRef 先写进 config 才被拒，假 200 后垃圾状态永久驻留）
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../evil")]
    [InlineData("c:evil")]
    public void PinAndExtract_InvalidRef_ReturnsError_DoesNotPersist(string badRef)
    {
        var s = new AppSettingsModel(); var (svc, git, _) = Make(s);
        var cfg = new AppSettingsManager();
        cfg.SaveSettings(s); // 预置已知 PinRef（空），断言不被垃圾值覆盖

        var msg = svc.PinAndExtract(cfg, badRef);

        Assert.Contains("Invalid", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", cfg.LoadSettings().PinRef); // PinRef 未落盘
        Assert.Equal(0, git.Calls.Count);             // 未分发任何 git 操作
        if (Directory.Exists(s.OutputDir))
            Assert.Empty(Directory.GetDirectories(s.OutputDir)); // 未写任何槽 manifest/目录
    }

    [Fact] // Imp-2c：非 Started 拒绝结果（此处为非法槽名）须记 LogWarning——此前结果直接丢弃，零日志零 manifest
    public async Task StartExtraction_RejectedResult_LogsWarning()
    {
        var logger = new CapturingLogger();
        var s = new AppSettingsModel { OutputDir = Path.Combine(Path.GetTempPath(), "ext-t-" + Guid.NewGuid().ToString("N")) };
        var svc = new ExtractionService(new FakeGit(), new FakeRunner(), (b, o) => { }, () => s, logger);

        var msg = svc.StartExtraction("../evil", force: true);
        Assert.Contains("Extraction started", msg, StringComparison.OrdinalIgnoreCase); // 同步仍返回启动文案（fire-and-forget 契约）

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (logger.Warnings.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Contains(logger.Warnings, w => w.Contains("not started", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logger.Warnings, w => w.Contains("../evil")); // 痕迹须指向被拒槽名
    }

    [Fact] // Imp-2d（spec §6.2）：占用时新请求同步返回「已在进行中」文案，不再谎报 Extraction started
    // T2 语义改造：并行化后异槽不再互斥——同步 busy 检查改为查该槽（同槽组合才应 busy）
    public async Task StartExtraction_WhileBusy_ReturnsBusyMessageImmediately()
    {
        var s = new AppSettingsModel(); var (svc, git, runner) = Make(s);
        runner.HoldCount = 1;
        svc.StartExtraction("main", force: true);

        // 等第一个任务确定持有该槽互斥（runner.Run 进入即已在锁内），消除调度竞态
        await WaitUntil(() => runner.EnteredCount >= 1, "first build should have entered");

        var second = svc.StartExtraction("main", force: true);
        Assert.Contains("already in progress", second, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Extraction started", second, StringComparison.OrdinalIgnoreCase);
        runner.Release();
    }

    /// <summary>捕获 Warning 级日志文本（Imp-2c 行为断言用）。</summary>
    private sealed class CapturingLogger : ILogger<ExtractionService>
    {
        public List<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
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

    [Fact] // T4 修复R1 回归（真实 git 离线）：源仓库默认分支前进后，旧 ready manifest 不得谎报 up to date，须重提取到新 commit
    public async Task BranchSlot_StaleReadyManifest_ReextractsAfterUpstreamAdvance()
    {
        var root = Path.Combine(Path.GetTempPath(), "ext-g-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = Path.Combine(root, "src"); var work = Path.Combine(root, "work"); var output = Path.Combine(root, "out");
            var sig = new Signature("t", "t", DateTimeOffset.Now);
            Repository.Init(src);
            File.WriteAllText(Path.Combine(src, "a.txt"), "hello");
            string branch; string c1Short; string c2Short;
            using (var repo = new Repository(src))
            {
                Commands.Stage(repo, "a.txt");
                c1Short = repo.Commit("init", sig, sig).Sha[..7];
                branch = repo.Head.FriendlyName; // 动态取默认分支名，不假设 master/main
            }
            Repository.Clone(src, work); // work 本地分支停在 c1（真实场景的克隆时点）
            Directory.CreateDirectory(Path.Combine(output, branch, "API"));
            VersionSlot.SaveManifest(output, branch, new SlotManifest(branch, c1Short, null, DateTimeOffset.UtcNow, "ready"));
            using (var repo = new Repository(src)) // 上游前进：c1 → c2
            {
                File.AppendAllText(Path.Combine(src, "a.txt"), " world");
                Commands.Stage(repo, "a.txt");
                c2Short = repo.Commit("advance", sig, sig).Sha[..7];
            }
            var settings = new AppSettingsModel { RepositoryUrl = src, LocalPath = work, OutputDir = output };
            var svc = new ExtractionService(new GitClient(), new FakeRunner(),
                (b, o) => Directory.CreateDirectory(Path.Combine(o, "API")),
                () => settings, NullLogger<ExtractionService>.Instance);

            var r = await svc.RunAsync(branch, force: false);

            Assert.False(r.Skipped); // 核心：上游已前进，不得再报 up to date
            Assert.True(r.Started);
            var m = VersionSlot.LoadManifest(output, branch);
            Assert.Equal("ready", m!.Status);
            Assert.Equal(c2Short, m.Commit); // 重提取落在源仓库新 commit
        }
        finally
        {
            // 测试自有脚手架：git loose object 为只读，先去只读再删目录（best-effort，断言不受影响）
            try
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
            catch { /* best-effort */ }
        }
    }

    [Fact] // T4 修复R2：fire-and-forget 管线崩溃要留下痕迹（日志 + failed manifest），而非 unobserved 静默吞掉
    public async Task StartExtraction_PipelineCrash_WritesFailedManifest_DoesNotThrow()
    {
        var s = new AppSettingsModel();
        s.OutputDir = Path.Combine(Path.GetTempPath(), "ext-t-" + Guid.NewGuid().ToString("N"));
        var svc = new ExtractionService(new FakeGit(), new FakeRunner(),
            (b, o) => throw new InvalidOperationException("extract boom"), // 模拟 DocsExtractor 崩溃
            () => s, NullLogger<ExtractionService>.Instance);

        var msg = svc.StartExtraction("main", force: true);
        Assert.Contains("Extraction started", msg, StringComparison.OrdinalIgnoreCase);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        SlotManifest? m = null;
        while (DateTime.UtcNow < deadline)
        {
            m = VersionSlot.LoadManifest(s.OutputDir, "main");
            if (m?.Status == "failed") break;
            await Task.Delay(50);
        }
        Assert.NotNull(m);
        Assert.Equal("failed", m!.Status);
        Assert.Contains("extract boom", m.LastError);
    }

    /// <summary>轮询等待条件成立（默认 5s 超时后以 because 失败）——并发测试消除调度竞态用。</summary>
    private static async Task WaitUntil(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), because);
    }

    /// <summary>记录全部调用名（T2 并行场景 → 线程安全容器）；可用 *Result 属性控制返回值。
    /// T2 扩展（spec §4.5）：CreateWorktreeCalls/RemoveWorktreeCalls 捕获 worktree 调用与收到的 committish；
    /// Timeline 记 Fetch/Clone 的 enter/exit——并发交叠时记 {op}:OVERLAP（fetch 锁窗口断言用）；
    /// HoldFirstMutation 挂起首个 Clone/Fetch 直至 ReleaseMutation()；CloneFlipsValid 模拟真实 Clone 后仓库变有效（双检锁测试）。</summary>
    private sealed class FakeGit : IGitClient
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public bool IsValidResult { get; set; } = true;
        public bool RefExistsResult { get; set; } = true;
        public string HeadCommitResult { get; set; } = "0000000";
        // T2：TipOf 成为流水线唯一 SHA 解析点，默认非 null 让提取路径可跑通（branch-skip 用例可覆写，含 null 注入）
        public string? TipOfResult { get; set; } = "deadbeef";

        public ConcurrentQueue<(string Name, string Path, string Committish)> CreateWorktreeCalls { get; } = new();
        private int _removeWorktreeCalls;
        public int RemoveWorktreeCalls => Volatile.Read(ref _removeWorktreeCalls);

        public ConcurrentQueue<string> Timeline { get; } = new();
        private int _mutationDepth;
        private int _mutationCount;
        public bool CloneFlipsValid { get; set; }
        public bool HoldFirstMutation { get; set; }
        private readonly ManualResetEventSlim _mutationRelease = new(false);
        public void ReleaseMutation() => _mutationRelease.Set();

        public bool IsValid(string path) { Calls.Enqueue("IsValid"); return IsValidResult; }
        public void Clone(string sourceUrl, string workDir)
        {
            MutationEnter("Clone");
            Calls.Enqueue("Clone");
            if (CloneFlipsValid) IsValidResult = true;
            MutationExit("Clone");
        }
        public void Fetch(string workDir)
        {
            MutationEnter("Fetch");
            Calls.Enqueue("Fetch");
            MutationExit("Fetch");
        }
        public bool RefExists(string workDir, string refName) { Calls.Enqueue("RefExists"); return RefExistsResult; }
        public void Checkout(string workDir, string refName, bool force) { Calls.Enqueue("Checkout"); }
        public string HeadCommit(string workDir) { Calls.Enqueue("HeadCommit"); return HeadCommitResult; }
        public string? TipOf(string workDir, string refName) { Calls.Enqueue("TipOf"); return TipOfResult; }
        public void CreateWorktree(string workDir, string name, string path, string commitSha)
        {
            Calls.Enqueue("CreateWorktree");
            CreateWorktreeCalls.Enqueue((name, path, commitSha));
        }
        public void RemoveWorktree(string workDir, string name)
        {
            Calls.Enqueue("RemoveWorktree");
            _ = Interlocked.Increment(ref _removeWorktreeCalls);
        }

        private void MutationEnter(string op)
        {
            var n = Interlocked.Increment(ref _mutationCount);
            var depth = Interlocked.Increment(ref _mutationDepth);
            Timeline.Enqueue(depth > 1 ? $"{op}:OVERLAP" : $"{op}:enter");
            if (HoldFirstMutation && n == 1) _mutationRelease.Wait();
        }

        private void MutationExit(string op)
        {
            _ = Interlocked.Decrement(ref _mutationDepth);
            Timeline.Enqueue($"{op}:exit");
        }
    }

    /// <summary>记录调用与工作目录（T2 并行场景 → 线程安全容器）；HoldCount 挂起前 N 次 Run 直至 Release()；
    /// EnteredCount/MaxInFlight 记进入次数与同时在 Run 内的峰值（并发上限断言用，不做精确计时）。</summary>
    private sealed class FakeRunner : IProcessRunner
    {
        public int ExitCode { get; set; } = 0;
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;
        public ConcurrentQueue<string> Calls { get; } = new();
        public ConcurrentQueue<string> WorkingDirs { get; } = new();

        public int HoldCount { get; set; }
        private readonly ManualResetEventSlim _release = new(false);
        private readonly object _sync = new();
        private int _entered;
        private int _inFlight;
        private int _maxInFlight;

        public int EnteredCount => Volatile.Read(ref _entered);
        public int MaxInFlight { get { lock (_sync) return _maxInFlight; } }
        public void Release() => _release.Set();

        public int Run(string fileName, string arguments, string workingDir, Action<string>? onOutput = null)
        {
            Calls.Enqueue($"{fileName} {arguments}");
            WorkingDirs.Enqueue(workingDir);
            var n = Interlocked.Increment(ref _entered);
            lock (_sync)
            {
                _inFlight++;
                if (_inFlight > _maxInFlight) _maxInFlight = _inFlight;
            }
            if (n <= HoldCount) _release.Wait(); // 挂起前 HoldCount 个调用，测试控制放行时点
            if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
            lock (_sync) { _inFlight--; }
            return ExitCode;
        }
    }
}
