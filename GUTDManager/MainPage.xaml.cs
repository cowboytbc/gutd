using System.Collections.ObjectModel;
using GUTDManager.Models;
using GUTDManager.Services;

namespace GUTDManager;

public partial class MainPage : ContentPage
{
	private readonly ObservableCollection<ChatMessageViewModel> _messages = new();
	private List<ChatMessageViewModel> _chatHistory = new();
	private readonly List<BandMessage> _pendingRealtimeMessages = new();
	private readonly HashSet<long> _pendingDeletedMessageIds = new();
	private readonly Dictionary<string, BandProfileViewModel> _profilesByUserId = new(StringComparer.Ordinal);
	private readonly Dictionary<string, (Uri Uri, DateTimeOffset ExpiresAt)> _chatPhotoUrls = new(StringComparer.Ordinal);
	private readonly SemaphoreSlim _chatLoadGate = new(1, 1);
	private readonly BandBackend _backend;
	private readonly NotificationService _notifications;
	private CancellationTokenSource? _chatRefreshCancellation;
	private FileResult? _selectedChatPhoto;
	private bool _isOpeningChatPhoto;
	private BandProfile? _currentProfile;
	private string? _currentBandName;
	private string? _currentAvatarUrl;
	private bool _hasBand;
	private bool _isCheckingAccess;
	private bool _isReviewingAccess;
	private DateTimeOffset _nextAccessRequestsCheck;
	private bool _isCreateAccountMode;
	private bool _isAuthenticating;
	private bool _isInitializingBackend;
	private bool _isSendingMessage;
	private bool _isLoadingChatHistory;
	private bool _showPinnedOnly;
	private bool _isPageVisible;

	public MainPage()
	{
		_backend = (Application.Current as App)?.BandBackend
			?? throw new InvalidOperationException("The band backend service is not registered.");
		_notifications = (Application.Current as App)?.NotificationService
			?? throw new InvalidOperationException("The notification service is not registered.");
		InitializeComponent();
		MessagesView.ItemsSource = _messages;
	}

	protected override async void OnAppearing()
	{
		_isPageVisible = true;
		_backend.MessageReceived -= OnMessageReceived;
		_backend.MessageReceived += OnMessageReceived;
		_backend.MessageDeleted -= OnMessageDeleted;
		_backend.MessageDeleted += OnMessageDeleted;
		base.OnAppearing();
		_isInitializingBackend = true;
		AuthSubmitButton.IsEnabled = false;
		AuthModeToggleButton.IsEnabled = false;
		AuthBusyIndicator.IsVisible = true;
		AuthBusyIndicator.IsRunning = true;
		AuthStatusLabel.Text = "Checking your account...";
		UpdateVisiblePanels();

		try
		{
			await _backend.InitializeAsync();
			if (_backend.IsSignedIn)
				await LoadSignedInStateAsync();
			else
				LoadRememberedSignIn();

			CompleteBackendInitialization();
		}
		catch (Exception ex)
		{
			var message = $"Could not load the band workspace: {ex.Message}";
			if (_backend.IsSignedIn && _hasBand)
				ChatStatusLabel.Text = message;
			else if (_backend.IsSignedIn)
			{
				SetupStatusLabel.Text = message;
				UpdateVisiblePanels();
			}
			else
				AuthStatusLabel.Text = message;
			CompleteBackendInitialization();
		}
		finally
		{
			CompleteBackendInitialization();
		}
	}

	private void CompleteBackendInitialization()
	{
		_isInitializingBackend = false;
		AuthSubmitButton.IsEnabled = true;
		AuthModeToggleButton.IsEnabled = true;
		AuthBusyIndicator.IsRunning = false;
		AuthBusyIndicator.IsVisible = false;
	}

	protected override void OnDisappearing()
	{
		_isPageVisible = false;
		StopChatAutoRefresh();
		_backend.MessageReceived -= OnMessageReceived;
		_backend.MessageDeleted -= OnMessageDeleted;
		base.OnDisappearing();
	}

	private void UpdateVisiblePanels()
	{
		var signedIn = _backend.IsSignedIn;
		AuthPanel.IsVisible = !signedIn;
		SetupPanel.IsVisible = signedIn && !_hasBand;
		ChatPanel.IsVisible = signedIn && _hasBand;
		ProfileButton.IsVisible = signedIn;
		ProfileAvatarBorder.IsVisible = signedIn;

		if (!signedIn)
		{
			_currentProfile = null;
			_currentBandName = null;
			_currentAvatarUrl = null;
			ProfileAvatarImage.Source = null;
			ProfileAvatarImage.IsVisible = false;
			UpdateBandChatTitle();
		}
	}

	private async void OnAuthSubmit(object? sender, EventArgs e)
	{
		await AuthenticateAsync(_isCreateAccountMode);
	}

