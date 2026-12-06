namespace GUTDManager.Models;

public sealed class ChatMessageViewModel
{
	public long Id { get; init; }
	public string SenderDisplayName { get; init; } = string.Empty;
	public string? AvatarUrl { get; init; }
	public bool IsOwnMessage { get; init; }
	public bool CanDelete { get; init; }
	public bool IsPinned { get; init; }
	public string Body { get; init; } = string.Empty;
	public string? ImagePath { get; init; }
	public string ImageStorageProvider { get; init; } = "supabase";
	public string? AttachmentName { get; init; }
	public string? AttachmentKind { get; init; }
	public bool HasImage => !string.IsNullOrWhiteSpace(ImagePath) && AttachmentKind is null or "photo";
	public bool HasOtherAttachment => !string.IsNullOrWhiteSpace(ImagePath) && AttachmentKind is "audio" or "video" or "document";
	public string AttachmentActionText => AttachmentKind is "audio" or "video" ? "Play" : "Open";
	public DateTime CreatedAt { get; init; }
	public DateTime? LocalCreatedAt { get; init; }
	public string TimeDisplay => LocalCreatedAt?.ToString("t") ?? "Time unavailable";
	public string PinButtonText => IsPinned ? "Unpin" : "Pin";

	public string SenderInitials
	{
		get
		{
			var parts = SenderDisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length == 0)
				return "?";
			return parts.Length == 1
				? parts[0][0].ToString().ToUpperInvariant()
				: string.Concat(parts[0][0], parts[^1][0]).ToUpperInvariant();
		}
	}
}
