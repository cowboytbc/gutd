using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GUTDManager.Models;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Platform;
using Supabase.Postgrest;
using Supabase.Gotrue;
using Supabase.Realtime.PostgresChanges;
using static Supabase.Realtime.PostgresChanges.PostgresChangesOptions;

namespace GUTDManager.Services;

public sealed class BandBackend
{
	private static readonly TimeSpan AuthenticationTimeout = TimeSpan.FromSeconds(20);
	private static readonly HttpClient AvatarHttpClient = new();
	private static readonly HttpClient LargeUploadHttpClient = new() { Timeout = TimeSpan.FromHours(1) };
	private static readonly HttpClient ApiHttpClient = CreateApiHttpClient();
	private static readonly string[] LibraryFileCategories =
		["photos", "videos", "music", "recording_sessions", "backing_tracks"];
	private const int MaximumAvatarImageDimension = 1024;
	private readonly Supabase.Client _client = new(
		SupabaseSettings.Url,
		SupabaseSettings.PublishableKey,
		new Supabase.SupabaseOptions
		{
			HttpClient = ApiHttpClient,
			StorageClientOptions = new Supabase.Storage.ClientOptions
			{
				HttpRequestTimeout = TimeSpan.FromSeconds(20),
				HttpUploadTimeout = TimeSpan.FromMinutes(5),
				HttpDownloadTimeout = TimeSpan.FromMinutes(5)
			},
			AutoRefreshToken = true,
			AutoConnectRealtime = false,
			SessionHandler = new AppFileSessionPersistence()
		});
	private readonly SemaphoreSlim _initializationGate = new(1, 1);
	private bool _initialized;
	private Guid? _bandId;
	private Supabase.Realtime.RealtimeChannel? _messageChannel;

	public event EventHandler<BandMessage>? MessageReceived;
	public event EventHandler<long>? MessageDeleted;

	private static HttpClient CreateApiHttpClient()
	{
#if ANDROID
		return new HttpClient(new Xamarin.Android.Net.AndroidMessageHandler())
		{
			Timeout = AuthenticationTimeout
		};
#else
		return new HttpClient
		{
			Timeout = AuthenticationTimeout
		};
#endif
	}

	public bool IsSignedIn => _client.Auth.CurrentUser is not null;

	public async Task InitializeAsync()
	{
		if (_initialized)
			return;

		await _initializationGate.WaitAsync();
		try
		{
			if (_initialized)
				return;

			await _client.Auth.LoadSessionAsync();
			_initialized = true;
		}
		finally
		{
			_initializationGate.Release();
		}
	}

	public async Task SignInAsync(string email, string password)
	{
		await InitializeAsync();
		await _client.Auth.SignInWithPassword(email, password);
	}

	public async Task SignUpAsync(string email, string password, string? displayName = null)
	{
		await InitializeAsync();
		var profileName = string.IsNullOrWhiteSpace(displayName)
			? email.Split('@')[0]
			: displayName.Trim();
		await _client.Auth.SignUpAsync(
			Supabase.Gotrue.Constants.SignUpType.Email,
			email,
			password,
			new SignUpOptions
			{
				Data = new Dictionary<string, object> { ["display_name"] = profileName }
		});
	}

	public async Task<BandProfile> GetCurrentProfileAsync()
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in to access your profile.");
		var userId = RequireUserId(user);
		var result = await _client.From<BandProfile>()
			.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
			.Limit(1)
			.Get();
		var profile = result.Models.FirstOrDefault();
		if (profile is not null)
			return profile;

