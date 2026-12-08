using System.Collections.ObjectModel;
using GUTDManager.Models;
using GUTDManager.Services;

namespace GUTDManager;

[QueryProperty(nameof(SectionTitle), "title")]
public partial class FeaturePage : ContentPage
{
	private readonly ObservableCollection<string> _items = new();
	private readonly ObservableCollection<BandMessage> _messages = new();
	private readonly ObservableCollection<BandEvent> _events = new();
	private readonly ObservableCollection<BandEvent> _selectedDayEvents = new();
	private readonly ObservableCollection<BandEvent> _shows = new();
	private readonly ObservableCollection<BandContact> _contacts = new();
	private readonly ObservableCollection<BandFile> _files = new();
	private readonly List<BandFile> _allFiles = new();
	private readonly List<string> _recordingFolderPaths = new();
	private readonly ObservableCollection<BandSong> _songs = new();
	private readonly ObservableCollection<BandSetlistViewModel> _setlists = new();
	private readonly ObservableCollection<BandEvent> _setlistShows = new();
	private readonly ObservableCollection<BandTask> _tasks = new();
	private readonly ObservableCollection<BandManagerSource> _managerSources = new();
	private readonly List<BandMessage> _pendingMessages = new();
	private readonly BandBackend _backend;
	private readonly NotificationService _notifications;
	private readonly SemaphoreSlim _videoPreviewGate = new(2, 2);
	private readonly Dictionary<Guid, Task<byte[]>> _videoPreviews = new();
	private CancellationTokenSource? _previewCancellation;
	private IDispatcherTimer? _calendarTodayTimer;
	private BandProfile? _currentProfile;
	private string _userTimeZoneId = BandTimeZones.GetCurrentIanaId();
	private DateTime _displayedMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
	private DateTime _selectedCalendarDate = DateTime.Today.Date;
	private DateTime _renderedCalendarToday;
	private bool _isLoadingMessages;
	private bool _hasBand;
	private bool _isOpeningFile;

	private static readonly (string Label, string Value)[] LibraryCategories =
	[
		("Photos", "photos"),
		("Videos", "videos"),
		("Music", "music"),
		("Recording Sessions", "recording_sessions"),
		("Backing Tracks", "backing_tracks")
	];

	public FeaturePage()
	{
		_backend = (Application.Current as App)?.BandBackend
			?? throw new InvalidOperationException("The band backend service is not registered.");
		_notifications = (Application.Current as App)?.NotificationService
			?? throw new InvalidOperationException("The notification service is not registered.");
		InitializeComponent();
		ItemsView.ItemsSource = _items;
		MessagesView.ItemsSource = _messages;
		SelectedDayEventsView.ItemsSource = _selectedDayEvents;
		ShowsView.ItemsSource = _shows;
		ContactsView.ItemsSource = _contacts;
		FilesView.ItemsSource = _files;
		SongsView.ItemsSource = _songs;
		SetlistsView.ItemsSource = _setlists;
		TasksView.ItemsSource = _tasks;
		BindableLayout.SetItemsSource(ManagerSourcesLayout, _managerSources);
		ShowBookingStatusPicker.ItemsSource = new[] { "planned", "hold", "confirmed", "completed", "cancelled" };
		ShowBookingStatusPicker.SelectedItem = "planned";
		ContactCategoryPicker.ItemsSource = new[] { "venue", "promoter", "festival", "media", "other" };
		ContactCategoryPicker.SelectedItem = "venue";
		SetlistPicker.ItemDisplayBinding = new Binding(nameof(BandSetlistViewModel.Title));
		SetlistSongPicker.ItemDisplayBinding = new Binding(nameof(BandSong.Title));
		SetlistShowPicker.ItemDisplayBinding = new Binding(nameof(BandEvent.Title));
		LibraryCategoryPicker.ItemsSource = LibraryCategories.Select(category => category.Label).ToArray();
		LibraryCategoryPicker.SelectedIndex = 0;
		EventTimePicker.Time = new TimeSpan(19, 0, 0);
	}

	private async Task RefreshEventRemindersAsync()
	{
		_currentProfile ??= await _backend.GetCurrentProfileAsync();
		await _notifications.RefreshEventRemindersAsync(_currentProfile);
	}

