using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
#if FIREBASE_ANDROID
using Plugin.Firebase.CloudMessaging;
#endif

namespace GUTDManager;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
#if FIREBASE_ANDROID
		CreatePushNotificationChannel();
		HandleNotificationIntent(Intent);
#endif
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
#if FIREBASE_ANDROID
		HandleNotificationIntent(intent);
#endif
	}

#if FIREBASE_ANDROID
	private static void HandleNotificationIntent(Intent? intent)
	{
		if (intent?.HasExtra(FirebaseCloudMessagingImplementation.IntentKeyFCMNotification) == true)
			FirebaseCloudMessagingImplementation.OnNewIntent(intent);
	}

	private void CreatePushNotificationChannel()
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.O)
			return;

		var channelId = $"{PackageName}.general";
		var notificationManager = (NotificationManager)GetSystemService(NotificationService)!;
		notificationManager.CreateNotificationChannel(new NotificationChannel(
			channelId,
			"General",
			NotificationImportance.Default));
		FirebaseCloudMessagingImplementation.ChannelId = channelId;
	}
#endif
}
