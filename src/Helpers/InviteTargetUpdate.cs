// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.EventArgs;
using DisCatSharp.Interactivity.Extensions;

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
	internal static async Task ApplyAsync(DiscordClient client, DiscordInteraction interaction, ulong guildId,
		DiscordInvite invite, HashSet<ulong> current, HashSet<ulong> desired, string details)
	{
		if (desired.Count == 0)
			throw new ArgumentException("The desired allowlist must not be empty.", nameof(desired));

		var toAdd = desired.Except(current).Order().ToArray();
		var toRemove = current.Except(desired).Order().ToArray();
		if (toAdd.Length == 0 && toRemove.Length == 0)
		{
			await interaction.EditOriginalResponseAsync(Response($"{details}\n\nNo changes needed. The invite already allows **{desired.Count}** matching users.", DiscordColor.Green));
			return;
		}

		var confirmId = $"invite-update-confirm:{interaction.Id}";
		var cancelId = $"invite-update-cancel:{interaction.Id}";
		var controls = new DiscordActionRowComponent([
			new DiscordButtonComponent(ButtonStyle.Danger, confirmId, "Apply changes"),
			new DiscordButtonComponent(ButtonStyle.Secondary, cancelId, "Cancel")
		]);
		var confirmation = client.GetInteractivity().WaitForEventArgsAsync<ComponentInteractionCreateEventArgs>(
			e => e.Interaction.User.Id == interaction.User.Id && e.Interaction.GuildId == guildId &&
				e.Interaction.Data.ComponentType == ComponentType.Button &&
				(e.Interaction.Data.CustomId == confirmId || e.Interaction.Data.CustomId == cancelId),
			TimeSpan.FromMinutes(2));
		var preview = await interaction.EditOriginalResponseAsync(Response(
			$"## Review invite update\n{details}\n\nAdd **{toAdd.Length}**, remove **{toRemove.Length}**, allow **{desired.Count}** total.\nNo changes have been made.",
			DiscordColor.Yellow, controls));

		var decision = await confirmation;
		if (decision.TimedOut || decision.Result.Message.Id != preview.Id)
		{
			await interaction.EditOriginalResponseAsync(Response($"{details}\n\nPreview expired. No changes were made.", DiscordColor.Yellow));
			return;
		}

		await decision.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);
		if (decision.Result.Interaction.Data.CustomId == cancelId)
		{
			await interaction.EditOriginalResponseAsync(Response($"{details}\n\nUpdate cancelled. No changes were made.", DiscordColor.Yellow));
			return;
		}

		await interaction.EditOriginalResponseAsync(Response($"{details}\n\nChecking that the invite still matches the preview...", DiscordColor.Blue));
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

	internal static DiscordWebhookBuilder Response(string text, DiscordColor color, DiscordActionRowComponent? controls = null)
	{
		List<DiscordComponent> components = [new DiscordTextDisplayComponent(text)];
		if (controls is not null)
			components.Add(controls);

		return new DiscordWebhookBuilder().WithV2Components()
			.AddComponents(new DiscordContainerComponent(components, accentColor: color))
			.WithAllowedMentions(Mentions.None);
	}
}
