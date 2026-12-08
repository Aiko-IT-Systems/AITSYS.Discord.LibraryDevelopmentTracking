// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Handlers;

internal static class TestBotJoinInteractions
{
	private const string AssignButton = "test-bot-owner:";
	private const string SelfAssignButton = "test-bot-owner-self:";
	private const string AssignOtherButton = "test-bot-owner-other:";
	private const string AssignModal = "test-bot-owner-form:";
	private const string OwnerSelect = "owner";

	internal static async Task OnJoinAsync(DiscordGuild? guild, DiscordMessage message, IReadOnlySet<ulong> allowedGuilds,
		IServiceScopeFactory? scopeFactory, ILogger logger, CancellationToken token)
	{
		if (scopeFactory is null || guild is null || !allowedGuilds.Contains(guild.Id)
			|| TestBotJoinDiscovery.Read(guild.Id, message) is not { } join)
			return;

		bool restored, hasMaintainers;
		try
		{
			await using var scope = scopeFactory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			// Only the replica that records the new join sends the reply.
			var (recorded, wasRestored, alreadyAssigned) = await TestBotJoinDiscovery.RecordLiveJoinAsync(db, join, token);
			if (!recorded)
				return;
			restored = wasRestored;
			hasMaintainers = alreadyAssigned;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not record a test-bot join in guild {GuildId}.", guild.Id);
			return;
		}

		try
		{
			await message.RespondAsync(BuildAnnouncement(join, message.Id, null, restored, hasMaintainers), mention: false, cancellationToken: token);
		}
		catch (BadRequestException ex) when (ex.Code is 50021 or 160002)
		{
			// A system message may not be replyable. Keep the notice in that channel and link to it.
			try
			{
				await message.Channel.SendMessageAsync(BuildAnnouncement(join, message.Id, message.ChannelId, restored, hasMaintainers), token);
			}
			catch (Exception fallback) when (fallback is not OperationCanceledException)
			{
				logger.LogWarning(fallback, "Could not post a test-bot join notice in guild {GuildId}.", guild.Id);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not reply to a test-bot join in guild {GuildId}.", guild.Id);
		}
	}

	internal static DiscordMessageBuilder BuildAnnouncement(TestBotJoinEvidence join, ulong messageId, ulong? fallbackChannelId,
		bool restored, bool hasMaintainers)
	{
		var joinId = DiscordSnowflake.Format(messageId);
		var title = restored ? "Test bot restored" : "Test bot added";
		var text = $"## {title}\nBot: <@{join.BotId}> (`{join.BotId}`)\nAdded by: <@{join.InstallerId}>";
		if (fallbackChannelId is ulong channelId)
			text += $"\n[View the join message](https://discord.com/channels/{join.GuildId}/{DiscordSnowflake.Format(channelId)}/{joinId})";

		List<DiscordComponent> components = [new DiscordTextDisplayComponent(text)];
		if (!hasMaintainers)
		{
			var target = join.BotId + ":" + joinId;
			components.Add(new DiscordActionRowComponent([
				new DiscordButtonComponent(ButtonStyle.Primary, SelfAssignButton + target, "Assign myself as owner"),
				new DiscordButtonComponent(ButtonStyle.Secondary, AssignOtherButton + target, "Assign different owner")
			]));
		}
		return new DiscordMessageBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
			.WithNonce(joinId).WithEnforceNonce(true).AddComponents(new DiscordContainerComponent(components));
	}

	internal static bool CanAssign(bool administrator, bool allowSelfAssignment, ulong actor, ulong installer, ulong owner)
		=> actor is not 0 && owner is not 0 && (administrator || (allowSelfAssignment && actor == installer && owner == actor));

	internal static async Task OnInteractionAsync(DiscordInteraction interaction, IReadOnlySet<ulong> allowedGuilds,
		ulong primaryGuildId, IServiceScopeFactory? scopeFactory, ILogger logger, CancellationToken token)
	{
		if (scopeFactory is null || interaction.Data is not { } data)
			return;

		var customId = data.CustomId;
		var component = interaction.Type is InteractionType.Component;
		var selfAssign = component && customId?.StartsWith(SelfAssignButton, StringComparison.Ordinal) == true;
		var assignOther = component && customId?.StartsWith(AssignOtherButton, StringComparison.Ordinal) == true;
		// Older notices still let the eligible installer select themselves in the modal.
		var opening = assignOther || (component && customId?.StartsWith(AssignButton, StringComparison.Ordinal) == true);
		var submitting = interaction.Type is InteractionType.ModalSubmit && customId?.StartsWith(AssignModal, StringComparison.Ordinal) == true;
		if (!selfAssign && !opening && !submitting)
			return;

		var parts = customId!.Split(':');
		if (interaction.Guild is not { } guild || !allowedGuilds.Contains(guild.Id)
			|| interaction.User is not DiscordMember { IsBot: false, Id: not 0 } actor
			|| parts.Length != (submitting ? 4 : 3)
			|| !DiscordSnowflake.TryParseCanonical(parts[1], out var botId) || !DiscordSnowflake.TryParseCanonical(parts[2], out var messageId)
			|| (submitting && (!DiscordSnowflake.TryParseCanonical(parts[3], out var opener) || opener != actor.Id)))
		{
			await RespondAsync(interaction, "This owner assignment is not available here.", token);
			return;
		}

		var administrator = actor.Id == guild.OwnerId || (actor.Permissions & Permissions.Administrator) != 0;
		var allowSelfAssignment = guild.Id != primaryGuildId;
		if (!administrator && (assignOther || (selfAssign && !allowSelfAssignment)))
		{
			await RespondAsync(interaction, "Only a server admin can use this action here.", token);
			return;
		}

		var guildId = DiscordSnowflake.Format(guild.Id);
		var joinedAt = messageId.GetSnowflakeTime();
		if (opening)
		{
			using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
			lookup.CancelAfter(TimeSpan.FromSeconds(1.5));
			string? error = null;
			try
			{
				await using var scope = scopeFactory.CreateAsyncScope();
				var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
				var join = await TestBotJoinDiscovery.FindAsync(db, guildId, parts[1], joinedAt, lookup.Token);
				if (join is null)
					error = "This is no longer the latest join notice for that bot.";
				else if (!CanAssign(administrator, allowSelfAssignment, actor.Id,
					ulong.Parse(join.InstallerId, CultureInfo.InvariantCulture), actor.Id))
					error = "Only a server admin can assign another owner. Self-assignment is only available to installers in eligible servers.";
			}
			catch (Exception ex) when (!token.IsCancellationRequested)
			{
				logger.LogWarning(ex, "Could not verify the test-bot join in guild {GuildId}.", guild.Id);
				error = "I couldn't check this join right now. Try again.";
			}

			if (error is not null)
			{
				await RespondAsync(interaction, error, token);
				return;
			}

			var modal = new DiscordInteractionModalBuilder("Assign test bot owner", AssignModal + parts[1] + ":" + parts[2] + ":" + DiscordSnowflake.Format(actor.Id));
			modal.AddLabelComponent(new("Owner",
				administrator ? "Select the member who maintains this bot." : "Select yourself to confirm you maintain this bot.",
				new DiscordUserSelectComponent("Select a server member", OwnerSelect, required: true)));
			await interaction.CreateInteractionModalResponseAsync(modal, cancellationToken: token);
			return;
		}

		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource,
			new DiscordInteractionResponseBuilder().AsEphemeral(), cancellationToken: token);

		string result;
		var success = false;
		try
		{
			var ownerId = actor.Id;
			if (!selfAssign)
			{
				var selection = data.ModalComponents.OfType<DiscordLabelComponent>()
					.Select(label => label.Component).OfType<DiscordUserSelectComponent>()
					.FirstOrDefault(select => select.CustomId is OwnerSelect)?.SelectedValues;
				if (selection is not [var owner] || !DiscordSnowflake.TryParseCanonical(owner, out ownerId))
					throw new TestBotRegistryException(400, "Select a server member as the owner.");
			}
			if (!administrator && (!allowSelfAssignment || ownerId != actor.Id))
				throw new TestBotRegistryException(403, "You can only assign yourself on a bot you installed in this server.");

			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
			timeout.CancelAfter(TimeSpan.FromSeconds(12));
			var ownerLookup = guild.TryGetMemberAsync(ownerId, fetch: true, cancellationToken: timeout.Token);
			var botLookup = guild.TryGetMemberAsync(botId, fetch: true, cancellationToken: timeout.Token);
			await Task.WhenAll(ownerLookup, botLookup);
			if (await ownerLookup is not { IsBot: false })
				throw new TestBotRegistryException(400, "Choose a human member who is still in this server.");
			if (await botLookup is not { IsBot: true } currentBot)
				throw new TestBotRegistryException(409, "That bot is no longer in this server.");
			if (currentBot.JoinedAt.ToUnixTimeMilliseconds() > joinedAt.ToUnixTimeMilliseconds())
				throw new TestBotRegistryException(409, "That bot has rejoined. Use its latest join notice.");

			await using var scope = scopeFactory.CreateAsyncScope();
			var registry = scope.ServiceProvider.GetRequiredService<TestBotRegistryService>();
			await registry.AssignJoinOwnerAsync(guildId, parts[1], joinedAt, actor.Id, ownerId, administrator, allowSelfAssignment,
				[.. allowedGuilds.Select(DiscordSnowflake.Format)], timeout.Token);
			result = selfAssign
				? $"You’re now the registry owner for <@{parts[1]}>."
				: $"Assigned <@{DiscordSnowflake.Format(ownerId)}> as the registry owner for <@{parts[1]}>.";
			success = true;
		}
		catch (TestBotRegistryException ex)
		{
			result = ex.Message;
		}
		catch (Exception ex) when (!token.IsCancellationRequested)
		{
			logger.LogWarning(ex, "Could not assign a test-bot owner in guild {GuildId}.", guild.Id);
			result = "I couldn't complete the owner assignment. Check the registry before trying again.";
		}

		await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
			.AddComponents(ResponseCard(result, success ? DiscordColor.Green : DiscordColor.Red)), cancellationToken: token);
	}

	private static Task<DiscordInteractionCallbackResponse> RespondAsync(DiscordInteraction interaction, string text, CancellationToken token)
		=> interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
			new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components().WithAllowedMentions(Mentions.None)
				.AddComponents(ResponseCard(text, DiscordColor.Red)), cancellationToken: token);

	private static DiscordContainerComponent ResponseCard(string text, DiscordColor color)
		=> new([new DiscordTextDisplayComponent(text)], accentColor: color);
}
