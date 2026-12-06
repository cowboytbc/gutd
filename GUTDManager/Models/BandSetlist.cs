using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_setlists")]
public class BandSetlist : BaseModel
{
	[PrimaryKey("id", false)]
	public Guid Id { get; set; }

	[Column("band_id")]
	public Guid BandId { get; set; }

	[Column("title")]
	public string Title { get; set; } = string.Empty;

	[Column("event_id")]
	public Guid? EventId { get; set; }
}
