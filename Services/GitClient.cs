// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using LibGit2Sharp;

namespace BootstrapBlazor.McpServer.Services;

/// <summary>Git 操作薄封装（LibGit2Sharp 实现），供流水线构造函数注入 / 测试 fake 替换。</summary>
public interface IGitClient
{
    bool IsValid(string path);

    void Clone(string sourceUrl, string workDir);

    /// <summary>等价 git fetch --tags --prune。</summary>
    void Fetch(string workDir);

    /// <summary>tag、本地分支或 refs/remotes/origin/{name} 存在（分支 origin 优先语义，T4 修复R1）。</summary>
    bool RefExists(string workDir, string refName);

    /// <summary>检出 ref：分支检出 origin tip 的 commit（detached）；tag 按名检出（detached 属合法状态）。</summary>
    void Checkout(string workDir, string refName, bool force);

    /// <summary>HEAD 指向 commit 的短 SHA（7 位）。</summary>
    string HeadCommit(string workDir);

    /// <summary>分支（origin 优先，回退本地）或 tag 指向 commit 的短 SHA（7 位）；皆不存在返回 null。跳过判定用（T4 注记①/修复R1）。</summary>
    string? TipOf(string workDir, string refName);

    /// <summary>并行提取：于 commitSha（TipOf 解析产物，勿裸传槽短名）创建 worktree 至 path（detached 检出于该 commit；路径残留先健壮清除）。</summary>
    void CreateWorktree(string workDir, string name, string path, string commitSha);

    /// <summary>并行提取：注销 name 的 worktree 注册、健壮删除其目录（Windows 重试链 ≤3 次 ×500ms，全平台清只读属性），
    /// 并删除 Add 时创建的同名检出分支——**每次提取的 finally 当场删净，正常路径零残留**；
    /// name 未注册时为安全 no-op（异常路径的残留由下次 CreateWorktree 同名重建前清理兜底）。</summary>
    void RemoveWorktree(string workDir, string name);
}

public sealed class GitClient : IGitClient
{
    public bool IsValid(string path) => Repository.IsValid(path);

    public void Clone(string sourceUrl, string workDir) => Repository.Clone(sourceUrl, workDir);

    public void Fetch(string workDir)
    {
        using var repo = new Repository(workDir);
        // git fetch --tags --prune 等价：brief 示例里的 "--tags" 是 git CLI 旗标而非合法 refspec，
        // 故改用等价选项——空 refspecs 沿用 origin 默认 refspec，TagFetchMode.All 拉全部 tag，Prune 清理远端已删引用
        var options = new FetchOptions { TagFetchMode = TagFetchMode.All, Prune = true };
        Commands.Fetch(repo, "origin", Array.Empty<string>(), options, null);
    }

    public bool RefExists(string workDir, string refName)
    {
        using var repo = new Repository(workDir);
        // T4 修复R1：Fetch 只推进 refs/remotes/origin/* 从不移动本地分支；非默认分支克隆后更是连本地引用都没有。
        // 而 Branches 短名解析本地优先、远端回退拼 refs/remotes/{name} 缺 origin/ 前缀——短名永远落不到远端分支，
        // 故这里显式补认 origin/{name}
        return repo.Tags[refName] != null
               || repo.Branches[refName] != null
               || repo.Branches["origin/" + refName] != null;
    }

    public void Checkout(string workDir, string refName, bool force)
    {
        using var repo = new Repository(workDir);
        // brief 笔误修正：CheckoutOptions 无 Force 布尔属性，LibGit2Sharp 0.31 API 为 CheckoutModifiers 枚举。
        // T4 修复R1：按名 Checkout("main") 只检出本地分支当前 tip、不做 fast-forward（本地分支停在克隆时 commit），
        // 分支改为 detached 检出 origin tip 的 commit SHA 才真正跟随上游；tag 无本地/远端之分，按名检出不变
        var originTip = repo.Branches["origin/" + refName]?.Tip ?? repo.Branches[refName]?.Tip;
        var target = originTip?.Sha ?? refName;
        Commands.Checkout(repo, target, new CheckoutOptions
        {
            CheckoutModifiers = force ? CheckoutModifiers.Force : CheckoutModifiers.None
        });
    }

    public string HeadCommit(string workDir)
    {
        using var repo = new Repository(workDir);
        return repo.Head.Tip.Sha[..7];
    }