	protected override async void OnAppearing()
	{
		_previewCancellation = new CancellationTokenSource();
		if (IsCalendar)
		{
			_calendarTodayTimer ??= Dispatcher.CreateTimer();
			_calendarTodayTimer.Interval = TimeSpan.FromMinutes(1);
			_calendarTodayTimer.Tick -= OnCalendarTodayTick;
			_calendarTodayTimer.Tick += OnCalendarTodayTick;
			_calendarTodayTimer.Start();
		}
		_backend.MessageReceived -= OnMessageReceived;
		_backend.MessageReceived += OnMessageReceived;
		base.OnAppearing();
		TitleLabel.Text = _sectionTitle ?? base.Title;
		UpdateSectionVisibility();
		if (!IsChat && !IsCalendar && !IsShows && !IsContacts && !IsFiles && !IsMusic && !IsTasks && !IsManager)
			return;

		try
		{
			await _backend.InitializeAsync();
			if (_backend.IsSignedIn)
			{
				_currentProfile = await _backend.GetCurrentProfileAsync();
				if (!string.Equals(_userTimeZoneId, _currentProfile.TimeZone, StringComparison.OrdinalIgnoreCase))
				{
					_userTimeZoneId = _currentProfile.TimeZone;
					var today = BandTimeZones.Today(_userTimeZoneId);
					_displayedMonth = new DateTime(today.Year, today.Month, 1);
					_selectedCalendarDate = today;
					ShowDatePicker.Date = today;
				}
			}
			if (IsChat)
			{
				await UpdateChatStateAsync();
				return;
			}

			_hasBand = _backend.IsSignedIn && await _backend.GetCurrentBandIdAsync() is not null;
			UpdateSectionVisibility();
			if (IsCalendar && _hasBand)
				await LoadEventsAsync();
			else if (IsShows && _hasBand)
			{
				await LoadContactsAsync();
				await LoadShowsAsync();
			}
			else if (IsContacts && _hasBand)
				await LoadContactsAsync();
			else if (IsFiles && _hasBand)
				await LoadFilesAsync();
			else if (IsMusic && _hasBand)
				await LoadMusicAsync();
			else if (IsTasks && _hasBand)
				await LoadTasksAsync();
		}
		catch (Exception ex)
		{
			SignInRequiredPanel.IsVisible = true;
			WorkspaceStatusLabel.Text = $"Backend request failed: {ex.Message}";
		}
	}

	protected override void OnDisappearing()
	{
		_calendarTodayTimer?.Stop();
		_previewCancellation?.Cancel();
		_previewCancellation?.Dispose();
		_previewCancellation = null;
		_videoPreviews.Clear();
		_backend.MessageReceived -= OnMessageReceived;
		base.OnDisappearing();
	}

	private string? _sectionTitle;
	public string? SectionTitle
	{
		get => _sectionTitle;
		set
		{
			_sectionTitle = Uri.UnescapeDataString(value ?? "Workspace");
			TitleLabel.Text = _sectionTitle;
			UpdateSectionVisibility();
		}
	}

