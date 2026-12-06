using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace GUTDManager.Models;

[Table("band_profiles")]
public class BandProfile : BaseModel
{
	[PrimaryKey("user_id", false)]
	public string UserId { get; set; } = string.Empty;

	[Column("display_name")]
	public string DisplayName { get; set; } = string.Empty;

	[Column("avatar_path")]
	public string? AvatarPath { get; set; }

	[Column("avatar_storage_provider")]
	public string AvatarStorageProvider { get; set; } = "supabase";

	[Column("time_zone")]
	public string TimeZone { get; set; } = "UTC";

	[Column("notifications_enabled")]
	public bool NotificationsEnabled { get; set; }

	[Column("notify_event_reminders")]
	public bool NotifyEventReminders { get; set; } = true;

	[Column("notify_chat_messages")]
	public bool NotifyChatMessages { get; set; } = true;

	[Column("notify_task_updates")]
	public bool NotifyTaskUpdates { get; set; } = true;
}
