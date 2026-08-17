// BootstrapBlazor.McpServer.Test/VersionSlotTests.cs
using BootstrapBlazor.McpServer.Services;

public class VersionSlotTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("10.8.1", "v10.8.1")]
    [InlineData("10.8.1.0", "v10.8.1")]          // 四段截三段
    [InlineData("v10.8.1", "v10.8.1")]
    [InlineData("V10.8.1", "v10.8.1")]
    [InlineData("  v10.8.1 ", "v10.8.1")]        // trim
    [InlineData("refs/tags/v10.8.1", "v10.8.1")]
    [InlineData("refs/heads/main", "main")]
    [InlineData("main", "main")]
    [InlineData("Main", "main")]
    public void Normalize_Canonicalizes(string? input, string? expected)
        => Assert.Equal(expected, VersionSlot.Normalize(input));

    [Fact]
    public void ToGitRef_VersionSlot_GetsTagForm()
    {
        Assert.Equal("v10.8.1", VersionSlot.ToGitRef("v10.8.1"));
        Assert.Equal("main", VersionSlot.ToGitRef("main"));
    }

    [Fact]
    public void Manifest_RoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mcp-t-" + Guid.NewGuid().ToString("N"));
        var m = new SlotManifest("v10.8.1", "abc1234", "10.8.1.0", DateTimeOffset.UtcNow, "ready");
        VersionSlot.SaveManifest(dir, "v10.8.1", m);
        var loaded = VersionSlot.LoadManifest(dir, "v10.8.1");
        Assert.NotNull(loaded);
        Assert.Equal("v10.8.1", loaded!.Ref);
        Assert.Equal("ready", loaded.Status);
        Assert.Equal("abc1234", loaded.Commit);
    }
}
