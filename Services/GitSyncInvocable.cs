// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using Coravel.Invocable;
using LibGit2Sharp;

namespace BootstrapBlazor.McpServer.Services;

public class GitSyncInvocable : IInvocable
{
    private readonly ILogger<GitSyncInvocable> _logger;
    private readonly DocsExtractorService _extractorService;
    private readonly AppSettingsManager _settingsManager;
    private readonly ExtractionService _extractionService;

    public GitSyncInvocable(
        ILogger<GitSyncInvocable> logger,
        DocsExtractorService extractorService,
        AppSettingsManager settingsManager,
        ExtractionService extractionService)
    {
        _logger = logger;
        _extractorService = extractorService;
        _settingsManager = settingsManager;
        _extractionService = extractionService;
    }

    public Task Invoke()
    {
        // T4 分派：PinRef 非空 → 版本槽提取流水线（fire-and-forget），夜间 cron 不再走全量遗产路径
        var pinRef = _settingsManager.LoadSettings().PinRef;
        if (!string.IsNullOrWhiteSpace(pinRef))
        {
            var slot = VersionSlot.SlotName(pinRef);
            _logger.LogInformation("PinRef '{PinRef}' configured; dispatching to slot extraction pipeline (slot '{Slot}').", pinRef, slot);
            _extractionService.StartExtraction(slot, force: false);
            return Task.CompletedTask;
        }

        // ↓↓↓ 遗产分支：与上游原实现逐字等价（spec §6.2 零回归承诺），勿改动任何语句 ↓↓↓
        _logger.LogInformation("Starting Git Sync & Extraction Job...");

        try
        {
            var settings = _settingsManager.LoadSettings();
            var repoUrl = settings.RepositoryUrl;
            var basePath = settings.LocalPath;
            var outputDir = settings.OutputDir;

            // Clone or Pull
            if (!Directory.Exists(basePath) || !Repository.IsValid(basePath))
            {
                _logger.LogInformation("Cloning repository from {Url} to {Path}...", repoUrl, basePath);
                if (!Directory.Exists(basePath))
                    Directory.CreateDirectory(basePath);

                Repository.Clone(repoUrl, basePath);
            }
            else
            {
                _logger.LogInformation("Repository exists at {Path}. Pulling latest changes...", basePath);
                using var repo = new Repository(basePath);
                Commands.Pull(repo, new Signature("RAGServer", "rag@local", DateTimeOffset.Now), new PullOptions());
            }

            _logger.LogInformation("Building BootstrapBlazor project to generate DLL and XML...");
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = "build src/BootstrapBlazor/BootstrapBlazor.csproj -c Release -f net10.0 /p:LangVersion=preview /p:RunTargetFramework=bypass",
                WorkingDirectory = basePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var process = new System.Diagnostics.Process { StartInfo = psi })
            {
                process.OutputDataReceived += (sender, e) => { if (!string.IsNullOrEmpty(e.Data)) _logger.LogInformation(e.Data); };
                process.ErrorDataReceived += (sender, e) => { if (!string.IsNullOrEmpty(e.Data)) _logger.LogError(e.Data); };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    _logger.LogError("Build failed with exit code {ExitCode}", process.ExitCode);
                    return Task.CompletedTask; // Early return so we don't proceed to extract on failed build outputs
                }
            }

            // Execute the extraction
            _extractorService.Extract(basePath, outputDir);

            _logger.LogInformation("Git Sync & Extraction Job completed successfully.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred during Git Sync & Extraction.");
        }

        return Task.CompletedTask;
    }
}