	private string CurrentSection => _sectionTitle ?? base.Title;
	private bool IsChat => string.Equals(CurrentSection, "Chat", StringComparison.OrdinalIgnoreCase);
	private bool IsCalendar => string.Equals(CurrentSection, "Calendar", StringComparison.OrdinalIgnoreCase);
	private bool IsShows => string.Equals(CurrentSection, "Shows", StringComparison.OrdinalIgnoreCase);
	private bool IsContacts => string.Equals(CurrentSection, "Contacts", StringComparison.OrdinalIgnoreCase);
	private bool IsFiles =>
		string.Equals(CurrentSection, "Vault", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(CurrentSection, "Library", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(CurrentSection, "Files & Media", StringComparison.OrdinalIgnoreCase);
	private bool IsMusic => string.Equals(CurrentSection, "Songs & Setlists", StringComparison.OrdinalIgnoreCase);
	private bool IsTasks => string.Equals(CurrentSection, "Tasks", StringComparison.OrdinalIgnoreCase);
	private bool IsManager => string.Equals(CurrentSection, "AI Manager", StringComparison.OrdinalIgnoreCase);

	private void UpdateSectionVisibility()
	{
		var chat = IsChat;
		var calendar = IsCalendar;
		var shows = IsShows;
		var contacts = IsContacts;
		var files = IsFiles;
		var music = IsMusic;
		var tasks = IsTasks;
		var manager = IsManager;
		var dataSection = calendar || shows || contacts || files || music || tasks || manager;
		ItemsView.IsVisible = !chat && !dataSection;
		ItemEntryPanel.IsVisible = !chat && !dataSection;
		AuthPanel.IsVisible = chat && !_backend.IsSignedIn;
		SetupPanel.IsVisible = chat && _backend.IsSignedIn && !_hasBand;
		ChatPanel.IsVisible = chat && _backend.IsSignedIn && _hasBand;
		CalendarPanel.IsVisible = calendar && _backend.IsSignedIn && _hasBand;
		ShowsPanel.IsVisible = shows && _backend.IsSignedIn && _hasBand;
		ContactsPanel.IsVisible = contacts && _backend.IsSignedIn && _hasBand;
		FilesPanel.IsVisible = files && _backend.IsSignedIn && _hasBand;
		MusicPanel.IsVisible = music && _backend.IsSignedIn && _hasBand;
		TasksPanel.IsVisible = tasks && _backend.IsSignedIn && _hasBand;
		ManagerPanel.IsVisible = manager && _backend.IsSignedIn && _hasBand;
		SignInRequiredPanel.IsVisible = dataSection && (!_backend.IsSignedIn || !_hasBand);
	}

	private void OnAddItem(object? sender, EventArgs e)
	{
		if (string.IsNullOrWhiteSpace(NewItemEntry.Text))
			return;

		_items.Add(NewItemEntry.Text.Trim());
		NewItemEntry.Text = string.Empty;
	}

	private async void OnSignIn(object? sender, EventArgs e)
	{
		await AuthenticateAsync(signUp: false);
	}

	private async void OnSignUp(object? sender, EventArgs e)
	{
		await AuthenticateAsync(signUp: true);
	}

	private async Task AuthenticateAsync(bool signUp)
	{
		var email = EmailEntry.Text?.Trim() ?? string.Empty;
		var password = PasswordEntry.Text ?? string.Empty;
		if (string.IsNullOrWhiteSpace(email) || password.Length < 6)
		{
			AuthStatusLabel.Text = "Enter your email and a password of at least 6 characters.";
			return;
		}

		try
		{
			if (signUp)
			{
				await _backend.SignUpAsync(email, password);
				AuthStatusLabel.Text = "Account created. If email confirmation is enabled, verify your email, then return here to sign in.";
				if (!_backend.IsSignedIn)
					return;
			}
			else
			{
				await _backend.SignInAsync(email, password);
			}

			await UpdateChatStateAsync();
		}
		catch (Exception ex)
		{
			AuthStatusLabel.Text = ex.Message;
		}
	}

	private async Task UpdateChatStateAsync()
	{
		if (!_backend.IsSignedIn)
		{
			_hasBand = false;
			UpdateSectionVisibility();
			return;
		}

		_hasBand = await _backend.GetCurrentBandIdAsync() is not null;
		UpdateSectionVisibility();
		if (!_hasBand)
		{
			_messages.Clear();
			_pendingMessages.Clear();
			return;
		}

		_isLoadingMessages = true;
		try
		{
			await _backend.SubscribeToMessagesAsync();
			var messages = await _backend.LoadMessagesAsync();
			_messages.Clear();
			foreach (var message in messages
				.Concat(_pendingMessages)
				.GroupBy(item => item.Id)
				.Select(group => group.First())
				.OrderBy(item => item.CreatedAt)
				.ThenBy(item => item.Id))
			{
				_messages.Add(message);
			}

			_pendingMessages.Clear();
		}
		finally
		{
			_isLoadingMessages = false;
		}
	}

	private async Task LoadEventsAsync()
	{
		var events = await _backend.LoadEventsAsync();
		foreach (var item in events)
			item.StartsAt = BandTimeZones.ToUserLocal(item.StartsAt, _userTimeZoneId);
		_events.Clear();
		foreach (var item in events)
			_events.Add(item);
		RenderCalendar();
	}

	private async Task LoadShowsAsync()
	{
		var shows = await _backend.LoadEventsAsync("show");
		foreach (var item in shows)
			item.StartsAt = BandTimeZones.ToUserLocal(item.StartsAt, _userTimeZoneId);
		_shows.Clear();
		foreach (var item in shows)
			_shows.Add(item);
	}

	private async Task LoadContactsAsync()
	{
		var contacts = await _backend.LoadContactsAsync();
		_contacts.Clear();
		foreach (var contact in contacts)
			_contacts.Add(contact);
		ShowPromoterPicker.ItemsSource = contacts;
		ShowPromoterPicker.ItemDisplayBinding = new Binding(nameof(BandContact.Name));
	}

	private async Task LoadFilesAsync()
	{
		var files = await _backend.LoadFilesAsync();
		var canDelete = await _backend.IsCurrentBandManagerAsync();
		foreach (var file in files)
			file.CanDelete = canDelete;
		_allFiles.Clear();
		_allFiles.AddRange(files);
		UpdateRecordingFolderChoices();
		UpdateVisibleFiles();
	}

	private void UpdateRecordingFolderChoices()
	{
		var selectedFolder = RecordingFolderPicker.SelectedIndex > 0 && RecordingFolderPicker.SelectedIndex <= _recordingFolderPaths.Count
			? _recordingFolderPaths[RecordingFolderPicker.SelectedIndex - 1] : null;
		_recordingFolderPaths.Clear();
		_recordingFolderPaths.AddRange(_allFiles.Where(file => file.Category == "recording_sessions" && !string.IsNullOrEmpty(file.FolderPath))
			.Select(file => file.FolderPath).Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal));
		RecordingFolderPicker.ItemsSource = new[] { "All folders" }.Concat(_recordingFolderPaths).ToArray();
		RecordingFolderPicker.SelectedIndex = selectedFolder is null ? 0 : Math.Max(0, _recordingFolderPaths.IndexOf(selectedFolder) + 1);
		UpdateVisibleFiles();
	}

	private void OnLibraryCategoryChanged(object? sender, EventArgs e)
	{
		var isRecordings = LibraryCategoryPicker.SelectedIndex >= 0
			&& LibraryCategories[LibraryCategoryPicker.SelectedIndex].Value == "recording_sessions";
#if WINDOWS
		UploadFolderButton.IsVisible = isRecordings;
#endif
		RecordingFolderPicker.IsVisible = isRecordings;
		UpdateVisibleFiles();
	}

	private void OnRecordingFolderChanged(object? sender, EventArgs e) => UpdateVisibleFiles();

	private void UpdateVisibleFiles()
	{
		if (LibraryCategoryPicker.SelectedIndex < 0)
			return;

		var category = LibraryCategories[LibraryCategoryPicker.SelectedIndex].Value;
		var selectedIndex = RecordingFolderPicker.SelectedIndex;
		var folder = category == "recording_sessions" && selectedIndex > 0 && selectedIndex <= _recordingFolderPaths.Count
			? _recordingFolderPaths[selectedIndex - 1] : null;
		_files.Clear();
		foreach (var file in _allFiles.Where(file => string.Equals(file.Category, category, StringComparison.OrdinalIgnoreCase)
			&& (folder is null || file.FolderPath == folder)))
			_files.Add(file);
	}

	private async void OnFilePreviewBindingContextChanged(object? sender, EventArgs e)
	{
		if (sender is not Image image)
			return;

		image.Source = null;
		if (image.BindingContext is not BandFile file || !file.HasPreview || _previewCancellation is null)
			return;

		var cancellationToken = _previewCancellation.Token;
		try
		{
			ImageSource source;
			if (file.Category == "photos")
			{
				var url = await _backend.CreateSignedBandFileUrlAsync(file.StoragePath, file.StorageProvider);
				source = ImageSource.FromUri(new Uri(url));
			}
			else
			{
				if (!_videoPreviews.TryGetValue(file.Id, out var previewTask))
				{
					previewTask = LoadVideoPreviewAsync(file, cancellationToken);
					_videoPreviews[file.Id] = previewTask;
				}
				var bytes = await previewTask;
				source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
			}

			if (!cancellationToken.IsCancellationRequested && ReferenceEquals(image.BindingContext, file))
				image.Source = source;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			_videoPreviews.Remove(file.Id);
			FilesStatusLabel.Text = $"Could not load preview for {file.FileName}: {ex.Message}";
		}
	}

	private async Task<byte[]> LoadVideoPreviewAsync(BandFile file, CancellationToken cancellationToken)
	{
		await _videoPreviewGate.WaitAsync(cancellationToken);
		try
		{
			var url = await _backend.CreateSignedBandFileUrlAsync(file.StoragePath, file.StorageProvider);
			cancellationToken.ThrowIfCancellationRequested();
			return await VideoPreviewService.CreateAsync(url, file.FileName, cancellationToken);
		}
		finally
		{
			_videoPreviewGate.Release();
		}
	}

	private void RenderCalendar()
	{
		CalendarMonthLabel.Text = _displayedMonth.ToString("MMMM yyyy");
		SelectedCalendarDateLabel.Text = _selectedCalendarDate.ToString("dddd, MMMM d");
		_selectedDayEvents.Clear();
		foreach (var item in _events.Where(item => GetCalendarLocalStart(item).Date == _selectedCalendarDate))
			_selectedDayEvents.Add(item);

		CalendarDaysGrid.Children.Clear();
		var firstDay = new DateTime(_displayedMonth.Year, _displayedMonth.Month, 1);
		var firstColumn = ((int)firstDay.DayOfWeek + 6) % 7;
		var surfaceColor = (Color)Application.Current!.Resources["Surface"];
		var accentColor = (Color)Application.Current.Resources["Steel"];
		var eventColor = (Color)Application.Current.Resources["CalendarEvent"];
		var todayColor = (Color)Application.Current.Resources["CalendarToday"];
		var borderColor = (Color)Application.Current.Resources["BorderSubtle"];
		var selectedTextColor = (Color)Application.Current.Resources["AppBackground"];
		var today = BandTimeZones.Today(_userTimeZoneId);
		_renderedCalendarToday = today;

		for (var day = 1; day <= DateTime.DaysInMonth(_displayedMonth.Year, _displayedMonth.Month); day++)
		{
			var date = new DateTime(_displayedMonth.Year, _displayedMonth.Month, day);
			var hasEvents = _events.Any(item => GetCalendarLocalStart(item).Date == date);
			var isSelected = date == _selectedCalendarDate;
			var isToday = date == today;
			var button = new Button
			{
				Text = day.ToString(),
				FontSize = 12,
				Padding = 0,
				HeightRequest = 46,
				CornerRadius = 8,
				BackgroundColor = isToday ? todayColor : hasEvents ? eventColor : isSelected ? accentColor : surfaceColor,
				BorderColor = isSelected ? Colors.White : borderColor,
				BorderWidth = isSelected ? 2 : 1,
				TextColor = isToday ? selectedTextColor : hasEvents ? Colors.White : isSelected ? selectedTextColor : Colors.White,
				FontAttributes = isToday ? FontAttributes.Bold : FontAttributes.None,
				BindingContext = date
			};

			button.Clicked += OnCalendarDaySelected;
			var cell = firstColumn + day - 1;
			SemanticProperties.SetDescription(button, $"{date:D}{(isToday ? ", today" : string.Empty)}{(hasEvents ? ", has events" : string.Empty)}{(isSelected ? ", selected" : string.Empty)}");
			View dayView = button;
			if (isToday && hasEvents)
			{
				var container = new Grid();
				container.Children.Add(button);
				container.Children.Add(new BoxView
				{
					Color = eventColor,
					WidthRequest = 7,
					HeightRequest = 7,
					CornerRadius = 4,
					HorizontalOptions = LayoutOptions.End,
					VerticalOptions = LayoutOptions.End,
					Margin = 5,
					InputTransparent = true
				});
				dayView = container;
			}
			CalendarDaysGrid.Children.Add(dayView);
			Grid.SetColumn(dayView, cell % 7);
			Grid.SetRow(dayView, cell / 7);
		}
	}

	private void OnCalendarTodayTick(object? sender, EventArgs e)
	{
		if (_hasBand && BandTimeZones.Today(_userTimeZoneId) != _renderedCalendarToday)
			RenderCalendar();
	}

	private void OnCalendarDaySelected(object? sender, EventArgs e)
	{
		if (sender is Button { BindingContext: DateTime date })
		{
			_selectedCalendarDate = date;
			RenderCalendar();
		}
	}

	private void OnPreviousCalendarMonth(object? sender, EventArgs e)
	{
		_displayedMonth = _displayedMonth.AddMonths(-1);
		_selectedCalendarDate = _displayedMonth;
		RenderCalendar();
	}

	private void OnNextCalendarMonth(object? sender, EventArgs e)
	{
		_displayedMonth = _displayedMonth.AddMonths(1);
		_selectedCalendarDate = _displayedMonth;
		RenderCalendar();
	}

	private static DateTime GetCalendarLocalStart(BandEvent item) => item.StartsAt;

	private async Task LoadMusicAsync()
	{
		var songs = await _backend.LoadSongsAsync();
		_songs.Clear();
		foreach (var song in songs)
			_songs.Add(song);

		var shows = await _backend.LoadEventsAsync("show");
		_setlistShows.Clear();
		foreach (var show in shows)
			_setlistShows.Add(show);

		var setlists = await _backend.LoadSetlistsAsync(songs, shows);
		_setlists.Clear();
		foreach (var setlist in setlists)
			_setlists.Add(setlist);

		SetlistSongPicker.ItemsSource = songs;
		SetlistShowPicker.ItemsSource = shows;
		SetlistPicker.ItemsSource = setlists;
	}

	private async Task LoadTasksAsync()
	{
		var tasks = await _backend.LoadTasksAsync();
		_tasks.Clear();
		foreach (var item in tasks)
			_tasks.Add(item);
	}

	private async void OnAddEvent(object? sender, EventArgs e)
	{
		var title = EventTitleEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title))
			return;

