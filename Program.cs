// Copyright (c) BootstrapBlazor & Argo Zhang (argo@live.ca). All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.
// Website: https://www.blazor.zone

using BootstrapBlazor.McpServer.Services;
using Coravel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc; // [FromQuery(Name = "ref")] 所在命名空间（N2：ref 是 C# 关键字，minimal API 不做下划线匹配）
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(); // Must restore basic logging if docker container is inspecting

// Add Services
builder.Services.AddSingleton<DocsExtractorService>();
builder.Services.AddTransient<GitSyncInvocable>();
builder.Services.AddSingleton<McpService>();
builder.Services.AddHttpClient<AiIntegrationService>();
builder.Services.AddSingleton<AppSettingsManager>();
// T7 DI 装配：GitClient/ProcessRunner（ExtractionService 的两依赖，此前未注册，GitSyncInvocable/McpService 运行时解析会失败）
builder.Services.AddSingleton<IGitClient, GitClient>();
builder.Services.AddSingleton<IProcessRunner, ProcessRunner>();
// ExtractionService 为委托式五参构造（Action<string,string>/Func<AppSettingsModel> 非服务类型，DI 无法直接构造）→ 工厂注册：
// 延迟解析 DocsExtractorService/AppSettingsManager，避免构造顺序耦合
builder.Services.AddSingleton(sp => new ExtractionService(
    sp.GetRequiredService<IGitClient>(), sp.GetRequiredService<IProcessRunner>(),
    (b, o) => sp.GetRequiredService<DocsExtractorService>().Extract(b, o),
    () => sp.GetRequiredService<AppSettingsManager>().LoadSettings(),
    sp.GetRequiredService<ILogger<ExtractionService>>()));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
// Add localization
builder.Services.AddLocalization();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
// Inject BootstrapBlazor with Localization
builder.Services.AddBootstrapBlazor();

builder.Services.AddScheduler();
var mcpBuilder = builder.Services.AddMcpServer();

// Disable Stdio transport if running in Docker container, as it will crash Kestrel
// on startup due to immediate EOF on empty standard input.
if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
{
    mcpBuilder.WithStdioServerTransport();
}

mcpBuilder.WithHttpTransport()       // Native MCP SSE support via ASP.NET Core
          .WithToolsFromAssembly(); // Registers RAGService tools

var app = builder.Build();

// Configure the localization middleware
var supportedCultures = new[] { "en-US", "zh-CN" };
var localizationOptions = new RequestLocalizationOptions()
    .SetDefaultCulture(supportedCultures[0])
    .AddSupportedCultures(supportedCultures)
    .AddSupportedUICultures(supportedCultures);

app.UseRequestLocalization(localizationOptions);

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

// Configure Coravel Cron Job
app.Services.UseScheduler(scheduler =>
{
    var settingsManager = app.Services.GetRequiredService<AppSettingsManager>();
    var cronPattern = settingsManager.LoadSettings().CronSchedule;
    scheduler.Schedule<GitSyncInvocable>().Cron(cronPattern);
});

// REST HTTP API Endpoints for external agents/LLMs (Dify, FastGPT, etc.)
app.MapGet("/api/components", (McpService mcp) =>
{
    return Results.Ok(mcp.GetComponentList(new McpService.GetComponentListArgs()));
});

app.MapGet("/api/components/search", (string keyword, McpService mcp) =>
{
    var content = mcp.SearchComponentKeyword(new McpService.SearchComponentArgs { Keyword = keyword });
    if (content.Contains("No components found")) return Results.NotFound(content);
    return Results.Ok(content.Split('\n'));
});

app.MapGet("/api/components/{name}/ask", async (string name, string q, McpService mcp) =>
{
    var answer = await mcp.AskComponentExpert(new McpService.AskComponentExpertArgs { ComponentName = name, Question = q });
    if (answer.Contains("not found")) return Results.NotFound(answer);
    return Results.Text(answer, "text/markdown");
});

app.MapGet("/api/components/{name}/docs", (string name, McpService mcp) =>
{
    var docs = mcp.GetComponentDocs(new McpService.GetComponentDocsArgs { ComponentName = name });
    if (docs.Contains("not found") || docs.Contains("not found")) return Results.NotFound(docs);
    return Results.Text(docs, "text/markdown");
});

// Version Slots API（spec §6.5；extract 加可选 force）。pin/extract 变更端点要求登录；
// 认证失败保持上游 Cookie 默认 302→/login（不改全局 401 策略）
app.MapGet("/api/versions", (ExtractionService ext) => Results.Ok(ext.GetAvailableVersions()));

// N2（审核实测）：C# 关键字 ref 不能作参数名，而 minimal API 不做 ref_→ref 的下划线匹配 →
// 必须 [FromQuery(Name = "ref")]；bool force 必须带默认值，否则省略即 400
// Imp-2a：ref 缺失/空白 → 400（与 extract 端点对称），不再让 SlotName 抛 ArgumentException 变 500
app.MapPost("/api/versions/pin", ([FromQuery(Name = "ref")] string? ref_, ExtractionService ext, AppSettingsManager cfg) =>
{
    if (string.IsNullOrWhiteSpace(ref_)) return Results.BadRequest("ref is required.");
    return Results.Ok(ext.PinAndExtract(cfg, ref_)); // 保存 PinRef + StartExtraction 立即返回（与 McpService.PinVersion 共享同一实现；非法 ref 由 PinAndExtract 前置校验拦下）
}).RequireAuthorization();

app.MapPost("/api/versions/extract", ([FromQuery(Name = "ref")] string? ref_, ExtractionService ext, AppSettingsManager cfg, bool force = false) => // brief 笔误修正：可选参数 force 须置于必选参数之后（CS1737），仅重排顺序、绑定语义不变
{
    var slot = VersionSlot.Normalize(ref_) ?? VersionSlot.Normalize(cfg.LoadSettings().PinRef); // ref 省略→钉住版
    if (slot == null) return Results.BadRequest("ref is required when PinRef is not configured."); // 遗产模式裸调 extract：明确 400，绝不 500
    return Results.Ok(ext.StartExtraction(slot, force)); // 立即返回，提取后台进行（不 await RunAsync）
}).RequireAuthorization();

// Authentication Endpoint for Ajax Login
app.MapPost("/api/login", async (HttpContext context, AppSettingsManager config, string username, string password) =>
{
    var settings = config.LoadSettings();
    if (username == settings.AdminUsername && password == settings.AdminPassword)
    {
        var claims = new List<Claim> { new Claim(ClaimTypes.Name, username) };
        var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(claimsIdentity));
        return Results.Ok();
    }
    return Results.Unauthorized();
});

// Logout endpoint
app.MapPost("/api/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});

app.MapRazorComponents<BootstrapBlazor.McpServer.Components.App>()
   .AddInteractiveServerRenderMode();

app.MapMcp("/mcp");

// Avoid port conflicts, run via Stdio but also spin up Kestrel quietly
// In some environments, starting both might cause issues, but builder.Run() operates on console
await app.RunAsync();

// 供测试项目 WebApplicationFactory<Program> 引用（top-level statements 生成的 Program 默认 internal）
public partial class Program { }
