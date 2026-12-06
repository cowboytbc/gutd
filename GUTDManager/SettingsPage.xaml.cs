using GUTDManager.Models;
using GUTDManager.Services;

namespace GUTDManager;

public partial class SettingsPage : ContentPage
{
	private readonly BandBackend _backend;
	private readonly NotificationService _notifications;
	private readonly List<BandTimeZoneOption> _timeZones;
	private BandProfile? _profile;
	private bool _isLoading;

	public SettingsPage()
	{
		var app = Application.Current as App
			?? throw new InvalidOperationException("The application services are not available.");
		_backend = app.BandBackend;
		_notifications = app.NotificationService;
		InitializeComponent();
		_timeZones = BandTimeZones.GetOptions().ToList();
		TimeZonePicker.ItemsSource = _timeZones;
		TimeZonePicker.ItemDisplayBinding = new Binding(nameof(BandTimeZoneOption.Name));
		NotificationStatusLabel.Text = DeviceInfo.Platform == DevicePlatform.WinUI
			? "Windows event reminders require the app to be running. Chat and task push notifications are not available on Windows."
			: _notifications.IsRemotePushConfigured
				? "Event reminders are scheduled on this device. Remote push also requires a deployed Supabase function and Firebase credentials."
				: "Event reminders are scheduled on this device. Remote push requires Firebase setup and is available on Android and iOS.";
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		_isLoading = true;
		try
		{
			_profile = await _backend.GetCurrentProfileAsync();
			TimeZonePicker.SelectedItem = _timeZones
				.FirstOrDefault(zone => string.Equals(zone.Id, _profile.TimeZone, StringComparison.OrdinalIgnoreCase))
				?? _timeZones.FirstOrDefault(zone => zone.Id == BandTimeZones.GetCurrentIanaId());
			NotificationsEnabledSwitch.IsToggled = _profile.NotificationsEnabled;
			EventRemindersSwitch.IsToggled = _profile.NotifyEventReminders;
			ChatNotificationsSwitch.IsToggled = _profile.NotifyChatMessages;
			TaskNotificationsSwitch.IsToggled = _profile.NotifyTaskUpdates;
			UpdateCategorySwitches();
		}
		catch (Exception ex)
		{
			SettingsStatusLabel.Text = $"Could not load settings: {ex.Message}";
		}
		finally
		{
			_isLoading = false;
		}
	}

	private async void OnNotificationsToggled(object? sender, ToggledEventArgs e)
	{
		if (_isLoading)
			return;

		UpdateCategorySwitches();
		if (!e.Value)
			return;

		try
		{
			if (!await _notifications.RequestPermissionAsync())
			{
				NotificationsEnabledSwitch.IsToggled = false;
				UpdateCategorySwitches();
				await DisplayAlertAsync("Notifications disabled", "Allow notifications in your device settings to receive band alerts.", "OK");
			}
		}
		catch (Exception ex)
		{
			NotificationsEnabledSwitch.IsToggled = false;
			UpdateCategorySwitches();
			await DisplayAlertAsync("Could not enable notifications", ex.Message, "OK");
		}
	}

	private async void OnTestNotification(object? sender, EventArgs e)
	{
		try
		{
			if (!NotificationsEnabledSwitch.IsToggled)
			{
				await DisplayAlertAsync("Notifications are off", "Turn on band notifications first.", "OK");
				return;
			}
			if (!await _notifications.AreNotificationsEnabledAsync())
			{
				await DisplayAlertAsync("Notifications are off", "Enable system notifications first.", "OK");
				return;
			}

			await _notifications.ShowTestNotificationAsync();
			SettingsStatusLabel.Text = "Test notification sent.";
		}
		catch (Exception ex)
		{
			SettingsStatusLabel.Text = $"Could not send test notification: {ex.Message}";
		}
	}

	private async void OnSave(object? sender, EventArgs e)
	{
		if (_profile is null)
			return;

		if (TimeZonePicker.SelectedItem is not BandTimeZoneOption selectedTimeZone)
		{
			SettingsStatusLabel.Text = "Select a time zone.";
			return;
		}

		try
		{
			_profile.TimeZone = selectedTimeZone.Id;
			_profile.NotificationsEnabled = NotificationsEnabledSwitch.IsToggled;
			_profile.NotifyEventReminders = EventRemindersSwitch.IsToggled;
			_profile.NotifyChatMessages = ChatNotificationsSwitch.IsToggled;
			_profile.NotifyTaskUpdates = TaskNotificationsSwitch.IsToggled;
			_profile = await _backend.UpdateNotificationSettingsAsync(_profile);
			try
			{
				await _notifications.SyncRemotePushTokenAsync(_profile.NotificationsEnabled);
			}
			catch (Exception ex)
			{
				SettingsStatusLabel.Text = $"Settings were saved, but remote push registration failed: {ex.Message}";
				return;
			}

			try
			{
				await _notifications.RefreshEventRemindersAsync(_profile);
			}
			catch (Exception ex)
			{
				SettingsStatusLabel.Text = $"Settings were saved, but event reminders could not be scheduled: {ex.Message}";
				return;
			}
			await Navigation.PopModalAsync();
		}
		catch (Exception ex)
		{
			SettingsStatusLabel.Text = $"Could not save settings: {ex.Message}";
		}
	}

	private async void OnCancel(object? sender, EventArgs e) =>
		await Navigation.PopModalAsync();

	private void UpdateCategorySwitches()
	{
		var isEnabled = NotificationsEnabledSwitch.IsToggled;
		EventRemindersSwitch.IsEnabled = isEnabled;
		ChatNotificationsSwitch.IsEnabled = isEnabled && _notifications.IsRemotePushConfigured;
		TaskNotificationsSwitch.IsEnabled = isEnabled && _notifications.IsRemotePushConfigured;
		NotificationsStateLabel.Text = isEnabled ? "On" : "Off";
		EventRemindersStateLabel.Text = isEnabled ? (EventRemindersSwitch.IsToggled ? "On" : "Off") : "Turn on band notifications first";
		ChatNotificationsStateLabel.Text = GetRemoteState(ChatNotificationsSwitch, isEnabled);
		TaskNotificationsStateLabel.Text = GetRemoteState(TaskNotificationsSwitch, isEnabled);
	}

	private void OnCategoryToggled(object? sender, ToggledEventArgs e) => UpdateCategorySwitches();

	private string GetRemoteState(Switch setting, bool isEnabled) =>
		!_notifications.IsRemotePushConfigured ? "Not available on this device"
		: !isEnabled ? "Turn on band notifications first"
		: setting.IsToggled ? "On" : "Off";
}