	private void OnAuthModeToggle(object? sender, EventArgs e)
	{
		_isCreateAccountMode = !_isCreateAccountMode;
		DisplayNameField.IsVisible = _isCreateAccountMode;
		AuthTitleLabel.Text = _isCreateAccountMode ? "Create account" : "Sign in";
		AuthDescriptionLabel.Text = _isCreateAccountMode
			? "Your display name is visible to band members."
			: "Use your email to continue.";
		AuthSubmitButton.Text = _isCreateAccountMode ? "Create account" : "Sign in";
		AuthModeToggleButton.Text = _isCreateAccountMode ? "Already have an account? Sign in" : "Create an account";
		AuthStatusLabel.Text = string.Empty;
	}

	private async Task AuthenticateAsync(bool createAccount)
	{
		if (_isAuthenticating || _isInitializingBackend)
			return;

		var email = EmailEntry.Text?.Trim() ?? string.Empty;
		var password = PasswordEntry.Text ?? string.Empty;
		var displayName = DisplayNameEntry.Text?.Trim() ?? string.Empty;

		if (string.IsNullOrWhiteSpace(email) || password.Length < 6)
		{
			AuthStatusLabel.Text = "Enter your email and a password of at least 6 characters.";
			return;
		}

		if (createAccount && string.IsNullOrWhiteSpace(displayName))
		{
			AuthStatusLabel.Text = "Enter the name your bandmates will see.";
			return;
		}

		_isAuthenticating = true;
		AuthSubmitButton.IsEnabled = false;
		AuthModeToggleButton.IsEnabled = false;
		AuthBusyIndicator.IsVisible = true;
		AuthBusyIndicator.IsRunning = true;
		try
		{
			AuthStatusLabel.Text = createAccount ? "Creating account..." : "Signing in...";
			if (createAccount)
			{
				await _backend.SignUpAsync(email, password, displayName);
				if (!_backend.IsSignedIn)
				{
					AuthStatusLabel.Text = "Account created. Confirm your email, then return here to sign in.";
					return;
				}
			}
			else
			{
				await _backend.SignInAsync(email, password);
			}

			if (DeviceInfo.Platform == DevicePlatform.WinUI)
			{
				try
				{
					if (RememberSignInCheckBox.IsChecked)
						RememberedSignIn.Save(email, password);
					else
						RememberedSignIn.Forget();
				}
				catch (Exception ex)
				{
					await DisplayAlertAsync("Sign-in not saved", $"You signed in, but the saved sign-in could not be updated: {ex.Message}", "OK");
				}
			}
			PasswordEntry.Text = string.Empty;
			AuthStatusLabel.Text = string.Empty;
			await LoadSignedInStateAsync();
		}
		catch (Exception ex)
		{
			if (_backend.IsSignedIn)
			{
				UpdateVisiblePanels();
				if (_hasBand)
					ChatStatusLabel.Text = $"Signed in, but could not load chat: {ex.Message}";
				else
					SetupStatusLabel.Text = $"Signed in, but could not load your workspace: {ex.Message}";
			}
			else
			{
				AuthStatusLabel.Text = ex.Message;
			}
		}
		finally
		{
			_isAuthenticating = false;
			AuthSubmitButton.IsEnabled = true;
			AuthModeToggleButton.IsEnabled = true;
			AuthBusyIndicator.IsRunning = false;
			AuthBusyIndicator.IsVisible = false;
		}
	}

	private async Task LoadSignedInStateAsync()
	{
		var bandId = await _backend.GetCurrentBandIdAsync();
		_hasBand = bandId.HasValue;
		_currentBandName = bandId.HasValue
			? await _backend.GetBandNameAsync(bandId.Value)
			: null;
		UpdateBandChatTitle();
		UpdateVisiblePanels();
		_currentProfile = await _backend.GetCurrentProfileAsync();
		_currentAvatarUrl = await _backend.CreateProfileAvatarUrlAsync(
			_currentProfile.AvatarPath,
			_currentProfile.AvatarStorageProvider);
		UpdateVisiblePanels();
		UpdateProfileHeader();

		if (!_hasBand)
		{
			_notifications.CancelEventReminders();
			_messages.Clear();
			_chatHistory.Clear();
			_pendingRealtimeMessages.Clear();
			_pendingDeletedMessageIds.Clear();
			await UpdateAccessStatusAsync();
			return;
		}

		await RefreshAccessRequestsAsync();

		if (_currentProfile.NotificationsEnabled)
		{
			try
			{
				await _notifications.SyncRemotePushTokenAsync(true);
			}
			catch (Exception ex)
			{
				ChatStatusLabel.Text = $"Chat is available, but remote push registration failed: {ex.Message}";
			}
		}
		try
		{
			await _notifications.RefreshEventRemindersAsync(_currentProfile);
		}
		catch (Exception ex)
		{
			ChatStatusLabel.Text = $"Chat is available, but local reminders could not be scheduled: {ex.Message}";
		}

		_isLoadingChatHistory = true;
		try
		{
			try
			{
				await _backend.SubscribeToMessagesAsync();
			}
			catch (Exception ex)
			{
				ChatStatusLabel.Text = $"Live chat unavailable; checking messages automatically: {ex.Message}";
			}
			if (_isPageVisible)
				StartChatAutoRefresh();
			try
			{
				await LoadChatHistoryAsync();
			}
			catch (Exception ex)
			{
				ChatStatusLabel.Text = $"Automatic chat refresh failed: {ex.Message}. Retrying automatically.";
			}
		}
		finally
		{
			_isLoadingChatHistory = false;
		}
	}

