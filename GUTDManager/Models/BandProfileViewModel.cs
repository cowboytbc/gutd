namespace GUTDManager.Models;

public sealed class BandProfileViewModel
{
	public string UserId { get; init; } = string.Empty;
	public string DisplayName { get; init; } = string.Empty;
	public string? AvatarUrl { get; init; }
}
