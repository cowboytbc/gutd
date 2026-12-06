namespace GUTDManager.Models;

public sealed class BandSetlistViewModel
{
	public Guid Id { get; init; }
	public string Title { get; init; } = string.Empty;
	public string SongsSummary { get; init; } = string.Empty;
	public string LinkedShowTitle { get; init; } = string.Empty;
	public DateTime? ShowDate { get; init; }
}
