using System.Text.Json.Serialization;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_files")]
public class BandFile : BaseModel
{
	[PrimaryKey("id", false)]
	public Guid Id { get; set; }

	[Column("band_id")]
	public Guid BandId { get; set; }

	[Column("storage_path")]
	public string StoragePath { get; set; } = string.Empty;

	[Column("storage_provider")]
	public string StorageProvider { get; set; } = "supabase";

	[Column("file_name")]
	public string FileName { get; set; } = string.Empty;

	[Column("category")]
	public string Category { get; set; } = "music";

	[Column("folder_path")]
	public string FolderPath { get; set; } = string.Empty;

	[JsonIgnore]
	public string CategoryDisplayName => Category switch
	{
		"photos" => "Photos",
		"videos" => "Videos",
		"music" => "Music",
		"recording_sessions" => "Recording Sessions",
		"backing_tracks" => "Backing Tracks",
		_ => "Music"
	};

	[JsonIgnore]
	public bool HasPreview => Category is "photos" or "videos";

	[JsonIgnore]
	public bool CanDelete { get; set; }

	[Column("uploaded_by")]
	public string UploadedBy { get; set; } = string.Empty;

	[Column("created_at")]
	public DateTime CreatedAt { get; set; }
}
