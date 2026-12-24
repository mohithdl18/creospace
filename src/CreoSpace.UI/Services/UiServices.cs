using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;
using MudBlazor.Services;

namespace CreoSpace.UI.Services;

public static class UiServices
{
    /// <summary>
    /// Registers everything the shared UI needs. Hosts (MAUI app, dev preview) supply an ITokenStore.
    /// Session-level services are singletons because a MAUI app has one user per process.
    /// </summary>
    public static IServiceCollection AddCreoSpaceUi(this IServiceCollection services, string apiBaseUrl)
    {
        var api = new ApiOptions { BaseUrl = apiBaseUrl.TrimEnd('/') };
        services.AddSingleton(api);
        services.AddMudServices(o =>
        {
            o.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomRight;
            o.SnackbarConfiguration.VisibleStateDuration = 4000;
            o.SnackbarConfiguration.ShowCloseIcon = true;
        });

        services.AddSingleton(sp => new AuthSession(new HttpClient { BaseAddress = new Uri(api.BaseUrl) }, sp.GetRequiredService<ITokenStore>()));
        services.AddTransient<AuthHeaderHandler>();
        services.AddCreoSpaceClient()
            .ConfigureHttpClient(
                c => c.BaseAddress = new Uri($"{api.BaseUrl}/graphql"),
                b => b.AddHttpMessageHandler<AuthHeaderHandler>());
        services.AddHttpClient(FileUploader.ClientName, c =>
            {
                c.BaseAddress = new Uri(api.BaseUrl);
                c.Timeout = TimeSpan.FromMinutes(30); // large uploads on slow connections
            })
            .AddHttpMessageHandler<AuthHeaderHandler>();
        services.AddSingleton<FileUploader>();
        services.AddSingleton<AppState>();
        services.AddSingleton<RealtimeClient>();
        // Hosts that can update themselves register their own IAppUpdater (the MAUI app on Windows and Android).
        services.TryAddSingleton<IAppUpdater, NoAppUpdater>();
        services.TryAddSingleton<IPhoneNotifications, NoPhoneNotifications>();
        services.AddSingleton<AppUpdateState>();
        return services;
    }
}
