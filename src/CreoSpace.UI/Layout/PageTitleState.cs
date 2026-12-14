using Microsoft.AspNetCore.Components;

namespace CreoSpace.UI.Layout;

/// <summary>Lets a page set the large title and breadcrumb in the shared top bar.</summary>
public sealed class PageTitleState
{
    public string Title { get; private set; } = "Overview";
    public string Crumb { get; private set; } = "Overview";
    public event Action? Changed;

    public void Set(string title, string? crumb = null)
    {
        if (Title == title && Crumb == (crumb ?? title)) return;
        Title = title;
        Crumb = crumb ?? title;
        Changed?.Invoke();
    }
}

/// <summary>Drop into a page: &lt;PageHeader Title="Clients" /&gt;.</summary>
public sealed class PageHeader : ComponentBase
{
    [CascadingParameter] public PageTitleState? State { get; set; }
    [Parameter, EditorRequired] public string Title { get; set; } = "";
    [Parameter] public string? Crumb { get; set; }

    protected override void OnParametersSet() => State?.Set(Title, Crumb);
}
