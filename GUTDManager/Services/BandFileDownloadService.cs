namespace GUTDManager.Services;

internal static class BandFileDownloadService
{
#if WINDOWS
	private static readonly HttpClient HttpClient = new();
#endif

	public static async Task<bool> SaveAsync(string url, string fileName)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
			throw new InvalidOperationException("Supabase returned an invalid file link.");

#if WINDOWS
		var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window
			?? throw new InvalidOperationException("The app window is not available.");
		var picker = new Windows.Storage.Pickers.FileSavePicker
		{
			SuggestedFileName = Path.GetFileNameWithoutExtension(fileName)
		};
		var extension = Path.GetExtension(fileName);
		if (string.IsNullOrWhiteSpace(extension))
			extension = ".bin";
		picker.FileTypeChoices.Add("File", new List<string> { extension });
		WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
		var destination = await picker.PickSaveFileAsync();
		if (destination is null)
			return false;

		var temporaryPath = Path.Combine(FileSystem.CacheDirectory, $"download-{Guid.NewGuid():N}.tmp");
		try
		{
			using var response = await HttpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
			response.EnsureSuccessStatusCode();
			await using (var input = await response.Content.ReadAsStreamAsync())
			await using (var output = File.Create(temporaryPath))
				await input.CopyToAsync(output);
			var temporaryFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(temporaryPath);
			await temporaryFile.CopyAndReplaceAsync(destination);
			return true;
		}
		finally
		{
			if (File.Exists(temporaryPath))
				File.Delete(temporaryPath);
		}
#else
		await Task.CompletedTask;
		throw new PlatformNotSupportedException("Downloading files in the app is currently available on Windows.");
#endif
	}
}
