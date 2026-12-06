using CommunityToolkit.Maui.Views;

namespace GUTDManager;

public sealed class MediaViewerPage : ContentPage
{
	private readonly MediaElement _player;

	private MediaViewerPage(string title, Uri uri)
	{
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
		var status = new Label { LineBreakMode = LineBreakMode.WordWrap };
		status.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
		_player = new MediaElement
		{
			ShouldShowPlaybackControls = true,
			ShouldAutoPlay = false,
			MetadataTitle = title
		};
		_player.MediaFailed += (_, args) =>
			MainThread.BeginInvokeOnMainThread(() => status.Text = $"Could not play this file: {args.ErrorMessage}");
		_player.Source = MediaSource.FromUri(uri);
		var content = new Grid
		{
			Padding = 16,
			RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
			RowSpacing = 12
		};
		content.Add(header);
		content.Add(_player, 0, 1);
		content.Add(status, 0, 2);
		Content = content;
	}

	protected override void OnDisappearing()
	{
		_player.Stop();
		_player.Handler?.DisconnectHandler();
		base.OnDisappearing();
	}

	public static async Task OpenAsync(Page owner, string title, string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
			|| uri.Scheme != Uri.UriSchemeHttps
			|| !string.Equals(uri.Host, new Uri(SupabaseSettings.Url).Host, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Supabase returned an invalid media link.");

		await owner.Navigation.PushModalAsync(new MediaViewerPage(title, uri));
	}
}
