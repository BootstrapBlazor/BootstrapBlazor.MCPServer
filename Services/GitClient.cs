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

    /// <summary>tag 或分支存在。</summary>
    bool RefExists(string workDir, string refName);

    /// <summary>检出 ref（tag 检出为 detached HEAD 属合法状态）。</summary>
    void Checkout(string workDir, string refName, bool force);

    /// <summary>HEAD 指向 commit 的短 SHA（7 位）。</summary>
    string HeadCommit(string workDir);

    /// <summary>分支或 tag 指向 commit 的短 SHA（7 位）；两者皆不存在返回 null。跳过判定用（T4 注记①）。</summary>
    string? TipOf(string workDir, string refName);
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
        return repo.Tags[refName] != null || repo.Branches[refName] != null;
    }

    public void Checkout(string workDir, string refName, bool force)
    {
        using var repo = new Repository(workDir);
        // brief 笔误修正：CheckoutOptions 无 Force 布尔属性，LibGit2Sharp 0.31 API 为 CheckoutModifiers 枚举
        Commands.Checkout(repo, refName, new CheckoutOptions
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
        // Tag : ReferenceWrapper<GitObject> 并非 GitObject 子类，附注 tag 经 PeeledTarget 剥到 commit
        var tag = repo.Tags[refName];
        var sha = repo.Branches[refName]?.Tip.Sha ?? tag?.PeeledTarget.Sha ?? tag?.Target.Sha;
        return sha?[..7];
    }
}