    public string? TipOf(string workDir, string refName)
    {
        using var repo = new Repository(workDir);
        // brief 注记①笔误修正：取 7 位短 SHA 与 HeadCommit/manifest.Commit 同格式，可直接比对。
        // T4 修复R1：分支 origin 优先——本地分支停在克隆时 commit，读本地 tip 会让分支槽恒「up to date」谎报；
        // Branches["origin/"+name] 经短名远端回退解析到 canonical refs/remotes/origin/*。
        // tag 路径不动：附注 tag 经 PeeledTarget 剥壳（Tag : ReferenceWrapper<GitObject> 并非 GitObject 子类）
        var tag = repo.Tags[refName];
        var sha = repo.Branches["origin/" + refName]?.Tip.Sha
                  ?? repo.Branches[refName]?.Tip.Sha
                  ?? tag?.PeeledTarget.Sha
                  ?? tag?.Target.Sha;
        return sha?[..7];
    }

    public void CreateWorktree(string workDir, string name, string path, string commitSha)
    {
        // spec §4.1：路径残留（上次删除失败的半成品）先健壮清除再重建
        RobustDelete(path);
        // 0.31 实测：libgit2 不创建中间目录，父目录缺失直接抛 "failed to make directory"——Worktrees/{slot} 首建须自备
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var repo = new Repository(workDir);
        // 崩溃恢复兜底（非常规清理）：进程被杀等异常路径可能在 Add 后留下同名分支/注册/目录——
        // 正常路径的清理在 RemoveWorktree（每次提取的 finally 当场删净），此处仅为异常后自愈
        var staleBranch = repo.Branches[name];
        if (staleBranch != null) repo.Branches.Remove(staleBranch);
        // spec §4.2 实证形态：Add(committishOrBranchSpec, name, path, isLocked)——无 WorktreeAddOptions 类；
        // committish 收 TipOf 的（7 位短）SHA，libgit2 可直接解析并 detached 检出于该 commit（spec §4.3：勿传裸槽短名）
        repo.Worktrees.Add(commitSha, name, path, isLocked: false);
    }

    public void RemoveWorktree(string workDir, string name)
    {
        using var repo = new Repository(workDir);
        var wt = repo.Worktrees[name];
        if (wt == null)
        {
            // brief 笔误修正：0.31 的 Worktree 无 Path 属性，路径无从反查——注册不在即无目录可删；
            // 残留目录由下次 CreateWorktree 同名重建前清理兜底（spec §4.1）
            return;
        }
        // wtRepo 须先 Dispose 释放 .git 句柄，否则 Windows 下后续目录删除可能失败
        string wtPath;
        using (var wtRepo = wt.WorktreeRepository)
        {
            wtPath = wtRepo.Info.WorkingDirectory!;
        }
        // spec §4.2：0.31 无 Worktrees.Remove——移除 = Prune(worktree, ifLocked) 注销 .git/worktrees/{name}（实测连带删工作目录）
        repo.Worktrees.Prune(wt, ifLocked: false);
        // 兜底：Prune 未删净（Windows 句柄残留等）时健壮删除；重试穷尽的最终失败上抛，由调用方（ExtractionService）catch 记 Warning
        RobustDelete(wtPath);
        // 生产事故根因（第二批验收 blocker）：Add 传 committish 时以 name 创建同名分支（refs/heads/{name}）作检出载体，
        // Prune 只注销注册**不删该分支**——不在此删净则同名 worktree 第二次创建（重提取/夜间刷新）即撞
        // "reference already exists" 立败。删除职责归当前提取的收尾（本方法由 finally 调用）：分支仅作检出车辆，
        // Prune 后无人引用，当场删除——正常路径零残留，不依赖下次请求
        var branch = repo.Branches[name];
        if (branch != null) repo.Branches.Remove(branch);
    }

    /// <summary>
    /// 健壮删除目录（spec §4.4 全平台纪律，禁 P/Invoke 与 Windows 特有 API）：
    /// 只读属性清理统一用可移植 BCL File.SetAttributes（.NET 在 Unix 映射权限位、Windows 映射属性位）；
    /// 删除重试链（≤3 次 ×500ms——MSBuild 节点进程短暂攥 obj 句柄仅 Windows 存在，POSIX 可删打开中的文件）
    /// 仅 OperatingSystem.IsWindows() 启用，非 Windows 直接常规删除；重试穷尽后异常上抛。
    /// </summary>
    private static void RobustDelete(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }
        foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(path, true);
            return;
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(path, true);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(500);
            }
        }
    }
}
