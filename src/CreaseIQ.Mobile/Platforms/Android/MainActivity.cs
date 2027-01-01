using Android.App;
using Android.Content.PM;
using Microsoft.Maui;
namespace CreaseIQ.Mobile;
[Activity(MainLauncher=true, ConfigurationChanges=ConfigChanges.ScreenSize|ConfigChanges.Orientation|ConfigChanges.UiMode|ConfigChanges.ScreenLayout|ConfigChanges.SmallestScreenSize|ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity { }
