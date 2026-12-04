// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text;

using DisCatSharp.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class InviteUserList
{
	private const int MaxFileBytes = 256 * 1024;
	private static readonly HttpClient s_attachmentClient = new(new SocketsHttpHandler
	{
		AllowAutoRedirect = false,
		UseCookies = false,
		PooledConnectionLifetime = TimeSpan.FromMinutes(5)
	});
	private static readonly UTF8Encoding s_strictUtf8 = new(false, true);

	internal static (HashSet<ulong> Ids, string? Error) Parse(string? input)
	{
		HashSet<ulong> ids = [];
		var lines = input?.Split('\n') ?? [];
		for (var i = 0; i < lines.Length; i++)
		{
			var line = lines[i].Trim();
			if (line.Length is 0)
				continue;
			if (!ulong.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id is 0)
				return ([], $"Line **{i + 1}** is not a valid user ID. No changes were made.");

			ids.Add(id);
		}

		return ids.Count is 0
			? (ids, "Supply at least one user ID. An empty list cannot be applied.")
			: (ids, null);
	}

	internal static async Task<(string? Input, string? Error)> ReadAttachmentAsync(DiscordAttachment attachment)
	{
		if (attachment.Filename?.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) is not true)
			return (null, "Upload a .txt file with one user ID per line. No changes were made.");

		if (attachment.FileSize is > MaxFileBytes)
			return (null, "The user ID file must be 256 KiB or smaller. No changes were made.");

		var url = attachment.Url?.ToUri();
		if (url is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
			|| url.Host is not ("cdn.discordapp.com" or "media.discordapp.net")
			|| !url.AbsolutePath.StartsWith("/attachments/", StringComparison.Ordinal))
			return (null, "Discord did not supply a valid attachment link. Re-upload the file and try again.");

		return await DownloadAsync(s_attachmentClient, url, attachment.FileSize);
	}

	private static async Task<(string? Input, string? Error)> DownloadAsync(HttpClient client, Uri url, int? expectedSize)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		try
		{
			using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
			response.EnsureSuccessStatusCode();
			if (response.Content.Headers.ContentLength is > MaxFileBytes)
				return (null, "The user ID file must be 256 KiB or smaller. No changes were made.");

			await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
			var bytes = new byte[MaxFileBytes + 1];
			var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
			if (length > MaxFileBytes)
				return (null, "The user ID file must be 256 KiB or smaller. No changes were made.");

			if (expectedSize.HasValue && length != expectedSize.Value)
				return (null, "The file download was incomplete. Re-upload the file and try again. No changes were made.");

			return (DecodeUtf8(bytes.AsSpan(0, length)), null);
		}
		catch (DecoderFallbackException)
		{
			return (null, "Save the .txt file as UTF-8 and try again. No changes were made.");
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
		{
			return (null, "Could not download the user ID file from Discord. Re-upload it and try again. No changes were made.");
		}
	}

	internal static string DecodeUtf8(ReadOnlySpan<byte> bytes)
		=> s_strictUtf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
}
