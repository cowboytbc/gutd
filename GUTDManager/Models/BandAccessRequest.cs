using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_access_requests")]
public sealed class BandAccessRequest : BaseModel
{
	[PrimaryKey("user_id", false)]
	public string UserId { get; set; } = string.Empty;

	[Column("display_name")]
	public string DisplayName { get; set; } = string.Empty;

	[Column("email")]
	public string Email { get; set; } = string.Empty;

	[Column("status")]
	public string Status { get; set; } = string.Empty;
}
