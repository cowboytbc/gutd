using System.Security.Cryptography;
using System.Text;
using GUTDManager.Models;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
#if FIREBASE_ANDROID || FIREBASE_IOS
using Plugin.Firebase.CloudMessaging;
#endif

namespace GUTDManager.Services;

public sealed class NotificationService(BandBackend backend)
{
	private const string ScheduledIdsPreference = "stagefolio_event_reminder_ids";
	private const int TestNotificationId = 978431;
	private static readonly short[] ReminderOffsets = [7, 4, 1, 0];

#if FIREBASE_ANDROID || FIREBASE_IOS
	public bool IsRemotePushConfigured => true;
#else
	public bool IsRemotePushConfigured => false;
#endif

	public async Task<bool> RequestPermissionAsync()
	{
#if WINDOWS
		return await LocalNotificationCenter.Current.AreNotificationsEnabled();
#else
		return await LocalNotificationCenter.Current.RequestNotificationPermission();
#endif
	}

	public async Task<bool> AreNotificationsEnabledAsync() =>
		await LocalNotificationCenter.Current.AreNotificationsEnabled();

	public async Task ShowTestNotificationAsync()
	{
		var shown = await LocalNotificationCenter.Current.Show(new NotificationRequest
		{
			NotificationId = TestNotificationId,
			Title = "GIVE US THIS DAY notifications are on",
			Description = "Your device can display band reminders."
		});
		if (!shown)
			throw new InvalidOperationException("Windows or the device did not accept the test notification.");
	}

	public async Task SyncRemotePushTokenAsync(bool enabled)
	{
		var savedToken = Preferences.Default.Get("stagefolio_push_token", string.Empty);
#if FIREBASE_ANDROID || FIREBASE_IOS
		if (!enabled)
		{
			if (!string.IsNullOrWhiteSpace(savedToken))
				await backend.RemovePushTokenAsync(savedToken);
			Preferences.Default.Remove("stagefolio_push_token");
			return;
		}

		var token = await CrossFirebaseCloudMessaging.Current.GetTokenAsync();
		if (string.IsNullOrWhiteSpace(token))
			throw new InvalidOperationException("Firebase did not return a device push token.");

		await backend.SavePushTokenAsync(token, DeviceInfo.Platform.ToString().ToLowerInvariant());
		Preferences.Default.Set("stagefolio_push_token", token);
#else
		if (!enabled)
			Preferences.Default.Remove("stagefolio_push_token");
#endif
	}

	public async Task RefreshEventRemindersAsync(BandProfile profile)
	{
		CancelEventReminders();

		if (!profile.NotificationsEnabled || !profile.NotifyEventReminders)
			return;

		if (!await AreNotificationsEnabledAsync())
			return;

		if (await backend.GetCurrentBandIdAsync() is null)
			return;

		var events = await backend.LoadUpcomingReminderEventsAsync();
		var timeZone = BandTimeZones.Resolve(profile.TimeZone);
		var now = DateTimeOffset.UtcNow;
		var scheduledIds = new List<int>();
		var usesAppleNotificationLimit = DeviceInfo.Platform == DevicePlatform.iOS
			|| DeviceInfo.Platform == DevicePlatform.MacCatalyst;
		var eventsToSchedule = usesAppleNotificationLimit
			? events.Take(16)
			: events;

		foreach (var item in eventsToSchedule)
		{
			var eventStart = BandTimeZones.ToUserLocal(item.StartsAt, profile.TimeZone);
			foreach (var daysBefore in ReminderOffsets)
			{
				var reminderTime = GetReminderTime(eventStart, daysBefore);
				var utcReminderTime = TimeZoneInfo.ConvertTimeToUtc(reminderTime, timeZone);
				var notifyAt = new DateTimeOffset(utcReminderTime, TimeSpan.Zero);
				if (notifyAt <= now)
					continue;

				var notificationId = GetNotificationId(item.Id, daysBefore);
				var scheduled = await LocalNotificationCenter.Current.Show(new NotificationRequest
				{
					NotificationId = notificationId,
					Title = GetReminderTitle(daysBefore, item.EventType),
					Description = GetReminderDescription(item),
					Schedule = new NotificationRequestSchedule
					{
						NotifyTime = notifyAt
					}
				});
				if (!scheduled)
					throw new InvalidOperationException("The device did not accept an event reminder.");
				scheduledIds.Add(notificationId);
				Preferences.Default.Set(ScheduledIdsPreference, string.Join(",", scheduledIds));
			}
		}

		Preferences.Default.Set(ScheduledIdsPreference, string.Join(",", scheduledIds));
	}

	public void CancelEventReminders() => CancelPreviouslyScheduledReminders();

	private static DateTime GetReminderTime(DateTime eventStart, short daysBefore)
	{
		var reminderDate = eventStart.Date.AddDays(-daysBefore);
		var reminderTime = daysBefore == 0 && eventStart.TimeOfDay < TimeSpan.FromHours(9)
			? eventStart.TimeOfDay
			: TimeSpan.FromHours(9);
		return DateTime.SpecifyKind(reminderDate.Add(reminderTime), DateTimeKind.Unspecified);
	}

	private static string GetReminderTitle(short daysBefore, string eventType)
	{
		var kind = eventType == "show" ? "Show" : "Event";
		var countdown = daysBefore switch
		{
			7 => "in 7 days",
			4 => "in 4 days",
			1 => "tomorrow",
			_ => "today"
		};
		return $"{kind} {countdown}";
	}

	private static string GetReminderDescription(BandEvent item)
	{
		var location = string.IsNullOrWhiteSpace(item.Location) ? string.Empty : $" - {item.Location}";
		return $"{item.Title}{location}";
	}

	private static int GetNotificationId(Guid eventId, short daysBefore)
	{
		var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{eventId:N}:{daysBefore}"));
		return (int)(BitConverter.ToUInt32(bytes, 0) & 0x7FFFFFFF) + 1;
	}

	private static void CancelPreviouslyScheduledReminders()
	{
		var savedIds = Preferences.Default.Get(ScheduledIdsPreference, string.Empty);
		if (!string.IsNullOrWhiteSpace(savedIds))
		{
			var ids = savedIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
				.Select(id => int.TryParse(id, out var parsed) ? parsed : 0)
				.Where(id => id > 0)
				.ToArray();
			if (ids.Length > 0)
				LocalNotificationCenter.Current.Cancel(ids);
		}

		Preferences.Default.Set(ScheduledIdsPreference, string.Empty);
	}
}
