namespace GUTDManager.Services;

internal static class ChatAttachmentTypes
{
	internal sealed record FileType(string Kind, string ContentType);

	internal static FileType GetFileType(string fileName) =>
		Path.GetExtension(fileName).ToLowerInvariant() switch
		{
			".jpg" or ".jpeg" => new("photo", "image/jpeg"),
			".png" => new("photo", "image/png"),
			".gif" => new("photo", "image/gif"),
			".webp" => new("photo", "image/webp"),
			".bmp" => new("photo", "image/bmp"),
			".heic" => new("photo", "image/heic"),
			".heif" => new("photo", "image/heif"),
			".mp4" or ".m4v" => new("video", "video/mp4"),
			".mov" => new("video", "video/quicktime"),
			".webm" => new("video", "video/webm"),
			".mp3" => new("audio", "audio/mpeg"),
			".m4a" => new("audio", "audio/mp4"),
			".wav" => new("audio", "audio/wav"),
			".aac" => new("audio", "audio/aac"),
			".flac" => new("audio", "audio/flac"),
			".ogg" => new("audio", "audio/ogg"),
			".pdf" => new("document", "application/pdf"),
			".txt" or ".md" => new("document", "text/plain"),
			".csv" => new("document", "text/csv"),
			".rtf" => new("document", "application/rtf"),
			".doc" => new("document", "application/msword"),
			".docx" => new("document", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
			".xls" => new("document", "application/vnd.ms-excel"),
			".xlsx" => new("document", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
			".ppt" => new("document", "application/vnd.ms-powerpoint"),
			".pptx" => new("document", "application/vnd.openxmlformats-officedocument.presentationml.presentation"),
			_ => throw new InvalidOperationException("Choose a supported photo, video, audio file, or document.")
		};
}
