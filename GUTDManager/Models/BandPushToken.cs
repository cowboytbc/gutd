using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_push_tokens")]
public class BandPushToken : BaseModel
{
	[PrimaryKey("id", false)]
	public Guid Id { get; set; }

	[Column("user_id")]
	public string UserId { get; set; } = string.Empty;

	[Column("token")]
	public string Token { get; set; } = string.Empty;

	[Column("platform")]
	public string Platform { get; set; } = string.Empty;

	[Column("updated_at")]
	public DateTime UpdatedAt { get; set; }
}
