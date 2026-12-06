using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_songs")]
public class BandSong : BaseModel
{
	[PrimaryKey("id", false)]
	public Guid Id { get; set; }

	[Column("band_id")]
	public Guid BandId { get; set; }

	[Column("title")]
	public string Title { get; set; } = string.Empty;

	[Column("notes")]
	public string Notes { get; set; } = string.Empty;
}
