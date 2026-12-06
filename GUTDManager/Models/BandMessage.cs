using System.Text.Json.Serialization;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_messages")]
public class BandMessage : BaseModel
{
	[PrimaryKey("id", false)]
	public long Id { get; set; }

	[Column("band_id")]
	public Guid BandId { get; set; }

	[Column("sender_id")]
	public string? SenderId { get; set; }

	[Column("sender_email")]
	public string SenderEmail { get; set; } = string.Empty;

	[Column("body")]
	public string Body { get; set; } = string.Empty;

	[Column("image_path")]
	public string? ImagePath { get; set; }

	[Column("image_storage_provider")]
	public string ImageStorageProvider { get; set; } = "supabase";

	[Column("attachment_name", nullValueHandling: JsonIgnoreCondition.WhenWritingNull)]
	public string? AttachmentName { get; set; }

	[Column("attachment_kind", nullValueHandling: JsonIgnoreCondition.WhenWritingNull)]
	public string? AttachmentKind { get; set; }

	[Column("created_at", ignoreOnInsert: true, ignoreOnUpdate: true)]
	public DateTime CreatedAt { get; set; }

	[Column("is_pinned")]
	public bool IsPinned { get; set; }
}
