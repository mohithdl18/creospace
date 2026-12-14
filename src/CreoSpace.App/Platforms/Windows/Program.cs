using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace CreoSpace.App.WinUI;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN in the .csproj) so Velopack runs before anything else: it handles
/// install / update / uninstall hooks and finishes applying a downloaded update. The rest mirrors the XAML-generated Main.
/// </summary>
public static class Program
{
    [System.Runtime.InteropServices.DllImport("Microsoft.ui.xaml.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.SafeDirectories)]
    private static extern void XamlCheckProcessRequirements();

    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        XamlCheckProcessRequirements();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        // Same as the code WinUI generates. (The lambda's parameter is unused; `new App()` starts the app.)
        Microsoft.UI.Xaml.Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
