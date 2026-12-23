// OpenBVE VR (Quest): the app's one activity. It starts the OpenXR loop on its own thread; the headset shows that.
using Android.Content;
using Android.Content.PM;

namespace OpenBveVr.Quest
{
	[Activity(Label = "@string/app_name", MainLauncher = false, Exported = true, LaunchMode = LaunchMode.SingleTask,
		ScreenOrientation = ScreenOrientation.Landscape, ResizeableActivity = false,
		ConfigurationChanges = ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation |
			ConfigChanges.Orientation | ConfigChanges.ScreenLayout | ConfigChanges.ScreenSize | ConfigChanges.UiMode,
		Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen")]
	[IntentFilter(new[] { Intent.ActionMain }, Categories = new[] { Intent.CategoryLauncher, "com.oculus.intent.category.VR" })]
	public class MainActivity : Activity
	{
		private XrApp app;

		protected override void OnCreate(Bundle savedInstanceState)
		{
			base.OnCreate(savedInstanceState);
			// the route pack: put it there with  adb push route.obvrpack /sdcard/Android/data/org.openbvevr.quest/files/
			string folder = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir.AbsolutePath;
			app = new XrApp(this, folder);
			app.Start();
		}

		protected override void OnDestroy()
		{
			app?.Stop();
			base.OnDestroy();
		}
	}
}
