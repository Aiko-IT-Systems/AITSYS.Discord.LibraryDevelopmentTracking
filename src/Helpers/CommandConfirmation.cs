// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.EventArgs;
using DisCatSharp.Interactivity.Extensions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class CommandConfirmation
{
	// The caller must acknowledge the original interaction before showing a preview.
	internal static async Task<bool> WaitAsync(
		DiscordClient client,
		DiscordInteraction original,
		string preview,
		string label,
		string pending,
		bool destructive = false)
	{
		var confirmId = $"command-confirm:{original.Id}";
		var cancelId = $"command-cancel:{original.Id}";
		var buttons = new DiscordActionRowComponent([
			new DiscordButtonComponent(destructive ? ButtonStyle.Danger : ButtonStyle.Primary, confirmId, label),
			new DiscordButtonComponent(ButtonStyle.Secondary, cancelId, "Cancel")
		]);

		// Listen before displaying the buttons so a fast click cannot race registration.
		var response = client.GetInteractivity().WaitForEventArgsAsync<ComponentInteractionCreateEventArgs>(
			e => e.Interaction.User.Id == original.User.Id && e.Interaction.GuildId == original.GuildId &&
				e.Interaction.Data.ComponentType is ComponentType.Button &&
				(e.Interaction.Data.CustomId == confirmId || e.Interaction.Data.CustomId == cancelId),
			TimeSpan.FromMinutes(2));
		var message = await original.EditOriginalResponseAsync(BuildResponse(preview, DiscordColor.Yellow, buttons));
		var decision = await response;
		if (decision.TimedOut || decision.Result.Message.Id != message.Id)
		{
			await original.EditOriginalResponseAsync(BuildResponse("Preview expired. No changes were made.", DiscordColor.Yellow));
			return false;
		}

		await decision.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);
		if (decision.Result.Interaction.Data.CustomId == cancelId)
		{
			await original.EditOriginalResponseAsync(BuildResponse("Cancelled. No changes were made.", DiscordColor.Yellow));
			return false;
		}

		await original.EditOriginalResponseAsync(BuildResponse(pending, DiscordColor.Blue));
		return true;
	}

	internal static DiscordWebhookBuilder BuildResponse(string text, DiscordColor color, DiscordActionRowComponent? controls = null)
	{
		List<DiscordComponent> components = [new DiscordTextDisplayComponent(text)];
		if (controls is not null)
			components.Add(controls);

		return new DiscordWebhookBuilder().WithV2Components()
			.AddComponents(new DiscordContainerComponent(components, accentColor: color))
			.WithAllowedMentions(Mentions.None);
	}
}
