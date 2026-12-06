using System.Text.RegularExpressions;

namespace GUTDManager.Services;

internal static class ChatLinks
{
	private static readonly Regex LinkPattern = new(
		"""(?<![\p{L}\p{N}_@])(?:https?://|www\.)[^\s<>"']+""",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	internal readonly record struct Part(string Text, Uri? Link);

	internal static List<Part> Split(string text)
	{
		var parts = new List<Part>();
		var offset = 0;
		foreach (Match match in LinkPattern.Matches(text))
		{
			var length = GetLinkLength(match.Value);
			var linkText = match.Value[..length];
			var address = linkText.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
				? $"https://{linkText}"
				: linkText;
			if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
				|| (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
				|| string.IsNullOrEmpty(uri.Host))
				continue;

			if (match.Index > offset)
				parts.Add(new Part(text[offset..match.Index], null));
			parts.Add(new Part(linkText, uri));
			offset = match.Index + length;
		}

		if (offset < text.Length)
			parts.Add(new Part(text[offset..], null));
		return parts;
	}

	private static int GetLinkLength(string value)
	{
		var length = value.Length;
		while (length > 0)
		{
			var last = value[length - 1];
			if (".,!?;:".Contains(last)
				|| (last == ')' && HasUnmatchedClosing(value, length, '(', ')'))
				|| (last == ']' && HasUnmatchedClosing(value, length, '[', ']'))
				|| (last == '}' && HasUnmatchedClosing(value, length, '{', '}')))
				length--;
			else
				break;
		}
		return length;
	}

	private static bool HasUnmatchedClosing(string value, int length, char opening, char closing)
	{
		var balance = 0;
		for (var i = 0; i < length; i++)
		{
			if (value[i] == opening)
				balance++;
			else if (value[i] == closing)
				balance--;
		}
		return balance < 0;
	}
}
