namespace GUTDManager.Services;

internal static class RememberedSignIn
{
#if WINDOWS
	private const string Resource = "GIVE US THIS DAY sign-in";

	public static (string Email, string Password)? Load()
	{
		var credential = FindCredentials().FirstOrDefault();
		if (credential is null)
			return null;
		credential.RetrievePassword();
		return (credential.UserName, credential.Password);
	}

	public static void Save(string email, string password)
	{
		var vault = new Windows.Security.Credentials.PasswordVault();
		vault.Add(new Windows.Security.Credentials.PasswordCredential(Resource, email, password));
		foreach (var credential in FindCredentials().Where(item => !string.Equals(item.UserName, email, StringComparison.OrdinalIgnoreCase)))
			vault.Remove(credential);
	}

	public static void Forget()
	{
		var vault = new Windows.Security.Credentials.PasswordVault();
		foreach (var credential in FindCredentials())
			vault.Remove(credential);
	}

	private static IReadOnlyList<Windows.Security.Credentials.PasswordCredential> FindCredentials()
	{
		try
		{
			return new Windows.Security.Credentials.PasswordVault().FindAllByResource(Resource);
		}
		catch (Exception ex) when (ex.HResult == unchecked((int)0x80070490))
		{
			return Array.Empty<Windows.Security.Credentials.PasswordCredential>();
		}
	}
#else
	public static (string Email, string Password)? Load() => throw new PlatformNotSupportedException();
	public static void Save(string email, string password) => throw new PlatformNotSupportedException();
	public static void Forget() => throw new PlatformNotSupportedException();
#endif
}
