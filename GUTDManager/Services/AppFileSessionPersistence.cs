using System.Text.Json;
using Supabase.Gotrue;
using Supabase.Gotrue.Interfaces;

namespace GUTDManager.Services;

public sealed class AppFileSessionPersistence : IGotrueSessionPersistence<Session>
{
	private const string SessionFileName = "gutd.supabase.session.v1.json";

	public void SaveSession(Session session)
	{
		ArgumentNullException.ThrowIfNull(session);
		Directory.CreateDirectory(FileSystem.CacheDirectory);
		File.WriteAllText(GetSessionFilePath(), JsonSerializer.Serialize(session));
	}

	public void DestroySession()
	{
		var path = GetSessionFilePath();
		if (File.Exists(path))
			File.Delete(path);
	}

	public Session? LoadSession()
	{
		var path = GetSessionFilePath();
		if (!File.Exists(path))
			return null;

		return DeserializeSession(File.ReadAllText(path));
	}

	public async Task SaveSessionAsync(Session session, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		cancellationToken.ThrowIfCancellationRequested();
		Directory.CreateDirectory(FileSystem.CacheDirectory);
		await File.WriteAllTextAsync(
			GetSessionFilePath(),
			JsonSerializer.Serialize(session),
			cancellationToken).ConfigureAwait(false);
	}

	public Task DestroySessionAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		DestroySession();
		return Task.CompletedTask;
	}

	public async Task<Session?> LoadSessionAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var path = GetSessionFilePath();
		if (!File.Exists(path))
			return null;

		var serializedSession = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
		return DeserializeSession(serializedSession);
	}

	private static Session? DeserializeSession(string serializedSession)
	{
		if (string.IsNullOrEmpty(serializedSession))
			throw new InvalidDataException("The saved sign-in session is empty.");

		return JsonSerializer.Deserialize<Session>(serializedSession)
			?? throw new InvalidDataException("The saved sign-in session could not be read.");
	}

	private static string GetSessionFilePath() =>
		Path.Combine(FileSystem.CacheDirectory, SessionFileName);
}
