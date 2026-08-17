// T9 夹具 v2.0.0 组件：与 v1 同名重编一份（同签名，程序集版本不同——验证提取口径跟随目标 DLL 而非宿主）
using Microsoft.AspNetCore.Components;

namespace BootstrapBlazor.Fakes;

public class ComponentA : ComponentBase
{
    [Parameter]
    public string? Title { get; set; }
}