	private void LoadRememberedSignIn()
	{
		PasswordEntry.Text = string.Empty;
		RememberSignInCheckBox.IsChecked = false;
		ForgetSignInButton.IsVisible = false;
		if (DeviceInfo.Platform != DevicePlatform.WinUI)
			return;

		try
		{
			var credentials = RememberedSignIn.Load();
			if (credentials is null)
				return;
			EmailEntry.Text = credentials.Value.Email;
			PasswordEntry.Text = credentials.Value.Password;
			RememberSignInCheckBox.IsChecked = true;
			ForgetSignInButton.IsVisible = true;
		}
		catch (Exception ex)
		{
			AuthStatusLabel.Text = $"Could not load saved sign-in: {ex.Message}";
		}
	}

	private void OnForgetSignIn(object? sender, EventArgs e)
	{
		try
		{
			RememberedSignIn.Forget();
			EmailEntry.Text = string.Empty;
			PasswordEntry.Text = string.Empty;
			RememberSignInCheckBox.IsChecked = false;
			ForgetSignInButton.IsVisible = false;
			AuthStatusLabel.Text = "Saved sign-in removed.";
		}
		catch (Exception ex)
		{
			AuthStatusLabel.Text = $"Could not remove saved sign-in: {ex.Message}";
		}
	}

	private async Task LoadChatHistoryAsync(
		bool refreshProfiles = true,
		bool scrollToEnd = true,
		CancellationToken cancellationToken = default)
	{
		await _chatLoadGate.WaitAsync(cancellationToken);
		_isLoadingChatHistory = true;
		try
		{
			if (refreshProfiles)
			{
				var profiles = await _backend.LoadBandProfilesAsync();
				cancellationToken.ThrowIfCancellationRequested();
				_profilesByUserId.Clear();
				foreach (var profile in profiles)
					_profilesByUserId[profile.UserId] = profile;
			}

			var history = await _backend.LoadMessagesAsync(_showPinnedOnly);
			cancellationToken.ThrowIfCancellationRequested();
			var updatedHistory = history
				.Select(ToChatMessage)
				.Concat(_pendingRealtimeMessages.Select(ToChatMessage))
				.Where(message => !_pendingDeletedMessageIds.Contains(message.Id))
				.GroupBy(message => message.Id)
				.Select(group => group.First())
				.OrderBy(message => message.CreatedAt)
				.ThenBy(message => message.Id)
				.ToList();
			_pendingRealtimeMessages.Clear();
			_pendingDeletedMessageIds.Clear();
			var changed = _chatHistory.Count != updatedHistory.Count
				|| _chatHistory.Zip(updatedHistory).Any(pair =>
					pair.First.Id != pair.Second.Id
					|| pair.First.IsPinned != pair.Second.IsPinned
					|| pair.First.Body != pair.Second.Body
					|| pair.First.CreatedAt != pair.Second.CreatedAt
					|| pair.First.LocalCreatedAt != pair.Second.LocalCreatedAt
					|| pair.First.ImagePath != pair.Second.ImagePath
					|| pair.First.AttachmentName != pair.Second.AttachmentName
					|| pair.First.AttachmentKind != pair.Second.AttachmentKind
					|| pair.First.SenderDisplayName != pair.Second.SenderDisplayName
					|| pair.First.AvatarUrl != pair.Second.AvatarUrl);
			_chatHistory = updatedHistory;
			if (changed)
				ApplyMessageFilter();
			if (scrollToEnd && _messages.Count > 0)
				MessagesView.ScrollTo(_messages[^1], position: ScrollToPosition.End, animate: false);
		}
		finally
		{
			_isLoadingChatHistory = false;
			_chatLoadGate.Release();
		}
	}

	private void StartChatAutoRefresh()
	{
		StopChatAutoRefresh();
		_chatRefreshCancellation = new CancellationTokenSource();
		_ = RefreshChatPeriodicallyAsync(_chatRefreshCancellation.Token);
	}

	private void StopChatAutoRefresh()
	{
		_chatRefreshCancellation?.Cancel();
		_chatRefreshCancellation?.Dispose();
		_chatRefreshCancellation = null;
	}

