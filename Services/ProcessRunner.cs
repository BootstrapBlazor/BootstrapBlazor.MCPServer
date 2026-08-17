// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using System.Diagnostics;

namespace BootstrapBlazor.McpServer.Services;

/// <summary>外部进程执行薄封装，供注入 / 测试 fake 替换（沿用 GitSyncInvocable 的 Process 用法）。</summary>
public interface IProcessRunner
{
    /// <summary>同步执行进程，stdout/stderr 逐行经 onOutput 回调，返回退出码。</summary>
    int Run(string fileName, string arguments, string workingDir, Action<string>? onOutput = null);
}

public sealed class ProcessRunner : IProcessRunner
{
    public int Run(string fileName, string arguments, string workingDir, Action<string>? onOutput = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) onOutput?.Invoke(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) onOutput?.Invoke(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        return process.ExitCode;
    }
}
