namespace GUTDManager.Services;

public sealed record BandTimeZoneOption(string Id, string Name);

public static class BandTimeZones
{
	public static IReadOnlyList<BandTimeZoneOption> GetOptions()
	{
		return TimeZoneInfo.GetSystemTimeZones()
			.Select(zone =>
			{
				var id = ToIanaId(zone.Id);
				return id is null ? null : new BandTimeZoneOption(id, $"{zone.DisplayName} — {id}");
			})
			.Where(option => option is not null)
			.Select(option => option!)
			.GroupBy(option => option.Id, StringComparer.OrdinalIgnoreCase)
			.Select(group => group.First())
			.OrderBy(option => option.Name, StringComparer.CurrentCulture)
			.ToArray();
	}

	public static string GetCurrentIanaId() => ToIanaId(TimeZoneInfo.Local.Id) ?? "UTC";

	public static TimeZoneInfo Resolve(string timeZoneId)
	{
		try
		{
			return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
		}
		catch (TimeZoneNotFoundException) when (
			OperatingSystem.IsWindows()
			&& TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out var windowsId)
			&& !string.IsNullOrWhiteSpace(windowsId))
		{
			return TimeZoneInfo.FindSystemTimeZoneById(windowsId);
		}
	}

	public static DateTime ToUtc(DateTime localDateTime, string timeZoneId)
	{
		var unspecified = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
		return TimeZoneInfo.ConvertTimeToUtc(unspecified, Resolve(timeZoneId));
	}

	public static DateTime ToUserLocal(DateTime instant, string timeZoneId)
	{
		var utc = instant.Kind switch
		{
			DateTimeKind.Utc => instant,
			DateTimeKind.Local => instant.ToUniversalTime(),
			_ => DateTime.SpecifyKind(instant, DateTimeKind.Utc)
		};
		return TimeZoneInfo.ConvertTimeFromUtc(utc, Resolve(timeZoneId));
	}

	public static DateTime Today(string timeZoneId) =>
		TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Resolve(timeZoneId)).Date;

	private static string? ToIanaId(string timeZoneId)
	{
		if (!OperatingSystem.IsWindows())
			return timeZoneId;

		return TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZoneId, out var ianaId)
			&& !string.IsNullOrWhiteSpace(ianaId)
				? ianaId
				: null;
	}
}
