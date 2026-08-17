// T9 夹具 v1.0.0 组件：ComponentBase 派生 + [Parameter] string? Title（命名空间 BootstrapBlazor.Fakes）
using Microsoft.AspNetCore.Components;

namespace BootstrapBlazor.Fakes;

public class ComponentA : ComponentBase
{
    [Parameter]
    public string? Title { get; set; }
}
