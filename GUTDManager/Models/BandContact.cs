using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_contacts")]
public class BandContact : BaseModel
{
	[PrimaryKey("id", false)]
	public Guid Id { get; set; }

	[Column("band_id")]
	public Guid BandId { get; set; }

	[Column("name")]
	public string Name { get; set; } = string.Empty;

	[Column("organization")]
	public string Organization { get; set; } = string.Empty;

	[Column("category")]
	public string Category { get; set; } = "venue";

	[Column("email")]
	public string Email { get; set; } = string.Empty;

	[Column("phone")]
	public string Phone { get; set; } = string.Empty;

	[Column("notes")]
	public string Notes { get; set; } = string.Empty;

	[Column("created_at")]
	public DateTime CreatedAt { get; set; }
}