	private async Task RefreshChatPeriodicallyAsync(CancellationToken cancellationToken)
	{
		var interval = TimeSpan.FromSeconds(15);
		try
		{
			while (true)
			{
				var remaining = interval;
				while (remaining > TimeSpan.FromDays(1))
				{
					await Task.Delay(TimeSpan.FromDays(1), cancellationToken);
					remaining -= TimeSpan.FromDays(1);
				}
				await Task.Delay(remaining, cancellationToken);
				try
				{
					await LoadChatHistoryAsync(refreshProfiles: _profilesByUserId.Count == 0, scrollToEnd: false, cancellationToken);
					if (DateTimeOffset.UtcNow >= _nextAccessRequestsCheck)
						await RefreshAccessRequestsAsync();
					interval = TimeSpan.FromSeconds(15);
					if (ChatStatusLabel.Text?.StartsWith("Automatic chat refresh failed:", StringComparison.Ordinal) == true)
						ChatStatusLabel.Text = string.Empty;
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					interval = TimeSpan.FromSeconds(Math.Min(interval.TotalSeconds * 2, 300));
					if (ex is Supabase.Postgrest.Exceptions.PostgrestException { StatusCode: 429 } rateLimit)
					{
						var retryAfter = rateLimit.Response?.Headers.RetryAfter;
						var requestedDelay = retryAfter?.Delta
							?? (retryAfter?.Date is { } retryDate ? retryDate - DateTimeOffset.UtcNow : null);
						if (requestedDelay > interval)
							interval = requestedDelay.Value;
					}
					ChatStatusLabel.Text = $"Automatic chat refresh failed: {ex.Message}. Retrying in {interval.TotalSeconds:0} seconds.";
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
	}

	private void ApplyMessageFilter()
	{
		_messages.Clear();
		foreach (var message in _showPinnedOnly ? _chatHistory.Where(item => item.IsPinned) : _chatHistory)
			_messages.Add(message);
	}

	private ChatMessageViewModel ToChatMessage(BandMessage message)
	{
		BandProfileViewModel? profile = null;
		if (message.SenderId is { } senderId)
			_profilesByUserId.TryGetValue(senderId, out profile);

		var displayName = message.SenderId is null ? message.SenderEmail : profile?.DisplayName;
		if (string.IsNullOrWhiteSpace(displayName))
			displayName = message.SenderEmail;

		var utcCreatedAt = message.CreatedAt.Kind switch
		{
			DateTimeKind.Utc => message.CreatedAt,
			DateTimeKind.Local => message.CreatedAt.ToUniversalTime(),
			_ => DateTime.SpecifyKind(message.CreatedAt, DateTimeKind.Utc)
		};
		return new ChatMessageViewModel
		{
			Id = message.Id,
			SenderDisplayName = message.SenderId is null
				? "MANAGER"
				: _currentProfile?.UserId == message.SenderId ? "You" : displayName,
			AvatarUrl = message.SenderId is null
				? "manager_robot.png"
				: GetProfileAvatarUri(profile?.AvatarUrl)?.ToString(),
			IsOwnMessage = message.SenderId is not null && _currentProfile?.UserId == message.SenderId,
			CanDelete = message.SenderId is not null && _currentProfile?.UserId == message.SenderId
				|| message.SenderId is null && message.SenderEmail == "MANAGER"
					&& message.Body.StartsWith("Calendar reminder: ", StringComparison.Ordinal)
					&& string.IsNullOrEmpty(message.ImagePath),
			IsPinned = message.IsPinned,
			Body = message.Body,
			ImagePath = message.ImagePath,
			ImageStorageProvider = message.ImageStorageProvider,
			AttachmentName = message.AttachmentName,
			AttachmentKind = message.AttachmentKind,
			CreatedAt = utcCreatedAt,
			LocalCreatedAt = message.CreatedAt.Year == 1 ? null : utcCreatedAt.ToLocalTime()
		};
	}

	private void OnMessageBodyBindingContextChanged(object? sender, EventArgs e)
	{
		if (sender is not Label label)
			return;

		label.FormattedText = null;
		if (label.BindingContext is not ChatMessageViewModel message)
		{
			label.Text = string.Empty;
			return;
		}

		var parts = ChatLinks.Split(message.Body);
		if (!parts.Any(part => part.Link is not null))
		{
			label.Text = message.Body;
			return;
		}

		label.Text = null;
		var formatted = new FormattedString();
		foreach (var part in parts)
		{
			var span = new Span { Text = part.Text };
			if (part.Link is { } uri)
			{
				span.TextColor = Color.FromArgb("#8BC5FF");
				span.TextDecorations = TextDecorations.Underline;
				var tap = new TapGestureRecognizer { CommandParameter = uri };
				tap.Tapped += OnChatLinkTapped;
				span.GestureRecognizers.Add(tap);
			}
			formatted.Spans.Add(span);
		}
		label.FormattedText = formatted;
	}

	private async void OnChatLinkTapped(object? sender, TappedEventArgs e)
	{
		if (e.Parameter is not Uri uri)
			return;

		try
		{
			if (!await Launcher.Default.OpenAsync(uri))
				throw new InvalidOperationException("No app could open this link.");
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not open link", ex.Message, "OK");
		}
	}

	private async void OnChatImageBindingContextChanged(object? sender, EventArgs e)
	{
		if (sender is not Image image)
			return;

		image.Source = null;
		if (image.BindingContext is not ChatMessageViewModel { HasImage: true, ImagePath: { } path } message
			|| string.IsNullOrWhiteSpace(path))
			return;

		try
		{
			if (!_chatPhotoUrls.TryGetValue(path, out var cached) || cached.ExpiresAt <= DateTimeOffset.UtcNow)
			{
				var url = await _backend.CreateSignedChatPhotoUrlAsync(path, message.ImageStorageProvider);
				if (!_isPageVisible || !_hasBand || !_backend.IsSignedIn || !ReferenceEquals(image.BindingContext, message))
					return;
				if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
					|| uri.Scheme != Uri.UriSchemeHttps
					|| !IsTrustedStorageUrl(uri, SupabaseSettings.ChatPhotosBucket))
					throw new InvalidOperationException("The storage service returned an invalid chat photo link.");
				cached = (uri, DateTimeOffset.UtcNow.AddMinutes(50));
				_chatPhotoUrls[path] = cached;
			}
			if (_isPageVisible && ReferenceEquals(image.BindingContext, message))
				image.Source = ImageSource.FromUri(cached.Uri);
		}
		catch (Exception ex)
		{
			if (_isPageVisible && ReferenceEquals(image.BindingContext, message))
				ChatStatusLabel.Text = $"Could not load a chat photo: {ex.Message}";
		}
	}

	private async void OnOpenChatPhoto(object? sender, TappedEventArgs e)
	{
		if (_isOpeningChatPhoto || sender is not Image { BindingContext: ChatMessageViewModel { ImagePath: { } path } message }
			|| string.IsNullOrWhiteSpace(path))
			return;

		_isOpeningChatPhoto = true;
		try
		{
			var url = await _backend.CreateSignedChatPhotoUrlAsync(path, message.ImageStorageProvider);
			await PhotoViewerPage.OpenAsync(this, "Chat photo", url);
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not open photo", ex.Message, "OK");
		}
		finally
		{
			_isOpeningChatPhoto = false;
		}
	}

	private async void OnOpenChatAttachment(object? sender, EventArgs e)
	{
		if (_isOpeningChatPhoto || sender is not Button { BindingContext: ChatMessageViewModel { ImagePath: { } path } message })
			return;

		_isOpeningChatPhoto = true;
		try
		{
			var url = await _backend.CreateSignedChatPhotoUrlAsync(path, message.ImageStorageProvider);
			if (message.AttachmentKind is "audio" or "video")
				await MediaViewerPage.OpenAsync(this, message.AttachmentName ?? "Attachment", url);
			else if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
				&& uri.Scheme == Uri.UriSchemeHttps
				&& IsTrustedStorageUrl(uri, SupabaseSettings.ChatPhotosBucket))
			{
				if (!await Launcher.Default.OpenAsync(uri))
					throw new InvalidOperationException("No app could open this document.");
			}
			else
				throw new InvalidOperationException("The storage service returned an invalid file link.");
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not open attachment", ex.Message, "OK");
		}
		finally
		{
			_isOpeningChatPhoto = false;
		}
	}

	private async void OnDownloadChatAttachment(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: ChatMessageViewModel { ImagePath: { } path } message } button)
			return;

