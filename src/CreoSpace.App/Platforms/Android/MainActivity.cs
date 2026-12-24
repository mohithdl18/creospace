using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace CreoSpace.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AndroidPhoneNotifications.EnsureChannel(this);
        AndroidPhoneNotifications.HandleIntent(Intent); // opened by tapping a notification
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        AndroidPhoneNotifications.HandleIntent(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        AndroidPhoneNotifications.IsVisible = true;
    }

    protected override void OnPause()
    {
        AndroidPhoneNotifications.IsVisible = false;
        base.OnPause();
    }
}
