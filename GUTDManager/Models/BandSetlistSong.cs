using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_setlist_songs")]
public class BandSetlistSong : BaseModel
{
	[Column("setlist_id")]
	public Guid SetlistId { get; set; }

	[Column("song_id")]
	public Guid SongId { get; set; }

	[Column("position")]
	public int Position { get; set; }
}