		button.IsEnabled = false;
		try
		{
			var url = await _backend.CreateSignedChatPhotoUrlAsync(path, message.ImageStorageProvider);
			var fileName = message.AttachmentName ?? Path.GetFileName(path);
			if (await BandFileDownloadService.SaveAsync(url, fileName))
				ChatStatusLabel.Text = $"Downloaded {fileName}.";
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not download attachment", ex.Message, "OK");
		}
		finally
		{
			button.IsEnabled = true;
		}
	}

	private async Task UpdateAccessStatusAsync(bool retry = false)
	{
		SetupStatusLabel.Text = "Checking your access request...";
		var request = await _backend.RequestBandAccessAsync(retry);
		if (request is null || request.Status == "approved")
		{
			if (await _backend.GetCurrentBandIdAsync() is null)
				throw new InvalidOperationException("The access request could not be found. Try checking again.");
			await LoadSignedInStateAsync();
			return;
		}

		RetryAccessButton.IsVisible = request.Status == "declined";
		SetupStatusLabel.Text = request.Status switch
		{
			"pending" => "Your request is waiting for a band member to approve it. Use Check access after they do.",
			"declined" => "Your request was declined. You can contact the band or request access again.",
			_ => throw new InvalidOperationException("The access request has an unknown status.")
		};
	}

	private async void OnCheckAccess(object? sender, EventArgs e)
	{
		await CheckAccessAsync(false);
	}

	private async void OnRetryAccess(object? sender, EventArgs e)
	{
		await CheckAccessAsync(true);
	}

	private async Task CheckAccessAsync(bool retry)
	{
		if (_isCheckingAccess)
			return;
		_isCheckingAccess = true;
		CheckAccessButton.IsEnabled = false;
		RetryAccessButton.IsEnabled = false;
		try
		{
			if (await _backend.GetCurrentBandIdAsync() is not null)
				await LoadSignedInStateAsync();
			else
				await UpdateAccessStatusAsync(retry);
		}
		catch (Exception ex)
		{
			SetupStatusLabel.Text = $"Could not check access: {ex.Message}";
		}
		finally
		{
			_isCheckingAccess = false;
			CheckAccessButton.IsEnabled = true;
			RetryAccessButton.IsEnabled = true;
		}
	}

	private async Task RefreshAccessRequestsAsync()
	{
		_nextAccessRequestsCheck = DateTimeOffset.UtcNow.AddMinutes(1);
		try
		{
			var requests = await _backend.LoadAccessRequestsAsync();
			UpdateAccessRequestsNotice(requests.Count);
			if (ChatStatusLabel.Text?.StartsWith("Could not check access requests:", StringComparison.Ordinal) == true)
				ChatStatusLabel.Text = string.Empty;
		}
		catch (Exception ex)
		{
			AccessRequestsButton.Text = "Requests !";
			ChatStatusLabel.Text = $"Could not check access requests: {ex.Message}";
		}
	}

	private void UpdateAccessRequestsNotice(int count)
	{
		AccessRequestsButton.Text = count == 0 ? "Requests" : $"Requests ({count})";
		AccessRequestsNotice.IsVisible = count > 0;
		AccessRequestsNotice.Text = count == 1
			? "A band access request is waiting. Tap Requests to review it."
			: $"{count} band access requests are waiting. Tap Requests to review them.";
	}

	private async void OnAccessRequests(object? sender, EventArgs e)
	{
		if (_isReviewingAccess)
			return;
		_isReviewingAccess = true;
		try
		{
			var requests = await _backend.LoadAccessRequestsAsync();
			UpdateAccessRequestsNotice(requests.Count);
			if (requests.Count == 0)
			{
				await DisplayAlertAsync("Access requests", "There are no pending requests.", "OK");
				return;
			}
			var labels = requests.Select((request, index) => $"{index + 1}. {request.DisplayName} ({request.Email})").ToArray();
			var selected = await DisplayActionSheetAsync("Choose a request", "Cancel", null, labels);
			var index = Array.IndexOf(labels, selected);
			if (index < 0)
				return;
			var decision = await DisplayActionSheetAsync(labels[index], "Cancel", null, "Approve", "Decline");
			if (decision is not ("Approve" or "Decline"))
				return;
			if (decision == "Approve" && !await DisplayAlertAsync(
				"Verify this person",
				"Names and email addresses are not verified. Check with this person another way before approving.",
				"Approve",
				"Cancel"))
				return;
			await _backend.ReviewAccessRequestAsync(requests[index].UserId, decision == "Approve");
			await DisplayAlertAsync("Access request", decision == "Approve" ? "The account was approved." : "The request was declined.", "OK");
			await RefreshAccessRequestsAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not review request", ex.Message, "OK");
		}
		finally
		{
			_isReviewingAccess = false;
		}
	}

	private async void OnTogglePinnedFilter(object? sender, EventArgs e)
	{
		_showPinnedOnly = !_showPinnedOnly;
		PinnedFilterButton.Text = _showPinnedOnly ? "All" : "Pinned";
		ApplyMessageFilter();
		try
		{
			await LoadChatHistoryAsync();
			ChatStatusLabel.Text = string.Empty;
		}
		catch (Exception ex)
		{
			ChatStatusLabel.Text = $"Could not load pinned messages: {ex.Message}";
		}
	}

	private async void OnToggleMessagePin(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: ChatMessageViewModel message })
			return;

		try
		{
			await _backend.SetMessagePinnedAsync(message.Id, !message.IsPinned);
			await LoadChatHistoryAsync();
		}
		catch (Exception ex)
		{
			ChatStatusLabel.Text = $"Could not update pinned message: {ex.Message}";
		}
	}

	private async void OnDeleteMessage(object? sender, EventArgs e)
	{
		if (sender is not Button { BindingContext: ChatMessageViewModel message } button || !message.CanDelete)
			return;
		if (!await DisplayAlertAsync("Delete message?", "This removes the message for the whole band.", "Delete", "Cancel"))
			return;

		button.IsEnabled = false;
		try
		{
			await _backend.DeleteMessageAsync(message.Id);
			if (message.ImagePath is { } path)
				_chatPhotoUrls.Remove(path);
			RemoveDeletedMessage(message.Id);
			ChatStatusLabel.Text = string.Empty;
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not delete message", ex.Message, "OK");
		}
		finally
		{
			button.IsEnabled = true;
		}
	}

	private async void OnSendMessage(object? sender, EventArgs e)
	{
		if (_isSendingMessage)
			return;

		var body = MessageEntry.Text?.Trim() ?? string.Empty;
		var photo = _selectedChatPhoto;
		if (string.IsNullOrWhiteSpace(body) && photo is null)
			return;

		_isSendingMessage = true;
		SendMessageButton.IsEnabled = false;
		ChooseChatPhotoButton.IsEnabled = false;
		RemoveChatPhotoButton.IsEnabled = false;
		MessageEntry.IsEnabled = false;
		SendMessageButton.Text = "Sending";
		try
		{
			if (photo is null)
				await _backend.SendMessageAsync(body);
			else
			{
				await using var file = await photo.OpenReadAsync();
				var total = file.CanSeek ? Math.Max(1, file.Length) : 0;
				var sent = 0L;
				var progress = new Progress<long>(bytes =>
				{
					sent += bytes;
					if (total > 0)
						ChatStatusLabel.Text = $"Uploading {photo.FileName}: {Math.Min(100, (int)(sent * 100 / total))}%";
				});
				await _backend.SendChatAttachmentAsync(file, photo.FileName, body, progress);
			}
			MessageEntry.Text = string.Empty;
			ClearSelectedChatPhoto();
			ChatStatusLabel.Text = string.Empty;
			try
			{
				await LoadChatHistoryAsync(refreshProfiles: false);
			}
			catch (Exception ex)
			{
				ChatStatusLabel.Text = $"Message sent, but chat could not be refreshed: {ex.Message}";
			}
		}
		catch (Exception ex)
		{
			ChatStatusLabel.Text = $"Could not send message: {ex.Message}";
		}
		finally
		{
			_isSendingMessage = false;
			SendMessageButton.IsEnabled = true;
			ChooseChatPhotoButton.IsEnabled = true;
			RemoveChatPhotoButton.IsEnabled = true;
			MessageEntry.IsEnabled = true;
			SendMessageButton.Text = "Send";
		}
	}

	private void OnMessageCompleted(object? sender, EventArgs e)
	{
		OnSendMessage(this, EventArgs.Empty);
	}

	private async void OnChooseChatPhoto(object? sender, EventArgs e)
	{
		if (_isSendingMessage)
			return;
		try
		{
			var photo = await FilePicker.Default.PickAsync(new PickOptions
			{
				PickerTitle = "Choose a photo, video, audio file, or document"
			});
			if (photo is null)
				return;
			var fileType = ChatAttachmentTypes.GetFileType(photo.FileName);
			_selectedChatPhoto = photo;
			SelectedChatPhotoLabel.Text = photo.FileName;
			SelectedChatPhotoPreview.IsVisible = fileType.Kind == "photo";
			SelectedChatPhotoPreview.Source = fileType.Kind == "photo"
				? ImageSource.FromStream(_ => photo.OpenReadAsync())
				: null;
			SelectedChatPhotoPanel.IsVisible = true;
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not choose file", ex.Message, "OK");
		}
	}

	private void OnRemoveChatPhoto(object? sender, EventArgs e) => ClearSelectedChatPhoto();

	private void ClearSelectedChatPhoto()
	{
		_selectedChatPhoto = null;
		SelectedChatPhotoPreview.Source = null;
		SelectedChatPhotoPreview.IsVisible = false;
		SelectedChatPhotoLabel.Text = string.Empty;
		SelectedChatPhotoPanel.IsVisible = false;
	}

	private async void OnProfile(object? sender, EventArgs e)
	{
		var action = await DisplayActionSheetAsync(
			"Your profile",
			"Cancel",
			null,
			"Edit display name",
			"Change profile picture",
			"Settings",
			"Sign out");

		if (action == "Edit display name")
			await EditDisplayNameAsync();
		else if (action == "Change profile picture")
			await ChangeProfilePictureAsync();
		else if (action == "Settings")
			await Navigation.PushModalAsync(new NavigationPage(new SettingsPage()));
		else if (action == "Sign out")
			await SignOutAsync();
	}

	private async Task EditDisplayNameAsync()
	{
		if (_currentProfile is null)
			return;

		var name = await DisplayPromptAsync(
			"Edit display name",
			"Your bandmates will see this name.",
			initialValue: _currentProfile.DisplayName,
			maxLength: 80);
		if (name is null)
			return;
		if (string.IsNullOrWhiteSpace(name))
		{
			await DisplayAlertAsync("Name required", "Enter a display name.", "OK");
			return;
		}

		try
		{
			_currentProfile = await _backend.UpdateProfileNameAsync(name);
			UpdateProfileHeader();
			if (_hasBand)
				await LoadChatHistoryAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not update profile", ex.Message, "OK");
		}
	}

	private async Task ChangeProfilePictureAsync()
	{
		try
		{
			var file = await FilePicker.Default.PickAsync(new PickOptions
			{
				PickerTitle = "Choose a profile picture",
				FileTypes = FilePickerFileType.Images
			});
			if (file is null)
				return;

			var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
			var contentType = extension switch
			{
				".jpg" or ".jpeg" => "image/jpeg",
				".png" => "image/png",
				".webp" => "image/webp",
				_ => throw new InvalidOperationException("Choose a JPG, PNG, or WebP image.")
			};

			await using var stream = await file.OpenReadAsync();
			_currentProfile = await _backend.UploadProfilePictureAsync(stream, contentType);
			_currentAvatarUrl = await _backend.CreateProfileAvatarUrlAsync(
				_currentProfile.AvatarPath,
				_currentProfile.AvatarStorageProvider);
			UpdateProfileHeader();
			if (_hasBand)
				await LoadChatHistoryAsync();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not update profile picture", ex.Message, "OK");
		}
	}

	private async Task SignOutAsync()
	{
		try
		{
			await _notifications.SyncRemotePushTokenAsync(false);
			_notifications.CancelEventReminders();
			await _backend.SignOutAsync();
			StopChatAutoRefresh();
			_messages.Clear();
			_chatHistory.Clear();
			_pendingRealtimeMessages.Clear();
			_pendingDeletedMessageIds.Clear();
			_profilesByUserId.Clear();
			_chatPhotoUrls.Clear();
			_showPinnedOnly = false;
			PinnedFilterButton.Text = "Pinned";
			_hasBand = false;
			ClearSelectedChatPhoto();
			UpdateVisiblePanels();
			EmailEntry.Text = string.Empty;
			LoadRememberedSignIn();
		}
		catch (Exception ex)
		{
			await DisplayAlertAsync("Could not sign out", ex.Message, "OK");
		}
	}

	private void UpdateProfileHeader()
	{
		if (_currentProfile is null)
			return;

		ProfileButton.Text = _currentProfile.DisplayName;
		ProfileInitialsLabel.Text = GetInitials(_currentProfile.DisplayName);
		var avatarUri = GetProfileAvatarUri(_currentAvatarUrl);
		if (avatarUri is not null)
		{
			ProfileAvatarImage.Source = ImageSource.FromUri(avatarUri);
			ProfileAvatarImage.IsVisible = true;
		}
		else
		{
			ProfileAvatarImage.Source = null;
			ProfileAvatarImage.IsVisible = false;
		}
	}

	private void UpdateBandChatTitle()
	{
		BandChatTitleLabel.Text = string.IsNullOrWhiteSpace(_currentBandName)
			? "BAND CHAT"
			: $"{_currentBandName} / CHAT";
	}

	private void OnMessageReceived(object? sender, BandMessage message)
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			if (_isLoadingChatHistory)
			{
				_pendingRealtimeMessages.Add(message);
				return;
			}

			if (_chatHistory.Any(existing => existing.Id == message.Id))
				return;

			var chatMessage = ToChatMessage(message);
			var historyIndex = _chatHistory.FindIndex(existing => CompareMessages(existing, chatMessage) > 0);
			if (historyIndex < 0)
				historyIndex = _chatHistory.Count;
			_chatHistory.Insert(historyIndex, chatMessage);
			if (!_showPinnedOnly)
			{
				var visibleIndex = 0;
				while (visibleIndex < _messages.Count && CompareMessages(_messages[visibleIndex], chatMessage) <= 0)
					visibleIndex++;
				_messages.Insert(visibleIndex, chatMessage);
				if (visibleIndex == _messages.Count - 1)
					MessagesView.ScrollTo(chatMessage, position: ScrollToPosition.End, animate: true);
			}
		});
	}

	private void OnMessageDeleted(object? sender, long messageId)
	{
		MainThread.BeginInvokeOnMainThread(() => RemoveDeletedMessage(messageId));
	}

	private void RemoveDeletedMessage(long messageId)
	{
		if (_isLoadingChatHistory)
			_pendingDeletedMessageIds.Add(messageId);
		_pendingRealtimeMessages.RemoveAll(message => message.Id == messageId);
		_chatHistory.RemoveAll(message => message.Id == messageId);
		var visibleMessage = _messages.FirstOrDefault(message => message.Id == messageId);
		if (visibleMessage is not null)
			_messages.Remove(visibleMessage);
	}

	private static int CompareMessages(ChatMessageViewModel first, ChatMessageViewModel second)
	{
		var timeComparison = first.CreatedAt.CompareTo(second.CreatedAt);
		return timeComparison != 0 ? timeComparison : first.Id.CompareTo(second.Id);
	}

	private static string GetInitials(string name)
	{
		var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length == 0)
			return "?";
		return parts.Length == 1
			? parts[0][0].ToString().ToUpperInvariant()
			: string.Concat(parts[0][0], parts[^1][0]).ToUpperInvariant();
	}

	private static Uri? GetProfileAvatarUri(string? value)
	{
		if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed))
			return null;

		if (parsed.Scheme != Uri.UriSchemeHttps || !IsTrustedStorageUrl(parsed, SupabaseSettings.ProfileAvatarBucket))
			return null;

		return parsed;
	}

	private static bool IsTrustedStorageUrl(Uri uri, string bucket)
	{
		if (uri.Host.EndsWith(".backblazeb2.com", StringComparison.OrdinalIgnoreCase))
			return true;

		return string.Equals(uri.Host, new Uri(SupabaseSettings.Url).Host, StringComparison.OrdinalIgnoreCase)
			&& uri.AbsolutePath.StartsWith($"/storage/v1/object/sign/{bucket}/", StringComparison.Ordinal);
	}
}