		try
		{
			var localStart = _selectedCalendarDate.Date + (EventTimePicker.Time ?? TimeSpan.Zero);
			var startsAt = BandTimeZones.ToUtc(localStart, _userTimeZoneId);
			await _backend.CreateEventAsync(title, startsAt, EventLocationEntry.Text ?? string.Empty, _userTimeZoneId);
			EventTitleEntry.Text = string.Empty;
			EventLocationEntry.Text = string.Empty;
			await LoadEventsAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not save event", ex.Message, "OK");
			return;
		}

		try
		{
			await RefreshEventRemindersAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Event saved, reminders unavailable", ex.Message, "OK");
		}
	}

	private async void OnDeleteEvent(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: BandEvent item } button)
			return;
		if (!await DisplayAlertAsync("Delete event?", $"Delete {item.Title} for the whole band?", "Delete", "Cancel"))
			return;
		button.IsEnabled = false;
		try
		{
			await _backend.DeleteEventAsync(item.Id);
			_events.Remove(item);
			RenderCalendar();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not delete event", ex.Message, "OK");
			return;
		}
		finally
		{
			button.IsEnabled = true;
		}
		try
		{
			await RefreshEventRemindersAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Event deleted, reminders unavailable", ex.Message, "OK");
		}
	}

	private async void OnAddShow(object? sender, EventArgs e)
	{
		var title = ShowTitleEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title))
		{
			await DisplayAlertAsync("Show name required", "Enter a name for the show.", "OK");
			return;
		}

		try
		{
			var localStart = (ShowDatePicker.Date ?? BandTimeZones.Today(_userTimeZoneId)).Date
				+ (ShowTimePicker.Time ?? TimeSpan.Zero);
			var startsAt = BandTimeZones.ToUtc(localStart, _userTimeZoneId);
			var promoter = ShowPromoterPicker.SelectedItem as BandContact;
			await _backend.CreateShowAsync(
				title,
				startsAt,
				ShowVenueEntry.Text ?? string.Empty,
				ShowBookingStatusPicker.SelectedItem?.ToString() ?? "planned",
				promoter?.Id,
				ShowTicketUrlEntry.Text ?? string.Empty,
				_userTimeZoneId);
			ShowTitleEntry.Text = string.Empty;
			ShowVenueEntry.Text = string.Empty;
			ShowTicketUrlEntry.Text = string.Empty;
			await LoadShowsAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not save show", ex.Message, "OK");
			return;
		}

		try
		{
			await RefreshEventRemindersAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Show saved, reminders unavailable", ex.Message, "OK");
		}
	}

	private async void OnAddContact(object? sender, EventArgs e)
	{
		var name = ContactNameEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(name))
		{
			await DisplayAlertAsync("Contact name required", "Enter a name for this contact.", "OK");
			return;
		}

		try
		{
			await _backend.CreateContactAsync(new BandContact
			{
				Name = name,
				Organization = ContactOrganizationEntry.Text ?? string.Empty,
				Category = ContactCategoryPicker.SelectedItem?.ToString() ?? "other",
				Email = ContactEmailEntry.Text ?? string.Empty,
				Phone = ContactPhoneEntry.Text ?? string.Empty,
				Notes = ContactNotesEntry.Text ?? string.Empty
			});
			ContactNameEntry.Text = string.Empty;
			ContactOrganizationEntry.Text = string.Empty;
			ContactEmailEntry.Text = string.Empty;
			ContactPhoneEntry.Text = string.Empty;
			ContactNotesEntry.Text = string.Empty;
			await LoadContactsAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not save contact", ex.Message, "OK");
		}
	}

	private async void OnUploadFile(object? sender, EventArgs e)
	{
		try
		{
			var file = await FilePicker.Default.PickAsync(new PickOptions
			{
				PickerTitle = "Choose a photo, recording, or document"
			});
			if (file is null)
				return;

			UploadFileButton.IsEnabled = false;
			FilesStatusLabel.Text = "Uploading...";
			await using var stream = await file.OpenReadAsync();
			var category = LibraryCategories[LibraryCategoryPicker.SelectedIndex].Value;
			UploadProgressBar.Progress = 0;
			UploadProgressBar.IsVisible = true;
			var total = stream.CanSeek ? Math.Max(1, stream.Length) : 0;
			var sent = 0L;
			var progress = new Progress<long>(bytes =>
			{
				sent += bytes;
				if (total > 0)
				{
					UploadProgressBar.Progress = Math.Min(1d, (double)sent / total);
					FilesStatusLabel.Text = $"Uploading {file.FileName}: {(int)(UploadProgressBar.Progress * 100)}%";
				}
			});
			await _backend.UploadBandFileAsync(stream, file.FileName, file.ContentType ?? "application/octet-stream", category, "", progress);
			await LoadFilesAsync();
			FilesStatusLabel.Text = "Upload complete. Files are visible to your band members.";
		}
		catch (Exception ex)
		{
			FilesStatusLabel.Text = $"Could not upload file: {ex.Message}";
			await DisplayAlertAsync("Could not upload file", ex.Message, "OK");
		}
		finally
		{
			UploadProgressBar.IsVisible = false;
			UploadFileButton.IsEnabled = true;
		}
	}

	private async void OnUploadFolder(object? sender, EventArgs e)
	{
#if WINDOWS
		var uploaded = 0;
		UploadFolderButton.IsEnabled = false;
		UploadFileButton.IsEnabled = false;
		LibraryCategoryPicker.IsEnabled = false;
		try
		{
			var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window
				?? throw new InvalidOperationException("The app window is not available.");
			var picker = new Windows.Storage.Pickers.FolderPicker();
			picker.FileTypeFilter.Add("*");
			WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
			var folder = await picker.PickSingleFolderAsync();
			if (folder is null)
				return;
			var paths = new List<string>();
			var pending = new Stack<string>();
			pending.Push(folder.Path);
			while (pending.Count > 0)
			{
				foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
				{
					var attributes = File.GetAttributes(entry);
					var isDirectory = (attributes & FileAttributes.Directory) != 0;
					FileSystemInfo info = isDirectory ? new DirectoryInfo(entry) : new FileInfo(entry);
					if ((attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null)
						throw new InvalidOperationException($"The folder contains a link that cannot be uploaded: {entry}");
					if (isDirectory)
						pending.Push(entry);
					else
						paths.Add(entry);
				}
			}
			if (paths.Count == 0)
				throw new InvalidOperationException("The selected folder has no files.");
			paths.Sort(StringComparer.OrdinalIgnoreCase);
			var totalBytes = Math.Max(1L, paths.Sum(path => new FileInfo(path).Length));
			var finishedBytes = 0L;
			var failures = new List<string>();
			UploadProgressBar.Progress = 0;
			UploadProgressBar.IsVisible = true;
			for (var index = 0; index < paths.Count; index++)
			{
				var path = paths[index];
				var directory = Path.GetRelativePath(folder.Path, Path.GetDirectoryName(path)!);
				var folderPath = directory == "." ? folder.Name : $"{folder.Name}/{directory.Replace('\\', '/')}";
				var label = $"{index + 1} of {paths.Count}: {Path.GetFileName(path)}";
				FilesStatusLabel.Text = $"Uploading {label}";
				var fileBytes = new FileInfo(path).Length;
				var fileSent = 0L;
				var baseBytes = finishedBytes;
				var progress = new Progress<long>(bytes =>
				{
					fileSent += bytes;
					UploadProgressBar.Progress = Math.Min(1d, (double)(baseBytes + fileSent) / totalBytes);
					FilesStatusLabel.Text = $"Uploading {label} ({(int)(UploadProgressBar.Progress * 100)}% overall)";
				});
				try
				{
					var pickedFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
					await using var stream = File.OpenRead(path);
					await _backend.UploadBandFileAsync(stream, Path.GetFileName(path), pickedFile.ContentType, "recording_sessions", folderPath, progress);
					uploaded++;
				}
				catch (Exception fileException)
				{
					failures.Add($"{folderPath}/{Path.GetFileName(path)}: {fileException.Message}");
				}
				finishedBytes += fileBytes;
				UploadProgressBar.Progress = Math.Min(1d, (double)finishedBytes / totalBytes);
			}
			await LoadFilesAsync();
			if (failures.Count > 0)
			{
				FilesStatusLabel.Text = $"{uploaded} of {paths.Count} files uploaded. Problems: {string.Join(" | ", failures.Take(5))}{(failures.Count > 5 ? $" (+{failures.Count - 5} more)" : "")}";
				await DisplayAlertAsync("Some files were not uploaded", FilesStatusLabel.Text, "OK");
			}
			else
				FilesStatusLabel.Text = $"Uploaded {uploaded} files.";
		}
		catch (Exception ex)
		{
			FilesStatusLabel.Text = $"{uploaded} files uploaded. Could not finish the folder: {ex.Message}";
			await DisplayAlertAsync("Could not upload folder", FilesStatusLabel.Text, "OK");
			if (uploaded > 0)
			{
				try { await LoadFilesAsync(); }
				catch (Exception refreshException) { FilesStatusLabel.Text += $" Could not refresh files: {refreshException.Message}"; }
			}
		}
		finally
		{
			UploadProgressBar.IsVisible = false;
			UploadFolderButton.IsEnabled = true;
			UploadFileButton.IsEnabled = true;
			LibraryCategoryPicker.IsEnabled = true;
		}
#else
		await DisplayAlertAsync("Folder upload unavailable", "Folder uploads are currently available on Windows and the website.", "OK");
#endif
	}

	private async void OnFilePreviewTapped(object? sender, TappedEventArgs e)
	{
		if (sender is Border { BindingContext: BandFile { Category: "photos" } file })
			await OpenBandFileAsync(file);
	}

	private async void OnOpenBandFile(object? sender, EventArgs e)
	{
		if (sender is Button { BindingContext: BandFile file })
			await OpenBandFileAsync(file);
	}

	private async Task OpenBandFileAsync(BandFile file)
	{
		if (_isOpeningFile)
			return;

		_isOpeningFile = true;
		try
		{
			var signedUrl = await _backend.CreateSignedBandFileUrlAsync(file.StoragePath, file.StorageProvider);
			if (!Uri.TryCreate(signedUrl, UriKind.Absolute, out var uri)
				|| uri.Scheme != Uri.UriSchemeHttps)
			{
				throw new InvalidOperationException("The storage service returned an invalid file link.");
			}

			if (file.Category == "photos")
				await PhotoViewerPage.OpenAsync(this, file.FileName, signedUrl);
			else
				await Launcher.Default.OpenAsync(uri);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not open file", ex.Message, "OK");
		}
		finally
		{
			_isOpeningFile = false;
		}
	}

	private async void OnDownloadBandFile(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: BandFile file } button)
			return;

		button.IsEnabled = false;
		try
		{
			var url = await _backend.CreateSignedBandFileUrlAsync(file.StoragePath, file.StorageProvider);
			var saved = await BandFileDownloadService.SaveAsync(url, file.FileName);
			if (saved)
				FilesStatusLabel.Text = $"Downloaded {file.FileName}.";
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not download file", ex.Message, "OK");
		}
		finally
		{
			button.IsEnabled = true;
		}
	}

	private async void OnDeleteBandFile(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: BandFile file } button)
			return;

		if (!await DisplayAlertAsync("Delete file?", $"Delete {file.FileName} for the whole band?", "Delete", "Cancel"))
			return;

		button.IsEnabled = false;
		try
		{
			await _backend.DeleteBandFileAsync(file);
			_allFiles.Remove(file);
			_videoPreviews.Remove(file.Id);
			UpdateRecordingFolderChoices();
			UpdateVisibleFiles();
			FilesStatusLabel.Text = $"Deleted {file.FileName}.";
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not delete file", ex.Message, "OK");
		}
		finally
		{
			button.IsEnabled = true;
		}
	}

	private async void OnAddSong(object? sender, EventArgs e)
	{
		var title = SongTitleEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title))
		{
			await DisplayAlertAsync("Song title required", "Enter a song title.", "OK");
			return;
		}

		try
		{
			await _backend.CreateSongAsync(title, SongNotesEntry.Text ?? string.Empty);
			SongTitleEntry.Text = string.Empty;
			SongNotesEntry.Text = string.Empty;
			await LoadMusicAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not save song", ex.Message, "OK");
		}
	}

	private async void OnCreateSetlist(object? sender, EventArgs e)
	{
		var title = SetlistTitleEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title))
		{
			await DisplayAlertAsync("Setlist name required", "Enter a name for the setlist.", "OK");
			return;
		}

		try
		{
			var show = SetlistShowPicker.SelectedItem as BandEvent;
			await _backend.CreateSetlistAsync(title, show?.Id);
			SetlistTitleEntry.Text = string.Empty;
			await LoadMusicAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not create setlist", ex.Message, "OK");
		}
	}

	private async void OnAddSongToSetlist(object? sender, EventArgs e)
	{
		if (SetlistPicker.SelectedItem is not BandSetlistViewModel setlist
			|| SetlistSongPicker.SelectedItem is not BandSong song)
		{
			await DisplayAlertAsync("Choose a setlist and song", "Select both a setlist and a song first.", "OK");
			return;
		}

		try
		{
			await _backend.AddSongToSetlistAsync(setlist.Id, song.Id);
			await LoadMusicAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not update setlist", ex.Message, "OK");
		}
	}

	private async void OnAddTask(object? sender, EventArgs e)
	{
		var title = TaskTitleEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title))
			return;

		try
		{
			await _backend.CreateTaskAsync(title, (TaskDuePicker.Date ?? DateTime.Today).Date);
			TaskTitleEntry.Text = string.Empty;
			await LoadTasksAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not save task", ex.Message, "OK");
		}
	}

	private async void OnToggleTask(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: BandTask task })
			return;

		try
		{
			await _backend.ToggleTaskAsync(task);
			await LoadTasksAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not update task", ex.Message, "OK");
		}
	}

	private async void OnAskManager(object? sender, EventArgs e)
	{
		var question = ManagerQuestionEntry.Text?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(question))
		{
			ManagerStatusLabel.Text = "Enter a question first.";
			return;
		}

		if (WebResearchSwitch.IsToggled)
		{
			var confirmed = await DisplayAlertAsync(
				"Use paid web research?",
				"Gemini Search grounding may incur Google API charges. Continue with this request?",
				"Continue",
				"Cancel");
			if (!confirmed)
				return;
		}

		try
		{
			AskManagerButton.IsEnabled = false;
			ManagerStatusLabel.Text = "Thinking...";
			ManagerAnswerLabel.Text = string.Empty;
			_managerSources.Clear();

			var result = await _backend.AskBandManagerAsync(question, WebResearchSwitch.IsToggled);
			ManagerAnswerLabel.Text = result.Answer;
			foreach (var source in result.Sources)
				_managerSources.Add(source);
			ManagerStatusLabel.Text = result.UsedWebResearch
				? "Live web research was enabled for this request. Verify sources before acting."
				: "Suggestions only; nothing was changed or sent.";
		}
		catch (Exception ex)
		{
			ManagerStatusLabel.Text = $"AI request failed: {ex.Message}";
		}
		finally
		{
			AskManagerButton.IsEnabled = true;
		}
	}

	private async void OnOpenManagerSource(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: BandManagerSource source })
			return;

		if (Uri.TryCreate(source.Url, UriKind.Absolute, out var uri)
			&& (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
		{
			await Launcher.Default.OpenAsync(uri);
		}
	}

	private async void OnSendMessage(object? sender, EventArgs e)
	{
		var message = MessageEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(message))
			return;

		try
		{
			await _backend.SendMessageAsync(message);
			MessageEntry.Text = string.Empty;
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not send message", ex.Message, "OK");
		}
	}

	private async void OnSignOut(object? sender, EventArgs e)
	{
		try
		{
			await _backend.SignOutAsync();
			_messages.Clear();
			UpdateSectionVisibility();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not sign out", ex.Message, "OK");
		}
	}

	private void OnMessageReceived(object? sender, BandMessage message)
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			if (_isLoadingMessages)
			{
				_pendingMessages.Add(message);
				return;
			}

			if (_messages.Any(existing => existing.Id == message.Id))
				return;

			var insertionIndex = 0;
			while (insertionIndex < _messages.Count
				&& CompareMessages(_messages[insertionIndex], message) <= 0)
			{
				insertionIndex++;
			}

			_messages.Insert(insertionIndex, message);
		});
	}

	private static int CompareMessages(BandMessage first, BandMessage second)
	{
		var timeComparison = first.CreatedAt.CompareTo(second.CreatedAt);
		return timeComparison != 0 ? timeComparison : first.Id.CompareTo(second.Id);
	}
}
