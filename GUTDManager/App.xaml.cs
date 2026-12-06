using Microsoft.Extensions.DependencyInjection;
using GUTDManager.Services;

namespace GUTDManager;

public partial class App : Application
{
	public App(BandBackend bandBackend, NotificationService notificationService)
	{
		BandBackend = bandBackend;
		NotificationService = notificationService;
		InitializeComponent();
	}

	public BandBackend BandBackend { get; }
	public NotificationService NotificationService { get; }

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new AppShell());
#if WINDOWS
		window.MinimumWidth = 720;
		window.MinimumHeight = 700;
#endif
		return window;
	}
}