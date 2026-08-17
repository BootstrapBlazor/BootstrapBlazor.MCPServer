// T9 夹具 v2.0.0 独有组件：v1 槽绝不应出现（不串版本断言的靶子）
using Microsoft.AspNetCore.Components;

namespace BootstrapBlazor.Fakes;

public class ComponentB : ComponentBase
{
    [Parameter]
    public string? Title { get; set; }
}