		var fallbackName = user.Email?.Split('@')[0];
		profile = new BandProfile
		{
			UserId = userId,
			DisplayName = string.IsNullOrWhiteSpace(fallbackName) ? "Band member" : fallbackName
		};
		await _client.From<BandProfile>().Insert(profile);
		return profile;
	}

	public async Task<List<BandProfileViewModel>> LoadBandProfilesAsync()
	{
		await InitializeAsync();
		var result = await _client.From<BandProfile>().Get();
		var profiles = new List<BandProfileViewModel>(result.Models.Count);
		foreach (var profile in result.Models)
		{
			profiles.Add(new BandProfileViewModel
			{
				UserId = profile.UserId,
				DisplayName = profile.DisplayName,
				AvatarUrl = await CreateProfileAvatarUrlAsync(profile.AvatarPath, profile.AvatarStorageProvider)
			});
		}

		return profiles;
	}

	public Task<string?> CreateProfileAvatarUrlAsync(string? avatarPath, string storageProvider = "supabase")
	{
		return CreateSignedAvatarUrlAsync(avatarPath, storageProvider);
	}

	public async Task<BandProfile> UpdateProfileNameAsync(string displayName)
	{
		if (string.IsNullOrWhiteSpace(displayName))
			throw new ArgumentException("A display name is required.", nameof(displayName));

		var profile = await GetCurrentProfileAsync();
		profile.DisplayName = displayName.Trim();
		await _client.From<BandProfile>().Update(profile);
		return profile;
	}

	public async Task<BandProfile> UpdateNotificationSettingsAsync(BandProfile profile)
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before saving notification settings.");
		if (!string.Equals(profile.UserId, RequireUserId(user), StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("You can only update your own notification settings.");

		await _client.From<BandProfile>().Update(profile);
		return profile;
	}

	public async Task SavePushTokenAsync(string token, string platform)
	{
		if (string.IsNullOrWhiteSpace(token))
			throw new ArgumentException("A push token is required.", nameof(token));

		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before registering this device.");
		var userId = RequireUserId(user);
		var existing = await _client.From<BandPushToken>()
			.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
			.Filter("token", Supabase.Postgrest.Constants.Operator.Equals, token)
			.Limit(1)
			.Get();
		var pushToken = existing.Models.FirstOrDefault();
		if (pushToken is null)
		{
			await _client.From<BandPushToken>().Insert(new BandPushToken
			{
				UserId = userId,
				Token = token,
				Platform = platform,
				UpdatedAt = DateTime.UtcNow
			});
			return;
		}

		pushToken.Platform = platform;
		pushToken.UpdatedAt = DateTime.UtcNow;
		await _client.From<BandPushToken>().Update(pushToken);
	}

	public async Task RemovePushTokenAsync(string token)
	{
		if (string.IsNullOrWhiteSpace(token))
			return;

		await InitializeAsync();
		var user = _client.Auth.CurrentUser;
		if (user is null)
			return;

		var existing = await _client.From<BandPushToken>()
			.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, RequireUserId(user))
			.Filter("token", Supabase.Postgrest.Constants.Operator.Equals, token)
			.Limit(1)
			.Get();
		var pushToken = existing.Models.FirstOrDefault();
		if (pushToken is not null)
			await _client.From<BandPushToken>().Delete(pushToken);
	}

	public async Task<BandProfile> UploadProfilePictureAsync(Stream image, string contentType)
	{
		if (contentType is not ("image/jpeg" or "image/png" or "image/webp"))
			throw new ArgumentException("Choose a JPG, PNG, or WebP image.", nameof(contentType));

		const int maximumImageSize = 50 * 1024 * 1024;
		await using var buffer = new MemoryStream();
		var chunk = new byte[80 * 1024];
		int bytesRead;
		while ((bytesRead = await image.ReadAsync(chunk.AsMemory(0, chunk.Length))) > 0)
		{
			if (buffer.Length + bytesRead > maximumImageSize)
				throw new InvalidOperationException("Choose an image 50 MB or smaller.");
			await buffer.WriteAsync(chunk.AsMemory(0, bytesRead));
		}

		if (buffer.Length == 0)
			throw new InvalidOperationException("The selected image is empty.");

		var optimizedImage = await Task.Run(() => OptimizeAvatarImage(buffer, contentType));
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before changing your profile picture.");
		var userId = RequireUserId(user);
		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		var objectPath = $"{userId}/avatar";
		var imageBytes = optimizedImage ?? buffer.GetBuffer();
		var imageLength = optimizedImage?.Length ?? checked((int)buffer.Length);
		var storageProvider = await UploadWithFallbackAsync(
			"avatar",
			SupabaseSettings.ProfileAvatarBucket,
			objectPath,
			imageBytes,
			imageLength,
			contentType,
			accessToken,
			upsert: true);

		var profile = await GetCurrentProfileAsync();
		profile.AvatarPath = objectPath;
		profile.AvatarStorageProvider = storageProvider;
		await _client.From<BandProfile>().Update(profile);
		return profile;
	}

	private static byte[]? OptimizeAvatarImage(MemoryStream image, string contentType)
	{
		var format = contentType switch
		{
			"image/jpeg" => ImageFormat.Jpeg,
			"image/png" => ImageFormat.Png,
			_ => (ImageFormat?)null
		};
		if (format is null)
			return null;

		image.Position = 0;
		using var decodedImage = PlatformImage.FromStream(image, format.Value);
		if (Math.Max(decodedImage.Width, decodedImage.Height) <= MaximumAvatarImageDimension)
			return null;

		using var resizedImage = decodedImage.Downsize(MaximumAvatarImageDimension);
		using var output = new MemoryStream();
		resizedImage.Save(
			output,
			format.Value,
			format == ImageFormat.Jpeg ? 0.92f : 1f);
		return output.ToArray();
	}

	private async Task<string?> CreateSignedAvatarUrlAsync(string? avatarPath, string storageProvider)
	{
		if (string.IsNullOrWhiteSpace(avatarPath))
			return null;

		var pathParts = avatarPath.Split('/');
		if (pathParts.Length != 2 || !Guid.TryParse(pathParts[0], out _) || pathParts[1] != "avatar")
			throw new InvalidOperationException("The saved profile picture path is invalid.");

		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		if (storageProvider == "backblaze")
			return await CreateBackblazeDownloadUrlAsync("avatar", avatarPath);
		if (storageProvider != "supabase")
			throw new InvalidOperationException("The saved profile picture storage provider is invalid.");

		var encodedPath = string.Join("/", pathParts.Select(Uri.EscapeDataString));
		var signUrl = $"{SupabaseSettings.Url}/storage/v1/object/sign/{SupabaseSettings.ProfileAvatarBucket}/{encodedPath}";
		using var request = new HttpRequestMessage(HttpMethod.Post, signUrl);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
		request.Content = new StringContent("{\"expiresIn\":86400}", Encoding.UTF8, "application/json");

		using var response = await AvatarHttpClient.SendAsync(request);
		var responseBody = await response.Content.ReadAsStringAsync();
		if (!response.IsSuccessStatusCode)
			throw new InvalidOperationException($"Could not create a profile picture link ({(int)response.StatusCode}): {responseBody}");

		using var document = JsonDocument.Parse(responseBody);
		if (!document.RootElement.TryGetProperty("signedURL", out var signedUrlElement)
			&& !document.RootElement.TryGetProperty("signedUrl", out signedUrlElement))
		{
			throw new InvalidOperationException("Supabase did not return a signed profile picture link.");
		}

		var signedUrl = signedUrlElement.GetString();
		if (string.IsNullOrWhiteSpace(signedUrl))
			throw new InvalidOperationException("Supabase returned an empty profile picture link.");
		if (Uri.TryCreate(signedUrl, UriKind.Absolute, out var absoluteUrl))
			return absoluteUrl.ToString();

		var storageRelativeUrl = signedUrl.StartsWith("/storage/v1/", StringComparison.Ordinal)
			? signedUrl
			: $"/storage/v1{(signedUrl.StartsWith("/", StringComparison.Ordinal) ? signedUrl : $"/{signedUrl}")}";
		return $"{SupabaseSettings.Url}{storageRelativeUrl}";
	}

	public async Task SignOutAsync()
	{
		_messageChannel?.Unsubscribe();
		_messageChannel = null;
		await _client.Auth.SignOut();
		_bandId = null;
	}

	public async Task<Guid?> GetCurrentBandIdAsync()
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in to access the band workspace.");
		var userId = RequireUserId(user);
		var membership = await FindMembershipAsync(userId);
		_bandId = membership?.BandId;
		return _bandId;
	}

	public async Task<string> GetBandNameAsync(Guid bandId)
	{
		await InitializeAsync();
		var result = await _client.From<BandSpace>()
			.Filter("id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Limit(1)
			.Get();
		return result.Models.FirstOrDefault()?.Name
			?? throw new InvalidOperationException("The band could not be found or you no longer have access.");
	}

	public async Task<BandAccessRequest?> RequestBandAccessAsync(bool retry = false)
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before requesting access.");
		await _client.Rpc("request_band_access", new Dictionary<string, object> { ["p_retry"] = retry });
		var result = await _client.From<BandAccessRequest>()
			.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, RequireUserId(user))
			.Limit(1)
			.Get();
		return result.Models.FirstOrDefault();
	}

	public async Task<List<BandAccessRequest>> LoadAccessRequestsAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Only band members can review requests.");
		var result = await _client.From<BandAccessRequest>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Filter("status", Supabase.Postgrest.Constants.Operator.Equals, "pending")
			.Get();
		return result.Models;
	}

	public async Task ReviewAccessRequestAsync(string userId, bool approve)
	{
		await InitializeAsync();
		await _client.Rpc("review_band_access", new Dictionary<string, object>
		{
			["p_user_id"] = userId,
			["p_approve"] = approve
		});
	}

	public async Task<List<BandEvent>> LoadEventsAsync(string eventType = "event")
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view the calendar.");
		var result = await _client.From<BandEvent>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Filter("event_type", Supabase.Postgrest.Constants.Operator.Equals, eventType)
			.Order("starts_at", Supabase.Postgrest.Constants.Ordering.Ascending)
			.Limit(100)
			.Get();
		return result.Models;
	}

	public async Task<List<BandEvent>> LoadUpcomingReminderEventsAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to schedule event reminders.");
		var result = await _client.From<BandEvent>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Filter(
				"starts_at",
				Supabase.Postgrest.Constants.Operator.GreaterThan,
				DateTime.UtcNow.ToString("O"))
			.Order("starts_at", Supabase.Postgrest.Constants.Ordering.Ascending)
			.Limit(100)
			.Get();
		return result.Models
			.Where(item => item.BookingStatus is not ("cancelled" or "completed"))
			.ToList();
	}

	public async Task CreateEventAsync(string title, DateTime startsAt, string location, string timeZone)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding events.");
		await _client.From<BandEvent>().Insert(new BandEvent
		{
			BandId = bandId,
			Title = title.Trim(),
			StartsAt = startsAt,
			TimeZone = timeZone,
			Location = location.Trim()
		});
	}

	public async Task DeleteEventAsync(Guid eventId)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before deleting events.");
		var result = await _client.From<BandEvent>()
			.Filter("id", Supabase.Postgrest.Constants.Operator.Equals, eventId.ToString())
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Filter("event_type", Supabase.Postgrest.Constants.Operator.Equals, "event")
			.Delete();
		if (result.Models.Count == 0)
			throw new InvalidOperationException("The event was not deleted. It may no longer exist, or event deletion may not be enabled.");
	}

	public async Task CreateShowAsync(
		string title,
		DateTime startsAt,
		string location,
		string bookingStatus,
		Guid? promoterContactId,
		string ticketUrl,
		string timeZone)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding shows.");
		await _client.From<BandEvent>().Insert(new BandEvent
		{
			BandId = bandId,
			Title = title.Trim(),
			StartsAt = startsAt,
			TimeZone = timeZone,
			Location = location.Trim(),
			EventType = "show",
			BookingStatus = bookingStatus,
			PromoterContactId = promoterContactId,
			TicketUrl = ticketUrl.Trim()
		});
	}

	public async Task<List<BandContact>> LoadContactsAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view contacts.");
		var result = await _client.From<BandContact>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Order("name", Supabase.Postgrest.Constants.Ordering.Ascending)
			.Limit(200)
			.Get();
		return result.Models;
	}

	public async Task CreateContactAsync(BandContact contact)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding contacts.");
		if (string.IsNullOrWhiteSpace(contact.Name))
			throw new ArgumentException("A contact name is required.", nameof(contact));

		contact.BandId = bandId;
		contact.Name = contact.Name.Trim();
		contact.Organization = contact.Organization.Trim();
		contact.Category = contact.Category.Trim();
		contact.Email = contact.Email.Trim();
		contact.Phone = contact.Phone.Trim();
		contact.Notes = contact.Notes.Trim();
		contact.CreatedAt = DateTime.UtcNow;
		await _client.From<BandContact>().Insert(contact);
	}

	public async Task<List<BandSong>> LoadSongsAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view songs.");
		var result = await _client.From<BandSong>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Order("title", Supabase.Postgrest.Constants.Ordering.Ascending)
			.Limit(500)
			.Get();
		return result.Models;
	}

	public async Task CreateSongAsync(string title, string notes)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding songs.");
		if (string.IsNullOrWhiteSpace(title))
			throw new ArgumentException("A song title is required.", nameof(title));

		await _client.From<BandSong>().Insert(new BandSong
		{
			BandId = bandId,
			Title = title.Trim(),
			Notes = notes.Trim()
		});
	}

	public async Task<List<BandSetlistViewModel>> LoadSetlistsAsync(
		IReadOnlyCollection<BandSong> songs,
		IReadOnlyCollection<BandEvent> shows)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view setlists.");
		var setlists = await _client.From<BandSetlist>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Order("title", Supabase.Postgrest.Constants.Ordering.Ascending)
			.Limit(200)
			.Get();
		var songTitles = songs.ToDictionary(song => song.Id, song => song.Title);
		var showsById = shows.ToDictionary(show => show.Id);
		var links = await _client.From<BandSetlistSong>()
			.Limit(1000)
			.Get();

		return setlists.Models.Select(setlist =>
		{
			var setlistSongs = links.Models
				.Where(link => link.SetlistId == setlist.Id)
				.OrderBy(link => link.Position)
				.Where(link => songTitles.ContainsKey(link.SongId))
				.Select(link => songTitles[link.SongId]);
			showsById.TryGetValue(setlist.EventId ?? Guid.Empty, out var show);
			return new BandSetlistViewModel
			{
				Id = setlist.Id,
				Title = setlist.Title,
				SongsSummary = string.Join(" · ", setlistSongs),
				LinkedShowTitle = show?.Title ?? string.Empty,
				ShowDate = show?.StartsAt
			};
		}).ToList();
	}

	public async Task CreateSetlistAsync(string title, Guid? eventId)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding setlists.");
		if (string.IsNullOrWhiteSpace(title))
			throw new ArgumentException("A setlist name is required.", nameof(title));

		await _client.From<BandSetlist>().Insert(new BandSetlist
		{
			BandId = bandId,
			Title = title.Trim(),
			EventId = eventId
		});
	}

	public async Task AddSongToSetlistAsync(Guid setlistId, Guid songId)
	{
		if (setlistId == Guid.Empty || songId == Guid.Empty)
			throw new ArgumentException("Choose both a setlist and a song.");

		_ = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before editing setlists.");
		var existingLinks = await _client.From<BandSetlistSong>()
			.Filter("setlist_id", Supabase.Postgrest.Constants.Operator.Equals, setlistId.ToString())
			.Order("position", Supabase.Postgrest.Constants.Ordering.Descending)
			.Limit(1000)
			.Get();
		if (existingLinks.Models.Any(link => link.SongId == songId))
			throw new InvalidOperationException("That song is already in this setlist.");

		var position = existingLinks.Models.FirstOrDefault()?.Position + 1 ?? 1;
		await _client.From<BandSetlistSong>().Insert(new BandSetlistSong
		{
			SetlistId = setlistId,
			SongId = songId,
			Position = position
		});
	}

	public async Task<List<BandTask>> LoadTasksAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view tasks.");
		var result = await _client.From<BandTask>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Order("created_at", Supabase.Postgrest.Constants.Ordering.Descending)
			.Limit(100)
			.Get();
		return result.Models;
	}

	public async Task CreateTaskAsync(string title, DateTime? dueAt)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before adding tasks.");
		await _client.From<BandTask>().Insert(new BandTask
		{
			BandId = bandId,
			Title = title.Trim(),
			DueAt = dueAt,
			Status = "open"
		});
	}

	public async Task ToggleTaskAsync(BandTask task)
	{
		var updatedTask = new BandTask
		{
			Id = task.Id,
			BandId = task.BandId,
			Title = task.Title,
			Details = task.Details,
			DueAt = task.DueAt,
			Status = task.Status == "done" ? "open" : "done"
		};
		await _client.From<BandTask>().Update(updatedTask);
		task.Status = updatedTask.Status;
	}

	public async Task<BandManagerReply> AskBandManagerAsync(string question, bool webResearch)
	{
		await InitializeAsync();
		var bandId = await GetCurrentBandIdAsync();
		if (!bandId.HasValue)
			throw new InvalidOperationException("Create or join a band before using the AI manager.");

		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		var options = new Supabase.Functions.Client.InvokeFunctionOptions
		{
			Body = new Dictionary<string, object>
			{
				["question"] = question,
				["webResearch"] = webResearch
			}
		};
		return await _client.Functions.Invoke<BandManagerReply>(
			"band-manager",
			token: accessToken,
			options: options)
			?? throw new InvalidOperationException("The AI manager returned no response.");
	}

	public async Task<List<BandMessage>> LoadMessagesAsync(bool pinnedOnly = false)
	{
		await InitializeAsync();
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view chat.");
		var query = _client
			.From<BandMessage>()
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString());
		if (pinnedOnly)
			query = query.Filter("is_pinned", Supabase.Postgrest.Constants.Operator.Equals, "true");
		var result = await query
			.Order("created_at", Supabase.Postgrest.Constants.Ordering.Descending)
			.Order("id", Supabase.Postgrest.Constants.Ordering.Descending)
			.Limit(100)
			.Get();

		return result.Models
			.OrderBy(message => message.CreatedAt)
			.ThenBy(message => message.Id)
			.ToList();
	}

	public async Task SendMessageAsync(string text)
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before sending messages.");
		var userId = RequireUserId(user);
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before sending messages.");

		await _client.From<BandMessage>().Insert(new BandMessage
		{
			BandId = bandId,
			SenderId = userId,
			SenderEmail = user.Email ?? "Band member",
			Body = text.Trim()
		});
	}

	public async Task SendChatAttachmentAsync(Stream file, string fileName, string? caption, IProgress<long>? progress = null)
	{
		await InitializeAsync();
		if (caption?.Trim().Length > 4000)
			throw new ArgumentException("Attachment captions must be 4000 characters or fewer.", nameof(caption));
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before sending a file.");
		var userId = RequireUserId(user);
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before sending a file.");
		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		fileName = Path.GetFileName(fileName);
		if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255)
			throw new InvalidOperationException("Choose a file with a name of at most 255 characters.");
		var extension = Path.GetExtension(fileName).ToLowerInvariant();
		var fileType = ChatAttachmentTypes.GetFileType(fileName);
		var objectPath = $"{bandId}/{userId}/{Guid.NewGuid():N}{extension}";
		var storageProvider = await UploadFileStreamAsync(
			"chat",
			SupabaseSettings.ChatPhotosBucket,
			objectPath,
			file,
			fileType.ContentType,
			accessToken,
			progress);

		try
		{
			await _client.From<BandMessage>().Insert(new BandMessage
			{
				BandId = bandId,
				SenderId = userId,
				SenderEmail = user.Email ?? "Band member",
				Body = string.IsNullOrWhiteSpace(caption) ? (fileType.Kind == "photo" ? "Photo" : "Attachment") : caption.Trim(),
				ImagePath = objectPath,
				ImageStorageProvider = storageProvider,
				AttachmentName = fileName,
				AttachmentKind = fileType.Kind
			});
		}
		catch (Exception insertException)
		{
			BandMessage? savedMessage;
			try
			{
				var result = await _client.From<BandMessage>()
					.Filter("image_path", Supabase.Postgrest.Constants.Operator.Equals, objectPath)
					.Limit(1)
					.Get();
				savedMessage = result.Models.FirstOrDefault();
			}
			catch (Exception checkException)
			{
				throw new InvalidOperationException(
					$"The file uploaded, but the message could not be confirmed. Check chat before trying again. Details: {checkException.Message}",
					insertException);
			}
			if (savedMessage is not null)
				throw new InvalidOperationException("The attachment may have been sent. Check chat before trying again.", insertException);
			try
			{
				if (storageProvider == "backblaze")
					await DeleteUnregisteredBackblazeObjectAsync("chat", objectPath);
				else if (!await DeleteStorageObjectAsync(SupabaseSettings.ChatPhotosBucket, objectPath, accessToken))
					throw new InvalidOperationException("Supabase did not confirm that the uploaded copy was removed.");
			}
			catch (Exception cleanupException)
			{
				throw new InvalidOperationException($"The attachment could not be sent and its uploaded copy could not be removed: {cleanupException.Message}", insertException);
			}
			throw new InvalidOperationException($"The attachment could not be sent: {insertException.Message}", insertException);
		}
	}

	public async Task SetMessagePinnedAsync(long messageId, bool isPinned)
	{
		await InitializeAsync();
		_ = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before pinning messages.");
		await _client.Rpc(
			"set_band_message_pinned",
			new Dictionary<string, object>
			{
				["p_message_id"] = messageId,
				["p_is_pinned"] = isPinned
			});
	}

	public async Task DeleteMessageAsync(long messageId)
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before deleting a message.");
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before deleting messages.");
		var userId = RequireUserId(user);
		var existing = await _client.From<BandMessage>()
			.Filter("id", Supabase.Postgrest.Constants.Operator.Equals, messageId.ToString())
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Limit(1)
			.Get();
		var message = existing.Models.FirstOrDefault()
			?? throw new InvalidOperationException("The message no longer exists or cannot be deleted.");
		var isOwn = message.SenderId == userId;
		var isReminder = message.SenderId is null && message.SenderEmail == "MANAGER"
			&& message.Body.StartsWith("Calendar reminder: ", StringComparison.Ordinal)
			&& string.IsNullOrEmpty(message.ImagePath);
		if (!isOwn && !isReminder)
			throw new InvalidOperationException("You cannot delete this message.");
		if (!string.IsNullOrWhiteSpace(message.ImagePath))
		{
			var accessToken = _client.Auth.CurrentSession?.AccessToken;
			if (string.IsNullOrWhiteSpace(accessToken))
				throw new InvalidOperationException("Your session expired. Sign in again.");
			await _client.Rpc("finalize_chat_photo_delete", new Dictionary<string, object>
			{
				["p_message_id"] = messageId,
				["p_check_only"] = true
			});
			if (message.ImageStorageProvider == "backblaze")
				await DeleteBackblazeObjectAsync(new { action = "delete-object", messageId });
			else if (message.ImageStorageProvider == "supabase")
				await DeleteStorageObjectAsync(SupabaseSettings.ChatPhotosBucket, message.ImagePath, accessToken);
			else
				throw new InvalidOperationException("The saved attachment storage provider is invalid.");
			try
			{
				await _client.Rpc("finalize_chat_photo_delete", new Dictionary<string, object>
				{
					["p_message_id"] = messageId,
					["p_check_only"] = false
				});
			}
			catch (Exception ex)
			{
				throw new InvalidOperationException($"The attachment message could not be fully deleted. You can try again: {ex.Message}", ex);
			}
			return;
		}
		var result = await _client.From<BandMessage>()
			.Filter("id", Supabase.Postgrest.Constants.Operator.Equals, messageId.ToString())
			.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
			.Delete();
		if (result.Models.Count == 0)
			throw new InvalidOperationException("The message was not deleted. It may no longer exist, or message deletion may not be enabled.");
	}

	public async Task<List<BandFile>> LoadFilesAsync()
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band to view files.");
		const int pageSize = 200;
		var files = new List<BandFile>();
		while (true)
		{
			var result = await _client.From<BandFile>()
				.Filter("band_id", Supabase.Postgrest.Constants.Operator.Equals, bandId.ToString())
				.Order("created_at", Supabase.Postgrest.Constants.Ordering.Descending)
				.Order("id", Supabase.Postgrest.Constants.Ordering.Descending)
				.Range(files.Count, files.Count + pageSize - 1)
				.Get();
			files.AddRange(result.Models);
			if (result.Models.Count < pageSize)
				return files;
		}
	}

	public async Task<bool> IsCurrentBandManagerAsync()
	{
		await InitializeAsync();
		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in to access the band workspace.");
		var membership = await FindMembershipAsync(RequireUserId(user))
			?? throw new InvalidOperationException("Your band membership could not be found.");
		if (membership.Role is not ("owner" or "manager" or "member"))
			throw new InvalidOperationException("Your band role could not be determined.");
		return membership.Role is "owner" or "manager";
	}

	public async Task DeleteBandFileAsync(BandFile file)
	{
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before deleting files.");
		if (file.BandId != bandId || !await IsCurrentBandManagerAsync())
			throw new InvalidOperationException("Only a band manager can delete this file.");
		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		await _client.Rpc("finalize_band_file_delete", new Dictionary<string, object>
		{
			["p_file_id"] = file.Id,
			["p_check_only"] = true
		});

		if (file.StorageProvider == "backblaze")
		{
			await DeleteBackblazeObjectAsync(new { action = "delete-object", fileId = file.Id });
		}
		else if (file.StorageProvider == "supabase")
		{
			var deleteUrl = $"{SupabaseSettings.Url}/storage/v1/object/{SupabaseSettings.BandFilesBucket}";
			using var request = new HttpRequestMessage(HttpMethod.Delete, deleteUrl);
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
			request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
			request.Content = new StringContent(JsonSerializer.Serialize(new { prefixes = new[] { file.StoragePath } }), Encoding.UTF8, "application/json");
			using var response = await AvatarHttpClient.SendAsync(request);
			var responseBody = await response.Content.ReadAsStringAsync();
			if (!response.IsSuccessStatusCode)
				throw new InvalidOperationException($"Could not remove the stored file ({(int)response.StatusCode}): {responseBody}");
			using var document = JsonDocument.Parse(responseBody);
			if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 1)
				throw new InvalidOperationException("Supabase returned an unexpected response when deleting the stored file.");
		}
		else
		{
			throw new InvalidOperationException("The saved file storage provider is invalid.");
		}

		try
		{
			await _client.Rpc("finalize_band_file_delete", new Dictionary<string, object>
			{
				["p_file_id"] = file.Id,
				["p_check_only"] = false
			});
		}
		catch (Exception ex)
		{
			throw new InvalidOperationException($"The file or its Vault card could not be removed. You can try again. Details: {ex.Message}", ex);
		}
	}

	public async Task<BandFile> UploadBandFileAsync(Stream file, string fileName, string contentType, string category, string folderPath = "", IProgress<long>? progress = null)
	{
		if (string.IsNullOrWhiteSpace(fileName))
			throw new ArgumentException("Choose a file with a name.", nameof(fileName));
		if (!LibraryFileCategories.Contains(category, StringComparer.Ordinal))
			throw new ArgumentException("Choose a valid library category.", nameof(category));
		if (folderPath.Length > 1024 || folderPath.Contains('\\')
			|| (folderPath.Length > 0 && (category != "recording_sessions"
				|| folderPath.Split('/').Any(part => string.IsNullOrEmpty(part) || part is "." or ".."))))
			throw new ArgumentException("The recording folder path is invalid.", nameof(folderPath));
		if (string.IsNullOrWhiteSpace(contentType))
			contentType = "application/octet-stream";

		var user = _client.Auth.CurrentUser
			?? throw new InvalidOperationException("Sign in before uploading a file.");
		var bandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before uploading files.");
		var userId = RequireUserId(user);
		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		var safeFileName = Path.GetFileName(fileName);
		if (string.IsNullOrWhiteSpace(safeFileName)
			|| safeFileName is "." or ".."
			|| safeFileName.Length > 255)
		{
			throw new ArgumentException("Choose a file with a valid name up to 255 characters.", nameof(fileName));
		}

		var objectPath = $"{bandId}/{userId}/{Guid.NewGuid():N}/{safeFileName}";
		var parsedContentType = MediaTypeHeaderValue.TryParse(contentType, out var parsedType)
			? parsedType.ToString()
			: "application/octet-stream";
		var storageProvider = await UploadFileStreamAsync(
			"vault",
			SupabaseSettings.BandFilesBucket,
			objectPath,
			file,
			parsedContentType,
			accessToken,
			progress);

		var record = new BandFile
		{
			BandId = bandId,
			StoragePath = objectPath,
			StorageProvider = storageProvider,
			FileName = safeFileName,
			Category = category,
			FolderPath = folderPath,
			UploadedBy = userId,
			CreatedAt = DateTime.UtcNow
		};
		try
		{
			var result = await _client.From<BandFile>().Insert(record);
			return result.Models.FirstOrDefault() ?? record;
		}
		catch (Exception insertException)
		{
			var reason = insertException is Supabase.Postgrest.Exceptions.PostgrestException postgrestException
				&& !string.IsNullOrWhiteSpace(postgrestException.Content)
				? postgrestException.Content
				: insertException.Message;
			try
			{
					if (storageProvider == "backblaze")
						await DeleteUnregisteredBackblazeObjectAsync("vault", objectPath);
					else
						await DeleteOwnBandFileObjectAsync(objectPath, accessToken);
			}
			catch (Exception cleanupException)
			{
				throw new AggregateException(
					$"The file uploaded, but saving its workspace record failed: {reason}. The uploaded object could not be removed: {cleanupException.Message}",
					insertException,
					cleanupException);
			}

			throw new InvalidOperationException(
				$"The file uploaded but could not be added to the workspace. The uploaded copy was removed. Reason: {reason}",
				insertException);
		}
	}

	public Task<string> CreateSignedBandFileUrlAsync(string storagePath, string storageProvider = "supabase") =>
		CreateSignedStorageFileUrlAsync(SupabaseSettings.BandFilesBucket, storagePath, storageProvider, "vault");

	public Task<string> CreateSignedChatPhotoUrlAsync(string storagePath, string storageProvider = "supabase") =>
		CreateSignedStorageFileUrlAsync(SupabaseSettings.ChatPhotosBucket, storagePath, storageProvider, "chat");

	private async Task<string> CreateSignedStorageFileUrlAsync(
		string bucket,
		string storagePath,
		string storageProvider,
		string kind)
	{
		var pathParts = storagePath.Split('/');
		if (pathParts.Length < 2
			|| !Guid.TryParse(pathParts[0], out var fileBandId)
			|| pathParts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
		{
			throw new InvalidOperationException("The saved file path is invalid.");
		}

		var currentBandId = await GetCurrentBandIdAsync()
			?? throw new InvalidOperationException("Create or join a band before opening files.");
		if (fileBandId != currentBandId)
			throw new InvalidOperationException("The saved file does not belong to the current band.");

		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		if (storageProvider == "backblaze")
			return await CreateBackblazeDownloadUrlAsync(kind, storagePath);
		if (storageProvider != "supabase")
			throw new InvalidOperationException("The saved file storage provider is invalid.");

		var signUrl = $"{SupabaseSettings.Url}/storage/v1/object/sign/{bucket}/{EncodeStoragePath(storagePath)}";
		using var request = new HttpRequestMessage(HttpMethod.Post, signUrl);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
		request.Content = new StringContent("{\"expiresIn\":3600}", Encoding.UTF8, "application/json");

		using var response = await AvatarHttpClient.SendAsync(request);
		var responseBody = await response.Content.ReadAsStringAsync();
		if (!response.IsSuccessStatusCode)
			throw new InvalidOperationException($"Could not create a file link ({(int)response.StatusCode}): {responseBody}");

		using var document = JsonDocument.Parse(responseBody);
		if (!document.RootElement.TryGetProperty("signedURL", out var signedUrlElement)
			&& !document.RootElement.TryGetProperty("signedUrl", out signedUrlElement))
		{
			throw new InvalidOperationException("Supabase did not return a signed file link.");
		}

		var signedUrl = signedUrlElement.GetString();
		if (string.IsNullOrWhiteSpace(signedUrl))
			throw new InvalidOperationException("Supabase returned an empty file link.");
		if (Uri.TryCreate(signedUrl, UriKind.Absolute, out var absoluteUrl))
			return absoluteUrl.ToString();

		var storageRelativeUrl = signedUrl.StartsWith("/storage/v1/", StringComparison.Ordinal)
			? signedUrl
			: $"/storage/v1{(signedUrl.StartsWith("/", StringComparison.Ordinal) ? signedUrl : $"/{signedUrl}")}";
		return $"{SupabaseSettings.Url}{storageRelativeUrl}";
	}

	private async Task<string> UploadFileStreamAsync(
		string kind, string bucket, string path, Stream file, string contentType, string accessToken, IProgress<long>? progress = null)
	{
		string? temporaryPath = null;
		FileStream? temporaryFile = null;
		try
		{
			Stream source = file;
			if (!file.CanSeek)
			{
				temporaryPath = Path.Combine(FileSystem.CacheDirectory, $"upload-{Guid.NewGuid():N}.tmp");
				temporaryFile = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
				await file.CopyToAsync(temporaryFile);
				temporaryFile.Position = 0;
				source = temporaryFile;
			}
			var size = source.Length - source.Position;
			if (size < 0 || size > 10_000_000_000_000L)
				throw new InvalidOperationException("Choose a valid file no larger than 10 TB.");
			if (size <= 50 * 1024 * 1024)
			{
				await using var buffer = new MemoryStream();
				await source.CopyToAsync(buffer);
				var uploaded = await UploadWithFallbackAsync(kind, bucket, path, buffer.GetBuffer(), checked((int)buffer.Length), contentType, accessToken);
				progress?.Report(size);
				return uploaded;
			}
			return await UploadMultipartAsync(kind, path, source, size, contentType, progress);
		}
		finally
		{
			if (temporaryFile is not null)
				await temporaryFile.DisposeAsync();
			if (temporaryPath is not null && File.Exists(temporaryPath))
				File.Delete(temporaryPath);
		}
	}

	private async Task<string> UploadMultipartAsync(string kind, string path, Stream source, long size, string contentType, IProgress<long>? progress = null)
	{
		using var preparation = await InvokeBackblazeStorageAsync(new { action = "prepare-upload", kind, path, contentType, sizeBytes = size });
		var target = preparation.RootElement;
		if (!target.TryGetProperty("provider", out var provider) || provider.GetString() != "backblaze"
			|| !target.TryGetProperty("multipart", out var multipart) || multipart.ValueKind != JsonValueKind.True
			|| !target.TryGetProperty("sessionId", out var sessionElement)
			|| !Guid.TryParse(sessionElement.GetString(), out var sessionId)
			|| !target.TryGetProperty("partSize", out var partElement) || !partElement.TryGetInt64(out var partSize)
			|| partSize < 5_000_000)
			throw new InvalidOperationException("The storage service returned an invalid large-upload session.");

		try
		{
			for (long offset = 0, number = 1; offset < size; offset += partSize, number++)
			{
				var length = Math.Min(partSize, size - offset);
				using var part = await InvokeBackblazeStorageAsync(new { action = "multipart-part", sessionId, partNumber = number });
				if (!part.RootElement.TryGetProperty("url", out var urlElement) || string.IsNullOrWhiteSpace(urlElement.GetString()))
					throw new InvalidOperationException("The storage service did not return an upload link.");
				var url = urlElement.GetString()!;
				ValidateBackblazeUrl(url);
				using var request = new HttpRequestMessage(HttpMethod.Put, url);
				request.Content = new StreamContent(new UploadPartStream(source, length, progress));
				request.Content.Headers.ContentLength = length;
				using var response = await LargeUploadHttpClient.SendAsync(request);
				if (!response.IsSuccessStatusCode)
					throw new InvalidOperationException($"Backblaze part upload failed ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync()}");
			}
		}
		catch (Exception ex)
		{
			try
			{
				using var abort = await InvokeBackblazeStorageAsync(new { action = "multipart-abort", sessionId });
				if (!abort.RootElement.TryGetProperty("aborted", out var aborted) || aborted.ValueKind != JsonValueKind.True)
					throw new InvalidOperationException("Backblaze did not confirm cancellation.");
			}
			catch (Exception abortException)
			{
				throw new InvalidOperationException($"Upload failed: {ex.Message}. Could not cancel the unfinished upload: {abortException.Message}", ex);
			}
			throw;
		}
		try
		{
			using var complete = await InvokeBackblazeStorageAsync(new { action = "multipart-complete", sessionId });
			if (!complete.RootElement.TryGetProperty("completed", out var completed) || completed.ValueKind != JsonValueKind.True)
				throw new InvalidOperationException("The storage service did not confirm completion.");
		}
		catch (Exception ex)
		{
			throw new InvalidOperationException($"The upload could not be confirmed; a stored copy may remain. Contact a manager before retrying: {ex.Message}", ex);
		}
		return "backblaze";
	}

	private async Task<string> UploadWithFallbackAsync(
		string kind,
		string supabaseBucket,
		string storagePath,
		byte[] content,
		int contentLength,
		string contentType,
		string accessToken,
		bool upsert = false)
	{
		var target = await PrepareStorageUploadAsync(kind, storagePath, contentType, contentLength);
		var result = await SendStorageUploadAsync(target, supabaseBucket, storagePath, content, contentLength, contentType, accessToken, upsert);
		if (!result.IsSuccess && target.Provider == "supabase" && IsSupabaseStorageQuotaExceeded(result.Body))
		{
			target = await PrepareStorageUploadAsync(kind, storagePath, contentType, contentLength, forceBackblaze: true);
			result = await SendStorageUploadAsync(target, supabaseBucket, storagePath, content, contentLength, contentType, accessToken, upsert);
		}

		if (!result.IsSuccess)
		{
			var providerName = target.Provider == "backblaze" ? "Backblaze" : "Supabase";
			throw new InvalidOperationException($"{providerName} file upload failed ({result.StatusCode}): {result.Body}");
		}

		return target.Provider;
	}

	private async Task<StorageUploadTarget> PrepareStorageUploadAsync(
		string kind,
		string storagePath,
		string contentType,
		int sizeBytes,
		bool forceBackblaze = false)
	{
		using var response = await InvokeBackblazeStorageAsync(new
		{
			action = "prepare-upload",
			kind,
			path = storagePath,
			contentType,
			sizeBytes,
			forceBackblaze
		});
		var root = response.RootElement;
		if (!root.TryGetProperty("provider", out var providerElement))
			throw new InvalidOperationException("The storage service did not select a provider.");
		var provider = providerElement.GetString();
		if (provider == "supabase")
			return new StorageUploadTarget("supabase", null);
		if (provider != "backblaze"
			|| !root.TryGetProperty("uploadUrl", out var urlElement)
			|| string.IsNullOrWhiteSpace(urlElement.GetString()))
		{
			throw new InvalidOperationException("The storage service returned an invalid upload target.");
		}

		var uploadUrl = urlElement.GetString()!;
		ValidateBackblazeUrl(uploadUrl);
		return new StorageUploadTarget("backblaze", uploadUrl);
	}

	private async Task<StorageUploadResult> SendStorageUploadAsync(
		StorageUploadTarget target,
		string supabaseBucket,
		string storagePath,
		byte[] content,
		int contentLength,
		string contentType,
		string accessToken,
		bool upsert)
	{
		var isBackblaze = target.Provider == "backblaze";
		var uploadUrl = isBackblaze
			? target.UploadUrl ?? throw new InvalidOperationException("The Backblaze upload URL is missing.")
			: $"{SupabaseSettings.Url}/storage/v1/object/{supabaseBucket}/{EncodeStoragePath(storagePath)}";
		var method = isBackblaze || upsert ? HttpMethod.Put : HttpMethod.Post;
		using var request = new HttpRequestMessage(method, uploadUrl);
		if (!isBackblaze)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
			request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
			if (upsert)
				request.Headers.TryAddWithoutValidation("x-upsert", "true");
		}
		request.Content = new ByteArrayContent(content, 0, contentLength);
		request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
		using var response = await AvatarHttpClient.SendAsync(request);
		return new StorageUploadResult(
			response.IsSuccessStatusCode,
			(int)response.StatusCode,
			await response.Content.ReadAsStringAsync());
	}

	private static bool IsSupabaseStorageQuotaExceeded(string responseBody)
	{
		try
		{
			using var document = JsonDocument.Parse(responseBody);
			foreach (var property in new[] { "code", "error", "message" })
			{
				if (document.RootElement.TryGetProperty(property, out var value)
					&& value.ValueKind == JsonValueKind.String
					&& IsQuotaErrorText(value.GetString() ?? string.Empty))
				{
					return true;
				}
			}
		}
		catch (JsonException)
		{
		}

		return IsQuotaErrorText(responseBody);
	}

	private static bool IsQuotaErrorText(string value)
	{
		var normalized = value.ToLowerInvariant();
		return normalized.Contains("exceed_storage_size_quota", StringComparison.Ordinal)
			|| normalized.Contains("storage quota exceeded", StringComparison.Ordinal)
			|| normalized.Contains("exceeded the storage quota", StringComparison.Ordinal)
			|| normalized.Contains("quota exceeded", StringComparison.Ordinal);
	}

	private async Task<string> CreateBackblazeDownloadUrlAsync(string kind, string storagePath)
	{
		using var response = await InvokeBackblazeStorageAsync(new
		{
			action = "create-download-url",
			kind,
			path = storagePath
		});
		if (!response.RootElement.TryGetProperty("url", out var urlElement)
			|| string.IsNullOrWhiteSpace(urlElement.GetString()))
		{
			throw new InvalidOperationException("The storage service did not return a download link.");
		}

		var url = urlElement.GetString()!;
		ValidateBackblazeUrl(url);
		return url;
	}

	private async Task DeleteBackblazeObjectAsync(object payload)
	{
		using var response = await InvokeBackblazeStorageAsync(payload);
		if (!response.RootElement.TryGetProperty("deleted", out var deletedElement)
			|| deletedElement.ValueKind != JsonValueKind.True)
		{
			throw new InvalidOperationException("Backblaze did not confirm that the stored file was removed.");
		}
	}

	private Task DeleteUnregisteredBackblazeObjectAsync(string kind, string storagePath) =>
		DeleteBackblazeObjectAsync(new
		{
			action = "delete-unregistered-object",
			kind,
			path = storagePath
		});

	private async Task<JsonDocument> InvokeBackblazeStorageAsync(object payload)
	{
		await InitializeAsync();
		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");

		var functionUrl = $"{SupabaseSettings.Url}/functions/v1/{SupabaseSettings.BackblazeStorageFunction}";
		using var request = new HttpRequestMessage(HttpMethod.Post, functionUrl);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
		request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
		using var response = await AvatarHttpClient.SendAsync(request);
		var responseBody = await response.Content.ReadAsStringAsync();
		if (!response.IsSuccessStatusCode)
		{
			var error = responseBody;
			try
			{
				using var errorDocument = JsonDocument.Parse(responseBody);
				if (errorDocument.RootElement.TryGetProperty("error", out var errorElement)
					&& errorElement.ValueKind == JsonValueKind.String)
				{
					error = errorElement.GetString() ?? responseBody;
				}
			}
			catch (JsonException)
			{
			}
			throw new InvalidOperationException($"Storage service request failed ({(int)response.StatusCode}): {error}");
		}

		return JsonDocument.Parse(responseBody);
	}

	private static void ValidateBackblazeUrl(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
			|| uri.Scheme != Uri.UriSchemeHttps
			|| !uri.Host.EndsWith(".backblazeb2.com", StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException("The storage service returned an invalid Backblaze link.");
		}
	}

	private async Task DeleteOwnBandFileObjectAsync(string storagePath, string accessToken)
	{
		var deleteUrl = $"{SupabaseSettings.Url}/storage/v1/object/{SupabaseSettings.BandFilesBucket}/{EncodeStoragePath(storagePath)}";
		using var request = new HttpRequestMessage(HttpMethod.Delete, deleteUrl);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
		using var response = await AvatarHttpClient.SendAsync(request);
		if (!response.IsSuccessStatusCode)
		{
			var error = await response.Content.ReadAsStringAsync();
			throw new InvalidOperationException($"Could not remove the unregistered upload ({(int)response.StatusCode}): {error}");
		}
	}

	private static async Task<bool> DeleteStorageObjectAsync(string bucket, string storagePath, string accessToken)
	{
		var deleteUrl = $"{SupabaseSettings.Url}/storage/v1/object/{bucket}";
		using var request = new HttpRequestMessage(HttpMethod.Delete, deleteUrl);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
		request.Headers.Add("apikey", SupabaseSettings.PublishableKey);
		request.Content = new StringContent(JsonSerializer.Serialize(new { prefixes = new[] { storagePath } }), Encoding.UTF8, "application/json");
		using var response = await AvatarHttpClient.SendAsync(request);
		var body = await response.Content.ReadAsStringAsync();
		if (!response.IsSuccessStatusCode)
			throw new InvalidOperationException($"Could not remove the stored photo ({(int)response.StatusCode}): {body}");
		using var document = JsonDocument.Parse(body);
		if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 1)
			throw new InvalidOperationException("Supabase returned an unexpected response when removing the stored photo.");
		return document.RootElement.GetArrayLength() == 1;
	}

	private static string EncodeStoragePath(string path)
	{
		return string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
	}

	private readonly record struct StorageUploadTarget(string Provider, string? UploadUrl);
	private readonly record struct StorageUploadResult(bool IsSuccess, int StatusCode, string Body);

	public async Task SubscribeToMessagesAsync()
	{
		await InitializeAsync();
		var bandId = await GetCurrentBandIdAsync();
		if (!bandId.HasValue)
			throw new InvalidOperationException("Create or join a band to use chat.");
		if (_messageChannel is not null)
			return;

		var accessToken = _client.Auth.CurrentSession?.AccessToken;
		if (string.IsNullOrWhiteSpace(accessToken))
			throw new InvalidOperationException("Your session expired. Sign in again.");
		_client.Realtime.SetAuth(accessToken);

		_messageChannel = _client.Realtime.Channel("band-messages");
		_messageChannel.OnPostgresChange((_, change) =>
		{
			var message = change.Model<BandMessage>();
			if (message is not null)
				MessageReceived?.Invoke(this, message);
		}, ListenType.Inserts, new PostgresChangesFilter { Table = "band_messages", Schema = "public" });
		_messageChannel.OnPostgresChange((_, change) =>
		{
			var message = change.OldModel<BandMessage>();
			if (message is not null)
				MessageDeleted?.Invoke(this, message.Id);
		}, ListenType.Deletes, new PostgresChangesFilter { Table = "band_messages", Schema = "public" });
		try
		{
			await _messageChannel.Subscribe();
		}
		catch
		{
			_messageChannel.Unsubscribe();
			_messageChannel = null;
			throw;
		}
	}

	private async Task<BandMembership?> FindMembershipAsync(string userId)
	{
		var memberships = await _client.From<BandMembership>()
			.Filter("user_id", Supabase.Postgrest.Constants.Operator.Equals, userId)
			.Limit(1)
			.Get();

		return memberships.Models.FirstOrDefault();
	}

	private static string RequireUserId(Supabase.Gotrue.User user)
	{
		return string.IsNullOrWhiteSpace(user.Id)
			? throw new InvalidOperationException("The signed-in account did not return a user ID.")
			: user.Id;
	}

	[Supabase.Postgrest.Attributes.Table("band_members")]
	private sealed class BandMembership : Supabase.Postgrest.Models.BaseModel
	{
		[Supabase.Postgrest.Attributes.PrimaryKey("band_id", false)]
		public Guid BandId { get; set; }

		[Supabase.Postgrest.Attributes.Column("user_id")]
		public string UserId { get; set; } = string.Empty;

		[Supabase.Postgrest.Attributes.Column("role")]
		public string Role { get; set; } = string.Empty;
	}

	[Supabase.Postgrest.Attributes.Table("band_spaces")]
	private sealed class BandSpace : Supabase.Postgrest.Models.BaseModel
	{
		[Supabase.Postgrest.Attributes.PrimaryKey("id", false)]
		public Guid Id { get; set; }

		[Supabase.Postgrest.Attributes.Column("name")]
		public string Name { get; set; } = string.Empty;

		[Supabase.Postgrest.Attributes.Column("created_by")]
		public string CreatedBy { get; set; } = string.Empty;
	}
}
