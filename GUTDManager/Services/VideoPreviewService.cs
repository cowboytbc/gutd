namespace GUTDManager.Services;

internal static class VideoPreviewService
{
#if WINDOWS
	private static readonly HttpClient HttpClient = new();
#endif

	public static async Task<byte[]> CreateAsync(string url, string fileName, CancellationToken cancellationToken)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
			throw new InvalidOperationException("Supabase returned an invalid video link.");

#if WINDOWS
		var extension = Path.GetExtension(fileName);
		if (extension.Length > 10 || extension.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.'))
			extension = string.Empty;
		var path = Path.Combine(FileSystem.CacheDirectory, $"video-preview-{Guid.NewGuid():N}{extension}");
		try
		{
			using var response = await HttpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
			await using (var output = File.Create(path))
				await input.CopyToAsync(output, cancellationToken);

			var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
			using var thumbnail = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 144);
			cancellationToken.ThrowIfCancellationRequested();
			if (thumbnail is null || thumbnail.Type != Windows.Storage.FileProperties.ThumbnailType.Image)
				throw new InvalidOperationException("Windows could not create a thumbnail for this video.");
			await using var imageStream = thumbnail.AsStreamForRead();
			using var result = new MemoryStream();
			await imageStream.CopyToAsync(result, cancellationToken);
			return result.ToArray();
		}
		finally
		{
			if (File.Exists(path))
				File.Delete(path);
		}
#elif ANDROID
		return await Task.Run(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			using var retriever = new Android.Media.MediaMetadataRetriever();
			retriever.SetDataSource(url, new Dictionary<string, string>());
			using var frame = retriever.GetFrameAtTime(-1);
			cancellationToken.ThrowIfCancellationRequested();
			if (frame is null)
				throw new InvalidOperationException("Android could not create a thumbnail for this video.");
			var scale = Math.Min(1d, 144d / Math.Max(frame.Width, frame.Height));
			using var thumbnail = Android.Graphics.Bitmap.CreateScaledBitmap(frame,
				Math.Max(1, (int)(frame.Width * scale)), Math.Max(1, (int)(frame.Height * scale)), true);
			using var output = new MemoryStream();
			if (!thumbnail.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, 75, output))
				throw new InvalidOperationException("Android could not save the video thumbnail.");
			return output.ToArray();
		}, cancellationToken);
#else
		await Task.CompletedTask;
		throw new PlatformNotSupportedException("Video previews are not supported on this platform.");
#endif
	}
}
