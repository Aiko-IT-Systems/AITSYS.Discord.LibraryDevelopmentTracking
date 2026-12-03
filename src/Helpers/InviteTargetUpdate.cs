// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class InviteTargetUpdate
{
	internal static string? ParseCode(string input)
	{
		var code = input.Trim();
		if (Uri.TryCreate(code, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps)
		{
			if (link.Host.Equals("discord.gg", StringComparison.OrdinalIgnoreCase))
				code = link.AbsolutePath.Trim('/');
			else if (link.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) && link.AbsolutePath.StartsWith("/invite/", StringComparison.Ordinal))
				code = link.AbsolutePath[8..].Trim('/');
		}

		return code.Length > 0 && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? code : null;
	}

	// The caller must acknowledge interaction ephemerally and validate invite scope and permissions.
	internal static async Task ApplyAsync(DiscordClient client, DiscordInteraction interaction,
		DiscordInvite invite, HashSet<ulong> current, HashSet<ulong> desired, string details)
	{
		if (desired.Count is 0)
			throw new ArgumentException("The desired allowlist must not be empty.", nameof(desired));

		var toAdd = desired.Except(current).Order().ToArray();
		var toRemove = current.Except(desired).Order().ToArray();
		if (toAdd.Length is 0 && toRemove.Length is 0)
		{
			await interaction.EditOriginalResponseAsync(Response($"{details}\n\nNo changes needed. The invite already allows **{desired.Count}** matching users.", DiscordColor.Green));
			return;
		}

		if (!await CommandConfirmation.WaitAsync(client, interaction,
			$"## Review invite update\n{details}\n\nAdd **{toAdd.Length}**, remove **{toRemove.Length}**, allow **{desired.Count}** total.\nNo changes have been made.",
			"Apply changes", $"{details}\n\nChecking that the invite still matches the preview...", destructive: toRemove.Length is not 0))
			return;

		if (!current.SetEquals(await invite.GetTargetUsersAsync()))
		{
			await interaction.EditOriginalResponseAsync(Response($"{details}\n\nThe allowed users changed after the preview. Run the command again. No changes were made.", DiscordColor.Yellow));
			return;
		}

		const int batchSize = 1000;
		try
		{
			foreach (var batch in toAdd.Chunk(batchSize))
				await invite.AddTargetUsersAsync(batch);

			foreach (var batch in toRemove.Chunk(batchSize))
				await invite.RemoveTargetUsersAsync(batch);
		}
		catch (Exception)
		{
			await interaction.EditOriginalResponseAsync(Response(
				$"{details}\n\nThe update did not finish. Some batches may have applied. Run it again to reconcile the remaining changes.",
				DiscordColor.Red));
			return;
		}

		await interaction.EditOriginalResponseAsync(Response(
			$"{details}\n\nUpdated the existing invite: **{toAdd.Length}** added, **{toRemove.Length}** removed, **{desired.Count}** allowed. The link stayed the same.",
			DiscordColor.Green));
	}

	internal static DiscordWebhookBuilder Response(string text, DiscordColor color)
		=> CommandConfirmation.BuildResponse(text, color);
}
