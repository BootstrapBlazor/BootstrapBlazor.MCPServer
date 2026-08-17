using BootstrapBlazor.McpServer.Services;

public class AppSettingsPinRefTests
{
    [Fact]
    public void ParseJson_ReadsPinRef()
    {
        var json = """{"GitSync":{"RepositoryUrl":"u","CronSchedule":"c","LocalPath":"l","OutputDir":"o","PinRef":"v10.8.1"}}""";
        var m = AppSettingsManager.ParseJson(json);
        Assert.Equal("v10.8.1", m.PinRef);
    }

    [Fact]
    public void ParseJson_MissingPinRef_DefaultsEmpty()
    {
        var json = """{"GitSync":{"RepositoryUrl":"u"}}""";
        Assert.Equal("", AppSettingsManager.ParseJson(json).PinRef);
    }
}
