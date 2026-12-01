// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;
using DisCatSharp.ApplicationCommands;
using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.EventArgs;
using DisCatSharp.Exceptions;
using DisCatSharp.Interactivity.Extensions;

using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Commands;

[SlashCommandGroup("housekeeping", "Housekeeping commands for library tracking", integrationTypes: [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall], allowedContexts: [InteractionContextType.Guild, InteractionContextType.PrivateChannel, InteractionContextType.BotDm], defaultMemberPermissions: (long)Permissions.Administrator)]
public class LibraryHouseKeepingCommands : ApplicationCommandsModule
{
	[SlashCommand("add_library", "Add a library and create its implementation row for every tracked feature")]
	public async Task AddLibraryAsync(
		InteractionContext ctx,
		[Option("name", "The library name")] string name,
		[Option("repository", "The GitHub repository URL")] string repositoryUrl)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (!ctx.User.IsStaff && ctx.UserId is not 856780995629154305)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("Adding libraries is limited to Discord staff."));
			return;
		}

		try
		{
			var scopeFactory = DiscordBot.TrackerScopeFactory ?? throw new InvalidOperationException("The tracker database is still starting up.");
			await using var scope = scopeFactory.CreateAsyncScope();
			var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
			var library = await tracker.CreateLibraryAsync(name, repositoryUrl, checked((long)ctx.UserId), ctx.User.Username);
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent(
				[
					new DiscordTextDisplayComponent($"Added **{library.Name}** with language **{library.Language}** and created its Not Started implementation for **{library.FeatureCount}** tracked features."),
					new DiscordTextDisplayComponent(library.RepositoryUrl)
				],
				accentColor: DiscordColor.Green)));
		}
		catch (ArgumentException ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent(ex.Message));
		}
		catch (InvalidOperationException ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent(ex.Message));
		}
		catch (Exception)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("Could not add that library. Check that the GitHub URL points to a repository the tracker can access, then try again."));
		}
	}

	[SlashCommand("remove_library", "Remove a library from active tracking while preserving its history")]
	public async Task RemoveLibraryAsync(
		InteractionContext ctx,
		[Autocomplete(typeof(TrackedLibraryListProvider)), Option("library", "The tracked library to remove", true)] string libraryKey)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (!ctx.User.IsStaff && ctx.UserId is not 856780995629154305)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("Removing libraries is limited to Discord staff."));
			return;
		}

		try
		{
			var scopeFactory = DiscordBot.TrackerScopeFactory ?? throw new InvalidOperationException("The tracker database is still starting up.");
			await using var scope = scopeFactory.CreateAsyncScope();
			var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
			var result = await tracker.DeactivateLibraryAsync(libraryKey, checked((long)ctx.UserId), ctx.User.Username);
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent($"Removed **{result.Name}** from active tracking. Its implementation and audit history were preserved across {result.FeatureCount} features."));
		}
		catch (KeyNotFoundException ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent(ex.Message));
		}
		catch (InvalidOperationException ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent(ex.Message));
		}
	}

	[SlashCommand("invite_user", "Invite a specific user")]
	public async Task InviteUserAsync(InteractionContext ctx, [Option("user", "The user to invite")] DiscordUser user)
	{
		var interactivity = ctx.Client.GetInteractivity();
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		var roleSelect = new DiscordRoleSelectComponent("Select the roles to assign to the user", customId: "role_select", minOptions: 0, maxOptions: 25);
		var actionRow = new DiscordActionRowComponent([roleSelect]);
		var actionRow2 = new DiscordActionRowComponent([new DiscordButtonComponent(ButtonStyle.Secondary, "skip_roles", "Skip role selection")]);
		var container = new DiscordContainerComponent([new DiscordTextDisplayComponent($"Please select the roles to assign to {user.Mention()}."), actionRow, actionRow2], accentColor: DiscordColor.Blue);
		var msg = await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents([container]));
		var result = await interactivity.WaitForEventArgsAsync<ComponentInteractionCreateEventArgs>(pred => pred.Message.Id == msg.Id && pred.Interaction.Data.ComponentType is ComponentType.RoleSelect or ComponentType.Button && pred.Interaction.User.Id == ctx.UserId && pred.Interaction.Data.CustomId is "skip_roles" or "role_select", TimeSpan.FromSeconds(30));
		var processed = false;
		if (result.TimedOut)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Interaction timed out.")], accentColor: DiscordColor.Yellow)).WithAllowedMentions(Mentions.None));
		}
		else
		{
			var interaction = result.Result.Interaction;
			await interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);
			if (interaction.Data.CustomId is "skip_roles")
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents([container.AddComponent(new DiscordTextDisplayComponent("Creating invite.."))]).DisableAllComponents());
				var invite = await ctx.Guild!.GetDefaultChannel()!.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, targetUserIds: [user.Id]);
				while (!processed)
				{
					var jobStatus = await ctx.Client.GetInviteTargetUsersJobStatusAsync(invite.Code);
					if (jobStatus.Status is InviteTargetUsersJobStatus.Completed)
					{
						processed = true;
						break;
					}
					else if (jobStatus.Status is InviteTargetUsersJobStatus.Failed)
					{
						await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to create an invite for {user.Mention()}: {jobStatus.ErrorMessage!.BlockCode("json")}.")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
						return;
					}
					await Task.Delay(5000);
				}
				await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Here is their invite link: {invite.Url}")], accentColor: DiscordColor.Green)).WithAllowedMentions(Mentions.None));
			}
			else
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents([container.AddComponent(new DiscordTextDisplayComponent("Creating invite.."))]).DisableAllComponents());
				var selectedRoleIds = result.Result.Values.Select(x => Convert.ToUInt64(x));
				var invite = await ctx.Guild!.GetDefaultChannel()!.CreateInviteAsync(unique: true, roleIds: [.. selectedRoleIds], targetUserIds: [user.Id]);
				while (!processed)
				{
					var jobStatus = await ctx.Client.GetInviteTargetUsersJobStatusAsync(invite.Code);
					if (jobStatus.Status is InviteTargetUsersJobStatus.Completed)
					{
						processed = true;
						break;
					}
					else if (jobStatus.Status is InviteTargetUsersJobStatus.Failed)
					{
						await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to create an invite for {user.Mention()}: {jobStatus.ErrorMessage!.BlockCode("json")}.")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
						return;
					}
					await Task.Delay(5000);
				}
				await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"You have selected the roles <@&{string.Join(">, <@&", selectedRoleIds)}>\nHere is their invite link: {invite.Url}")], accentColor: DiscordColor.Green)).WithAllowedMentions(Mentions.None));
			}
		}

	}

	[SlashCommand("invite_users_bulk", "Invite multiple users")]
	public async Task InviteUsersAsync(InteractionContext ctx)
	{
		var interactivity = ctx.Client.GetInteractivity();

		var modalBuilder = new DiscordInteractionModalBuilder("Locked invite creation");
		modalBuilder.AddTextDisplayComponent(new($"You can create an invite bound to a bunch of people here."));
		modalBuilder.AddLabelComponent(new("User IDs", "The user IDs to invite. One ID per line.", new DiscordTextInputComponent(TextComponentStyle.Paragraph, customId: "user_ids", minLength: 12, maxLength: 4000)));
		modalBuilder.AddLabelComponent(new("Roles", "Optional roles to assign", new DiscordRoleSelectComponent("No roles selected", "roles", 0, 5, required: false)));
		await ctx.CreateModalResponseAsync(modalBuilder);

		var modalResult = await interactivity.WaitForModalAsync(modalBuilder.CustomId);
		if (modalResult.TimedOut)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("You took too long to respond. Please try again.")], accentColor: DiscordColor.Red)));
			return;
		}

		await modalResult.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Creating invite..")], accentColor: DiscordColor.Yellow)).WithAllowedMentions(Mentions.None));

		var modalComponents = modalResult.Result.Interaction.Data.ModalComponents;
		var userIdsInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordTextInputComponent y && y.CustomId is "user_ids")?.Component as DiscordTextInputComponent)?.Value;
		var roleSelectInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordRoleSelectComponent y && y.CustomId is "roles")?.Component as DiscordRoleSelectComponent)?.SelectedValues;

		List<ulong> userIds = [];

		var userIdLines = userIdsInput?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
		foreach (var line in userIdLines ?? [])
		{
			if (ulong.TryParse(line.Trim(), out var userId))
				userIds.Add(userId);
			else
			{
				await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Invalid user ID: {line}")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
				return;
			}
		}

		DiscordInvite invite;
		var selectedRoleIds = roleSelectInput?.Select(x => Convert.ToUInt64(x));
		try
		{
			invite = await ctx.Guild!.GetDefaultChannel()!.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, roleIds: selectedRoleIds);
			await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Locking invite to users..")], accentColor: DiscordColor.Blue)).WithAllowedMentions(Mentions.None));

			await invite.AddTargetUsersAsync(userIds);
		}
		catch (BadRequestException ex)
		{
			await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to lock invite to users ({ex.Code}): {ex.JsonMessage?.BlockCode("json") ?? "Server did not respond with an error"}")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
			return;
		}

		var titleRow = new DiscordTextDisplayComponent($"Invite Created Successfully".Header2());
		var userTitleRow = new DiscordTextDisplayComponent("This invite is locked to the following user IDs".Header3());
		var userRow = new DiscordTextDisplayComponent(string.Join("\n", userIds.Select(x => x.ToString())).BlockCode());
		var roleTitleRow = new DiscordTextDisplayComponent("The following roles are assigned to the invite".Header3());
		var roleRow = new DiscordTextDisplayComponent(selectedRoleIds is not null && selectedRoleIds.Any() ? string.Join("\n", selectedRoleIds.Select(x => $"<@&{x}>")) : "No roles assigned");
		var inviteRow = new DiscordTextDisplayComponent($"Here is the invite link: {invite.Url}");
		var container = new DiscordContainerComponent([titleRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), userTitleRow, userRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), roleTitleRow, roleRow, new DiscordSeparatorComponent(true, SeparatorSpacingSize.Large), inviteRow], accentColor: DiscordColor.Green);
		await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
	}

	[SlashCommand("invite_from_guild", "Invite users of another guild to this one")]
	public async Task InviteGuildAsync(InteractionContext ctx, [Autocomplete(typeof(DiscordGuildListProvider)), Option("guild_id", "The guild ID to invite users from", true)] string guildIdStr)
	{
		var interactivity = ctx.Client.GetInteractivity();
		if (!ulong.TryParse(guildIdStr, out var guildId)
			|| !DiscordBot.Configuration.DiscordConfig.DiscordGuilds.Append(DiscordBot.Configuration.DiscordConfig.DiscordGuild).Contains(guildId)
			|| !ctx.Client.Guilds.TryGetValue(guildId, out var guild))
		{
			await ctx.CreateResponseAsync(
				InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components().AddComponents(
					new DiscordContainerComponent([new DiscordTextDisplayComponent("Select a configured source guild from the autocomplete suggestions.")], accentColor: DiscordColor.Red)));
			return;
		}

		var modalBuilder = new DiscordInteractionModalBuilder("Locked invite creation");
		modalBuilder.AddTextDisplayComponent(new($"You can create an invite bound to a bunch of members of a source guild."));
		modalBuilder.AddTextDisplayComponent(new($"The selected source guild is **{guild.Name}** ({guild.Id})"));
		modalBuilder.AddLabelComponent(new("Roles", "Optional roles to assign", new DiscordRoleSelectComponent("No roles selected", "roles", 0, 5, required: false)));
		await ctx.CreateModalResponseAsync(modalBuilder);

		var modalResult = await interactivity.WaitForModalAsync(modalBuilder.CustomId);
		if (modalResult.TimedOut)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("You took too long to respond. Please try again.")], accentColor: DiscordColor.Red)));
			return;
		}

		await modalResult.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Creating invite..")], accentColor: DiscordColor.Yellow)).WithAllowedMentions(Mentions.None));

		var modalComponents = modalResult.Result.Interaction.Data.ModalComponents;
		var roleSelectInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordRoleSelectComponent y && y.CustomId is "roles")?.Component as DiscordRoleSelectComponent)?.SelectedValues;

		var members = await guild.GetAllMembersAsync();
		List<ulong> userIds = [.. members.Select(x => x.Id)];

		DiscordInvite invite;
		var selectedRoleIds = roleSelectInput?.Select(x => Convert.ToUInt64(x));
		try
		{
			invite = await ctx.Guild!.GetDefaultChannel()!.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, roleIds: selectedRoleIds);
			await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Locking invite to users..")], accentColor: DiscordColor.Blue)).WithAllowedMentions(Mentions.None));
			await invite.AddTargetUsersAsync(userIds);
		}
		catch (BadRequestException ex)
		{
			await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to lock invite to users ({ex.Code}): {ex.JsonMessage?.BlockCode("json") ?? "Server did not respond with an error"}")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
			return;
		}

		var titleRow = new DiscordTextDisplayComponent($"Invite Created Successfully".Header2());
		var userTitleRow = new DiscordTextDisplayComponent("This invite is locked to the following guild".Header3());
		var userRow = new DiscordTextDisplayComponent($"**{guild.Name}** ({guild.Id})".BlockCode());
		var roleTitleRow = new DiscordTextDisplayComponent("The following roles are assigned to the invite".Header3());
		var roleRow = new DiscordTextDisplayComponent(selectedRoleIds is not null && selectedRoleIds.Any() ? string.Join("\n", selectedRoleIds.Select(x => $"<@&{x}>")) : "No roles assigned");
		var inviteRow = new DiscordTextDisplayComponent($"Here is the invite link: {invite.Url}");
		var container = new DiscordContainerComponent([titleRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), userTitleRow, userRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), roleTitleRow, roleRow, new DiscordSeparatorComponent(true, SeparatorSpacingSize.Large), inviteRow], accentColor: DiscordColor.Green);
		await modalResult.Result.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
	}
}
