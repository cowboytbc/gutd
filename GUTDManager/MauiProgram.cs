using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.LifecycleEvents;
using GUTDManager.Services;
using Plugin.LocalNotification;
#if FIREBASE_ANDROID || FIREBASE_IOS
using Plugin.Firebase.CloudMessaging;
#endif
#if FIREBASE_ANDROID
using Plugin.Firebase.Core.Platforms.Android;
#elif FIREBASE_IOS
using Plugin.Firebase.Core.Platforms.iOS;
#endif

namespace GUTDManager;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseMauiCommunityToolkitMediaElement()
			.UseLocalNotification()
			.Services.AddSingleton<BandBackend>();
		builder.Services.AddSingleton<NotificationService>();
		builder.Services.AddTransient<FeaturePage>();
		builder.Services.AddLogging(logging =>
		{
			logging.AddDebug();
		});

		builder
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
				fonts.AddFont("Rajdhani-Medium.ttf", "RajdhaniMedium");
			});

#if FIREBASE_ANDROID
		builder.ConfigureLifecycleEvents(events =>
			events.AddAndroid(android => android.OnCreate((activity, _) =>
				CrossFirebase.Initialize(activity, () => Platform.CurrentActivity ?? activity))));
#elif FIREBASE_IOS
		builder.ConfigureLifecycleEvents(events =>
			events.AddiOS(ios => ios.WillFinishLaunching((_, _) =>
			{
				CrossFirebase.Initialize();
				FirebaseCloudMessagingImplementation.Initialize();
				return false;
			})));
#endif

		return builder.Build();
	}
}
