// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using System.Text.Json;
using System.Text.RegularExpressions;

namespace BootstrapBlazor.McpServer.Services;

public sealed record SlotManifest(string Ref, string? Commit, string? BootstrapBlazorVersion,
    DateTimeOffset ExtractedAt, string Status, string? LastError = null);

public static partial class VersionSlot
{
    [GeneratedRegex(@"^\d+(\.\d+){1,3}")]
    private static partial Regex VersionRegex();

    /// <summary>归一化为槽名：null/空白→null；剥离 refs/tags/、refs/heads/ 前缀；trim；小写；
    /// 形如 x.y[.z[.r]] 的版本串截为三段并补 v 前缀；其余（分支名）原样小写。</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = StripPrefix(StripPrefix(input.Trim(), "refs/tags/"), "refs/heads/").ToLowerInvariant();
        var match = VersionRegex().Match(s);
        if (!match.Success) return s;                      // 分支名
        var parts = match.Value.Split('.');
        if (parts.Length > 3) Array.Resize(ref parts, 3);  // 四段截三段
        return "v" + string.Join(".", parts);
    }

    /// <summary>循环剥离 Ordinal 前缀（BCL 无 string.TrimStart(string) 重载，
    /// 链式 TrimStart(string) 会误绑 MemoryExtensions 的字符集重载并返回 span）。</summary>
    private static string StripPrefix(string s, string prefix)
    {
        while (s.StartsWith(prefix, StringComparison.Ordinal))
        {
            s = s[prefix.Length..];
        }
        return s;
    }

    public static string SlotName(string refOrVersion)
        => Normalize(refOrVersion) ?? throw new ArgumentException("空 ref", nameof(refOrVersion));

    /// <summary>git 操作用的 ref 形式：版本形槽名即 tag 名（v 三段）；分支名原样。</summary>
    public static string ToGitRef(string slotName) => slotName;

    public static string ManifestPath(string outputDir, string slotName)
        => Path.Combine(outputDir, slotName, "manifest.json");

    public static SlotManifest? LoadManifest(string outputDir, string slotName)
    {
        var p = ManifestPath(outputDir, slotName);
        // 注意：Deserialize(string) 重载收的是 JSON 文本，须先读文件内容，不能直接传路径
        return File.Exists(p) ? JsonSerializer.Deserialize<SlotManifest>(File.ReadAllText(p)) : null;
    }

    public static void SaveManifest(string outputDir, string slotName, SlotManifest m)
    {
        Directory.CreateDirectory(Path.Combine(outputDir, slotName));
        File.WriteAllText(ManifestPath(outputDir, slotName), JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true }));
    }
}
