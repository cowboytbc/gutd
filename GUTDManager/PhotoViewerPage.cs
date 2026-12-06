namespace GUTDManager;

public sealed class PhotoViewerPage : ContentPage
{
	private static readonly HttpClient PhotoClient = new();
	private readonly Uri _uri;
	private readonly Image _image = new() { Aspect = Aspect.AspectFit };
	private readonly ActivityIndicator _loading = new() { Color = Colors.White };
	private readonly Label _status = new() { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
	private CancellationTokenSource? _loadCancellation;

	private PhotoViewerPage(string title, Uri uri)
	{
		_uri = uri;
		SetDynamicResource(BackgroundColorProperty, "AppBackground");
		var heading = new Label
		{
			Text = title,
			FontSize = 18,
			LineBreakMode = LineBreakMode.TailTruncation,
			VerticalOptions = LayoutOptions.Center
		};
		heading.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
		var close = new Button { Text = "Close" };
		close.Clicked += async (_, _) => await Navigation.PopModalAsync();
		var header = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
		header.Add(heading);
		header.Add(close, 1);
		_status.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
		var content = new Grid
		{
			Padding = 16,
			RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto), new(GridLength.Star) },
			RowSpacing = 12
		};
		content.Add(header);
		content.Add(_image, 0, 1);
		content.Add(_loading, 0, 1);
		content.Add(_status, 0, 1);
		Content = content;
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		if (_image.Source is not null || _loadCancellation is not null)
			return;

		var cancellation = new CancellationTokenSource();
		_loadCancellation = cancellation;
		_status.Text = string.Empty;
		_loading.IsRunning = true;
		_loading.IsVisible = true;
		try
		{
			using var response = await PhotoClient.GetAsync(_uri, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
			if (!response.IsSuccessStatusCode)
				throw new InvalidOperationException($"Photo download failed ({(int)response.StatusCode}).");
			var bytes = await response.Content.ReadAsByteArrayAsync(cancellation.Token);
			cancellation.Token.ThrowIfCancellationRequested();
			_image.Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			if (!cancellation.IsCancellationRequested)
				_status.Text = $"Could not load photo: {ex.Message}";
		}
		finally
		{
			if (ReferenceEquals(_loadCancellation, cancellation))
			{
				_loading.IsRunning = false;
				_loading.IsVisible = false;
				_loadCancellation = null;
			}
			cancellation.Dispose();
		}
	}

	protected override void OnDisappearing()
	{
		var cancellation = _loadCancellation;
		_loadCancellation = null;
		cancellation?.Cancel();
		base.OnDisappearing();
	}

	public static async Task OpenAsync(Page owner, string title, string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
			|| uri.Scheme != Uri.UriSchemeHttps
			|| !string.Equals(uri.Host, new Uri(SupabaseSettings.Url).Host, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Supabase returned an invalid photo link.");

		await owner.Navigation.PushModalAsync(new PhotoViewerPage(title, uri));
	}
}
