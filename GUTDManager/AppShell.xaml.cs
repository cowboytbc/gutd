namespace GUTDManager;

public partial class AppShell : FlyoutPage
{
	public AppShell()
	{
		InitializeComponent();
		Flyout = CreateFlyout();
		Detail = CreateDestination("chat");
	}

	private ContentPage CreateFlyout()
	{
		var layout = new VerticalStackLayout
		{
			Padding = new Thickness(20, 28),
			Spacing = 10,
			BackgroundColor = Color.FromArgb("#0A0C0E")
		};
		layout.Children.Add(new Image
		{
			Source = "band_logo.png",
			Aspect = Aspect.AspectFit,
			HeightRequest = 100,
			HorizontalOptions = LayoutOptions.Start,
			Margin = new Thickness(8, 0, 0, 14)
		});
		layout.Children.Add(new Label
		{
			Text = "GIVE US THIS DAY",
			FontSize = 14,
			FontAttributes = FontAttributes.Bold,
			TextColor = Color.FromArgb("#DCE1E4"),
			Margin = new Thickness(8, 0, 0, 0)
		});

		AddGroup("WORKSPACE", ("Chat", "chat"), ("Calendar", "calendar"), ("Vault", "files"));

		return new ContentPage
		{
			Title = "GIVE US THIS DAY",
			BackgroundColor = Color.FromArgb("#0A0C0E"),
			Content = new ScrollView { Content = layout }
		};

		void AddGroup(string heading, params (string Title, string Key)[] entries)
		{
			layout.Children.Add(new Label
			{
				Text = heading,
				FontSize = 11,
				FontAttributes = FontAttributes.Bold,
				CharacterSpacing = 1.5,
				TextColor = Color.FromArgb("#76828A"),
				Margin = new Thickness(8, 10, 0, 0)
			});

			foreach (var entry in entries)
			{
				var button = new Button
				{
					Text = entry.Title,
					HorizontalOptions = LayoutOptions.Fill,
					BackgroundColor = Color.FromArgb("#22292E"),
					BorderColor = Color.FromArgb("#343D43"),
					BorderWidth = 1,
					CornerRadius = 10,
					TextColor = Color.FromArgb("#DCE1E4"),
					Padding = new Thickness(14, 10)
				};
				button.Clicked += (_, _) => NavigateTo(entry.Key);
				layout.Children.Add(button);
			}
		}
	}

	private void NavigateTo(string key)
	{
		Detail = CreateDestination(key);
		IsPresented = false;
	}

	private NavigationPage CreateDestination(string key)
	{
		ContentPage page = key switch
		{
			"chat" => new MainPage(),
			"calendar" => new FeaturePage { SectionTitle = "Calendar" },
			"shows" => new FeaturePage { SectionTitle = "Shows" },
			"tasks" => new FeaturePage { SectionTitle = "Tasks" },
			"contacts" => new FeaturePage { SectionTitle = "Contacts" },
			"music" => new FeaturePage { SectionTitle = "Songs & Setlists" },
			"files" => new FeaturePage { SectionTitle = "Vault" },
			"ai-manager" => new FeaturePage { SectionTitle = "AI Manager" },
			_ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown navigation destination.")
		};
		var title = new Label
		{
			FontFamily = "RajdhaniMedium",
			FontSize = 18,
			TextColor = Color.FromArgb("#DCE1E4"),
			VerticalOptions = LayoutOptions.Center,
			LineBreakMode = LineBreakMode.TailTruncation
		};
		title.SetBinding(Label.TextProperty, new Binding(nameof(Page.Title), source: page));
		NavigationPage.SetTitleView(page, title);
		return new NavigationPage(page)
		{
			BarBackgroundColor = Color.FromArgb("#121619"),
			BarTextColor = Color.FromArgb("#DCE1E4")
		};
	}
}
