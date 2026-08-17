// BootstrapBlazor.McpServer.Test/VersionsApiTests.cs
// REST 端点集成测试：WebApplicationFactory 内存宿主（TestServer，不绑定真实端口、不启动真实服务）。
// 与 ExtractionServiceTests 同 Collection 串行——两类都读写 {BaseDirectory}/data/config.json
// （AppSettingsManager 的落盘路径固定），xUnit 默认并行跑 Collection，串行化避免互相覆盖导致偶发红。
using BootstrapBlazor.McpServer.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;

[Collection("AppSettingsFile")]
public class VersionsApiTests
{
    // brief 注：跳过 stdio transport（测试宿主无 stdin，Program.cs 以此变量判定，避免 Kestrel 启动崩溃）。
    // 类型初始化先于任何实例成员访问，静态 ctor 里设环境变量可保证建宿主（首次 CreateClient）前已生效。
    static VersionsApiTests() => Environment.SetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER", "true");

    private readonly WebApplicationFactory<Program> _factory = new();

    [Fact]
    public async Task GetVersions_IsPublic_AndReturns200()
    {
        var resp = await _factory.CreateClient().GetAsync("/api/versions");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact] // Cookie 认证默认行为 302→/login（保持上游登录 UX，不得改全局 401）
    public async Task PostPin_WithoutAuth_RedirectsToLogin()
    {
        // brief 笔误修正：CreateDefaultClient 只收 DelegatingHandler，HttpClientHandler 不是；
        // 等价且正确的写法是 ClientOptions.AllowAutoRedirect = false
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var resp = await client.PostAsync("/api/versions/pin?ref=v10.8.1", null);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/login", resp.Headers.Location?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<HttpClient> LoginClientAsync(WebApplicationFactory<Program> factory)
    {
        // 终审顺手项2：AllowAutoRedirect=false——登录/受保护端点的 302 不被跟随成登录页 200（防哨兵空转恒绿）
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.PostAsync("/api/login?username=u1&password=p1", null);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode); // 登录必须真实成功，后续 200 才有意义
        return client;
    }

    private static void WriteConfig(string pinRef)
    {
        var dataDir = Path.Combine(AppContext.BaseDirectory, "data"); // WAF 宿主与测试同进程，AppSettingsManager 读同一 BaseDirectory
        Directory.CreateDirectory(dataDir);
        var outDir = Path.Combine(Path.GetTempPath(), "api7-" + Guid.NewGuid().ToString("N"));
        // brief 笔误修正：Windows 临时目录含反斜杠，嵌入 JSON 字符串须转义（JsonNode.Parse 严格校验 \U 等非法转义）
        static string J(string p) => p.Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(dataDir, "config.json"),
            // $$$（三个 $）：JSON 尾部连续两个 "}" 是内容、不是插值闭括号——$ 数必须大于内容中最大连续括号数
            $$$"""{"Auth":{"AdminUsername":"u1","AdminPassword":"p1"},"GitSync":{"RepositoryUrl":"nowhere","LocalPath":"{{{J(Path.Combine(Path.GetTempPath(), "none"))}}}","OutputDir":"{{{J(outDir)}}}","PinRef":"{{{pinRef}}}"}}""");
        // 上一行 "PinRef" 值闭合引号后的两个 "}" 为字面内容（分别闭合 GitSync 与根对象），勿删
    }

    [Fact] // N2 哨兵：若 ?ref= 绑定失败则 ref_=null+PinRef 空 → 400；200 即绑定成功
    public async Task PostExtract_WithLogin_BindsRefQuery_Returns200()
    {
        WriteConfig("");
        using var client = await LoginClientAsync(_factory);
        var resp = await client.PostAsync("/api/versions/extract?ref=v10.8.1&force=false", null);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        // 后台 fire-and-forget 提取任务对 "nowhere" 的失败不影响本断言（StartExtraction 立即返回，异常被 T4 修复R2 捕获落痕）
    }

    [Theory] // Imp-2a：pin 端点 ref 缺失/空白 → 400（与 extract 端点对称），不进 SlotName（否则 ArgumentException→500）
    [InlineData("/api/versions/pin")]
    [InlineData("/api/versions/pin?ref=")]
    [InlineData("/api/versions/pin?ref=%20%20")]
    public async Task PostPin_MissingOrBlankRef_Returns400(string url)
    {
        WriteConfig("");
        using var client = await LoginClientAsync(_factory);
        var resp = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact] // Imp-2b（端点面）：路径形 ref 返回错误文案，且 config.json 的 PinRef 不被垃圾值覆盖
    public async Task PostPin_UnsafeRef_ReturnsErrorText_PinRefUnchanged()
    {
        WriteConfig("keepme");
        using var client = await LoginClientAsync(_factory);
        var resp = await client.PostAsync("/api/versions/pin?ref=c:evil", null); // 盘符形（VolumeSeparator 守卫命中，URL 无需转义）
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Invalid", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keepme", new AppSettingsManager().LoadSettings().PinRef); // 垃圾 PinRef 未落盘
    }
}
