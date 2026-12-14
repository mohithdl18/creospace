using CreoSpace.DevHost.Components;
using CreoSpace.UI.Services;

// Development preview: renders the same Razor UI the MAUI app uses, in a desktop browser, against a local API.
// Session services are singletons (one user per MAUI process), so use one browser tab at a time here.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<ITokenStore, MemoryTokenStore>();
builder.Services.AddCreoSpaceUi(builder.Configuration["ApiBaseUrl"] ?? "http://localhost:5199");

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(CreoSpace.UI.CreoApp).Assembly);
app.Run();
