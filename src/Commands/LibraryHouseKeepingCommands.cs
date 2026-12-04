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
using DisCatSharp.Experimental.Entities;
using DisCatSharp.Experimental.Enums;
using DisCatSharp.Interactivity.Extensions;

using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Commands;

[SlashCommandGroup("housekeeping", "Housekeeping commands for library tracking", integrationTypes: [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall], allowedContexts: [InteractionContextType.Guild, InteractionContextType.PrivateChannel, InteractionContextType.BotDm], defaultMemberPermissions: (long)Permissions.Administrator)]
[ApplicationCommandRequireUserPermissions(Permissions.Administrator, ignoreDms: false)]
public class LibraryHouseKeepingCommands : ApplicationCommandsModule
{
	[SlashCommand("add_library", "Add a library and create its implementation row for every tracked feature")]
	public async Task AddLibraryAsync(
		InteractionContext ctx,
		[Option("name", "The library name")] string name,
		[Option("repository", "The GitHub repository URL")] string repositoryUrl)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (!await CommandConfirmation.WaitAsync(ctx.Client, ctx.Interaction,
			$"## Add library\n**{name.Sanitize()}**\nRepository: {repositoryUrl.Sanitize()}\n\nThis creates a Not Started implementation for every tracked feature.",
			"Add library", "Adding the library..."))
			return;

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
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse(ex.Message, DiscordColor.Red));
		}
		catch (InvalidOperationException ex)
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse(ex.Message, DiscordColor.Red));
		}
		catch (Exception)
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("Could not add that library. Check that the GitHub URL points to a repository the tracker can access, then try again.", DiscordColor.Red));
		}
	}

	[SlashCommand("remove_library", "Remove a library from active tracking while preserving its history")]
	public async Task RemoveLibraryAsync(
		InteractionContext ctx,
		[Autocomplete(typeof(TrackedLibraryListProvider)), Option("library", "The tracked library to remove", true)] string libraryKey)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (!await CommandConfirmation.WaitAsync(ctx.Client, ctx.Interaction,
			$"## Remove library\nRemove **{libraryKey.Sanitize()}** from active tracking? Its implementation and audit history will be kept.",
			"Remove library", "Removing the library from active tracking...", destructive: true))
			return;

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
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse(ex.Message, DiscordColor.Red));
		}
		catch (InvalidOperationException ex)
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse(ex.Message, DiscordColor.Red));
		}
	}

	[SlashCommand("invite_user", "Invite a specific user")]
	public async Task InviteUserAsync(InteractionContext ctx, [Option("user", "The user to invite")] DiscordUser user)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (ctx.Guild?.GetDefaultChannel() is not { } channel)
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("No default invite channel is available in this server.", DiscordColor.Red));
			return;
		}

		var roleSelectId = $"invite-roles:{ctx.Interaction.Id}";
		var noRolesId = $"invite-no-roles:{ctx.Interaction.Id}";
		var roleSelect = new DiscordRoleSelectComponent("Select optional invite roles", customId: roleSelectId, minOptions: 1, maxOptions: 25);
		var rolesRow = new DiscordActionRowComponent([roleSelect]);
		var skipRow = new DiscordActionRowComponent([new DiscordButtonComponent(ButtonStyle.Secondary, noRolesId, "Continue without roles")]);
		var container = new DiscordContainerComponent([
			new DiscordTextDisplayComponent($"Choose optional roles for {user.Mention()}'s invite. You can review it before creating it."),
			rolesRow, skipRow
		], accentColor: DiscordColor.Blue);
		var roleWait = ctx.Client.GetInteractivity().WaitForEventArgsAsync<ComponentInteractionCreateEventArgs>(
			e => e.Interaction.User.Id == ctx.UserId && e.Interaction.GuildId == ctx.Interaction.GuildId &&
				((e.Interaction.Data.ComponentType is ComponentType.RoleSelect && e.Interaction.Data.CustomId == roleSelectId) ||
				 (e.Interaction.Data.ComponentType is ComponentType.Button && e.Interaction.Data.CustomId == noRolesId)),
			TimeSpan.FromSeconds(30));
		var message = await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
		var result = await roleWait;
		if (result.TimedOut || result.Result.Message.Id != message.Id)
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("Role selection expired. No invite was created.", DiscordColor.Yellow));
			return;
		}

		await result.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);
		var selectedRoleIds = result.Result.Interaction.Data.CustomId == noRolesId
			? []
			: result.Result.Values.Select(x => Convert.ToUInt64(x)).ToArray();
		var roles = FormatInviteRoles(selectedRoleIds);
		if (!await CommandConfirmation.WaitAsync(ctx.Client, ctx.Interaction,
			$"## Create locked invite\n**User:** {user.Mention()}\n**Channel:** {channel.Mention}\n**Roles on join:** {roles}",
			"Create invite", "Creating the invite..."))
			return;

		var invite = selectedRoleIds.Length is 0
			? await channel.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, targetUserIds: [user.Id])
			: await channel.CreateInviteAsync(unique: true, roleIds: selectedRoleIds, targetUserIds: [user.Id]);
		var targets = await ctx.Client.GetInviteTargetUsersAsync(invite.Code);
		if (!targets.Contains(user.Id))
		{
			await ctx.EditResponseAsync(CommandConfirmation.BuildResponse($"Could not verify an invite locked to {user.Mention()}.", DiscordColor.Red));
			return;
		}

		await ctx.EditResponseAsync(CommandConfirmation.BuildResponse(
			$"## Invite created\n**User:** {user.Mention()}\n**Roles on join:** {roles}\n**Invite:** {invite.Url}", DiscordColor.Green));
	}

	private static string FormatInviteRoles(IEnumerable<ulong> ids)
	{
		var roles = string.Join(", ", ids.Select(id => $"<@&{id}>"));
		return roles.Length is 0 ? "None" : roles;
	}

	[SlashCommand("invite_users_bulk", "Invite multiple users")]
	public async Task InviteUsersAsync(InteractionContext ctx)
	{
		var interactivity = ctx.Client.GetInteractivity();
		if (ctx.Guild?.GetDefaultChannel() is not { } channel)
		{
			await ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components()
					.AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("No default invite channel is available in this server.")], accentColor: DiscordColor.Red))
					.WithAllowedMentions(Mentions.None));
			return;
		}

		var modalBuilder = new DiscordInteractionModalBuilder("Locked invite creation");
		modalBuilder.AddTextDisplayComponent(new($"You can create an invite bound to a bunch of people here."));
		modalBuilder.AddLabelComponent(new("User IDs", "The user IDs to invite. One ID per line.", new DiscordTextInputComponent(TextComponentStyle.Paragraph, customId: "user_ids", minLength: 12, maxLength: 4000)));
		modalBuilder.AddLabelComponent(new("Roles", "Optional roles to assign", new DiscordRoleSelectComponent("No roles selected", "roles", 0, 5, required: false)));
		using var timeout = new CancellationTokenSource(DiscordBot.InteractivityTimeout);
		var submission = interactivity.WaitForModalAsync(modalBuilder.CustomId, timeout.Token);
		try
		{
			await ctx.CreateModalResponseAsync(modalBuilder);
		}
		catch
		{
			await timeout.CancelAsync();
			await submission;
			throw;
		}

		var modalResult = await submission;
		if (modalResult.TimedOut)
			return;

		var interaction = modalResult.Result.Interaction;
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != ctx.Interaction.GuildId)
		{
			await interaction.EditOriginalResponseAsync(CommandConfirmation.BuildResponse("Submit this form using the same account and server that opened it.", DiscordColor.Red));
			return;
		}

		var modalComponents = interaction.Data.ModalComponents;
		var userIdsInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordTextInputComponent y && y.CustomId is "user_ids")?.Component as DiscordTextInputComponent)?.Value;
		var roleSelectInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordRoleSelectComponent y && y.CustomId is "roles")?.Component as DiscordRoleSelectComponent)?.SelectedValues;

		HashSet<ulong> userIds = [];

		var userIdLines = userIdsInput?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
		foreach (var line in userIdLines ?? [])
		{
			if (ulong.TryParse(line.Trim(), out var userId) && userId is not 0)
				userIds.Add(userId);
			else
			{
				await interaction.EditOriginalResponseAsync(CommandConfirmation.BuildResponse("At least one line was not a valid user ID. No invite was created.", DiscordColor.Red));
				return;
			}
		}

		var selectedRoleIds = roleSelectInput?.Select(x => Convert.ToUInt64(x)).ToArray() ?? [];
		if (userIds.Count is 0)
		{
			await interaction.EditOriginalResponseAsync(CommandConfirmation.BuildResponse("Enter at least one valid user ID. No invite was created.", DiscordColor.Red));
			return;
		}

		if (!await CommandConfirmation.WaitAsync(ctx.Client, interaction,
			$"## Create locked invite\n**Allowed users:** {userIds.Count}\n**Channel:** {channel.Mention}\n**Roles on join:** {FormatInviteRoles(selectedRoleIds)}",
			"Create invite", "Creating the invite..."))
			return;

		DiscordInvite invite;
		try
		{
			invite = await channel.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, roleIds: selectedRoleIds.Length is 0 ? null : selectedRoleIds);
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Locking invite to users..")], accentColor: DiscordColor.Blue)).WithAllowedMentions(Mentions.None));

			await invite.AddTargetUsersAsync(userIds);
		}
		catch (BadRequestException ex)
		{
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to lock invite to users ({ex.Code}): {ex.JsonMessage?.BlockCode("json") ?? "Server did not respond with an error"}")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
			return;
		}

		var titleRow = new DiscordTextDisplayComponent($"Invite Created Successfully".Header2());
		var userTitleRow = new DiscordTextDisplayComponent("This invite is locked to the following user IDs".Header3());
		var userRow = new DiscordTextDisplayComponent(string.Join("\n", userIds.Select(x => x.ToString())).BlockCode());
		var roleTitleRow = new DiscordTextDisplayComponent("The following roles are assigned to the invite".Header3());
		var roleRow = new DiscordTextDisplayComponent(selectedRoleIds.Length is not 0 ? string.Join("\n", selectedRoleIds.Select(x => $"<@&{x}>")) : "No roles assigned");
		var inviteRow = new DiscordTextDisplayComponent($"Here is the invite link: {invite.Url}");
		var container = new DiscordContainerComponent([titleRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), userTitleRow, userRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), roleTitleRow, roleRow, new DiscordSeparatorComponent(true, SeparatorSpacingSize.Large), inviteRow], accentColor: DiscordColor.Green);
		await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
	}

	[SlashCommand("update_invite_users_bulk", "Replace the allowed users on an existing invite in this server")]
	public async Task UpdateInviteUsersBulkAsync(
		InteractionContext ctx,
		[Option("invite", "An invite code or Discord invite link in this server")] string inviteInput,
		[Option("file", "Optional .txt file with one user ID per line")] DiscordAttachment? file = null)
	{
		var code = InviteTargetUpdate.ParseCode(inviteInput);
		if (ctx.Guild is not { } guild || code is null)
		{
			var message = code is null ? "Supply a valid invite code or link." : "Run this command in the invite's server.";
			await ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components()
					.AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent(message)], accentColor: DiscordColor.Red))
					.WithAllowedMentions(Mentions.None));
			return;
		}

		DiscordInteraction? interaction;
		string? input;
		if (file is null)
		{
			(interaction, input) = await ReadInviteUpdateModalAsync(ctx, guild.Id);
			if (interaction is null)
				return;
		}
		else
		{
			interaction = ctx.Interaction;
			await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());

			string? readError;
			(input, readError) = await InviteUserList.ReadAttachmentAsync(file);
			if (readError is not null)
			{
				await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response(readError, DiscordColor.Red));
				return;
			}
		}

		var (ids, parseError) = InviteUserList.Parse(input);
		if (parseError is not null)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response(parseError, DiscordColor.Red));
			return;
		}

		DiscordInvite? invite;
		try
		{
			// A user-locked invite may reject the public lookup even when the bot can manage it.
			invite = (await guild.GetInvitesAsync()).FirstOrDefault(candidate => candidate.Code.Equals(code, StringComparison.Ordinal));
		}
		catch (UnauthorizedException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Discord denied access to this server’s invite list. No changes were made.", DiscordColor.Red));
			return;
		}
		catch (NotFoundException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Discord could not find this server’s invite list. No changes were made.", DiscordColor.Red));
			return;
		}

		if (invite is null)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("That invite was not found in this server. Check the code and server. No changes were made.", DiscordColor.Red));
			return;
		}

		HashSet<ulong> current;
		try
		{
			current = [.. await invite.GetTargetUsersAsync()];
		}
		catch (NotFoundException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Discord could not find the invite’s target-user list. No changes were made.", DiscordColor.Red));
			return;
		}
		catch (UnauthorizedException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Discord denied access to the invite’s target-user list. No changes were made.", DiscordColor.Red));
			return;
		}

		var details = $"**Invite:** `{code}` in this server.\nThe supplied list will replace the allowed users. The invite link and roles will stay the same.";
		await InviteTargetUpdate.ApplyAsync(ctx.Client, interaction, invite, current, ids, details);
	}

	private static async Task<(DiscordInteraction? Interaction, string? Input)> ReadInviteUpdateModalAsync(InteractionContext ctx, ulong guildId)
	{
		const string userIdsField = "user_ids";
		var modal = new DiscordInteractionModalBuilder("Update invite users");
		modal.AddLabelComponent(new("User IDs", "Paste the full list of users to allow, one ID per line.",
			new DiscordTextInputComponent(TextComponentStyle.Paragraph, customId: userIdsField, minLength: 12, maxLength: 4000)));

		using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var submission = ctx.Client.GetInteractivity().WaitForModalAsync(modal.CustomId, timeout.Token);
		try
		{
			await ctx.CreateModalResponseAsync(modal);
		}
		catch
		{
			timeout.Cancel();
			throw;
		}

		var result = await submission;
		if (result.TimedOut)
			return (null, null);

		var interaction = result.Result.Interaction;
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != guildId)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Submit this form from the same server and account that opened it.", DiscordColor.Red));
			return (null, null);
		}

		var input = interaction.Data.ModalComponents.OfType<DiscordLabelComponent>()
			.Select(label => label.Component).OfType<DiscordTextInputComponent>()
			.FirstOrDefault(component => component.CustomId == userIdsField)?.Value;
		return (interaction, input);
	}

	[SlashCommand("sync_invite_users", "Sync an existing locked invite with non-bot members of this guild")]
	public async Task SyncInviteUsersAsync(
		InteractionContext ctx,
		[Option("invite", "The destination invite code or Discord invite link")] string inviteInput)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (ctx.Guild is not { } guild)
		{
			await ctx.EditResponseAsync(InviteTargetUpdate.Response("Run this command in the source guild whose members you want to allow.", DiscordColor.Red));
			return;
		}

		var code = InviteTargetUpdate.ParseCode(inviteInput);
		if (code is null)
		{
			await ctx.EditResponseAsync(InviteTargetUpdate.Response("Supply a valid invite code or link.", DiscordColor.Red));
			return;
		}

		DiscordInvite invite;
		HashSet<ulong> current;
		HashSet<ulong> desired;
		try
		{
			invite = await ctx.Client.GetInviteByCodeAsync(code);
			if (invite.Guild is null)
			{
				await ctx.EditResponseAsync(InviteTargetUpdate.Response("That invite does not point to a server. No changes were made.", DiscordColor.Red));
				return;
			}

			current = [.. await invite.GetTargetUsersAsync()];
			if (current.Count == 0)
			{
				await ctx.EditResponseAsync(InviteTargetUpdate.Response("This command only syncs invites that already have a nonempty target-user list.", DiscordColor.Yellow));
				return;
			}

			var members = await guild.GetAllMembersAsync();
			desired = [.. members.Where(member => !member.IsBot).Select(member => member.Id)];
			if (desired.Count == 0)
			{
				await ctx.EditResponseAsync(InviteTargetUpdate.Response("The source guild returned no non-bot members. The invite was not changed.", DiscordColor.Yellow));
				return;
			}
		}
		catch (NotFoundException)
		{
			await ctx.EditResponseAsync(InviteTargetUpdate.Response("Discord could not find the invite, its target list, or the source guild. No changes were made.", DiscordColor.Red));
			return;
		}
		catch (Exception)
		{
			await ctx.EditResponseAsync(InviteTargetUpdate.Response("Could not prepare the invite sync. No changes were made.", DiscordColor.Red));
			return;
		}

		var destination = invite.Guild;
		var route = $"**Source:** {GuildLabel(guild.Name, guild.Id)}\n" +
			$"**Destination:** {GuildLabel(destination.Name, destination.Id)} (invite `{code}`)";
		await InviteTargetUpdate.ApplyAsync(ctx.Client, ctx.Interaction, invite, current, desired, route);
	}

	private static string GuildLabel(string name, ulong id) => $"{name.Replace('\r', ' ').Replace('\n', ' ').Sanitize()} (`{id}`)";


	[SlashCommand("get_role_user_ids", "Export user IDs for members with any of the selected roles")]
	public async Task GetRoleUserIdsAsync(InteractionContext ctx)
	{
		if (ctx.Guild is not { } guild)
		{
			await ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components()
					.AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent(
						"Run this command as an administrator in the guild whose roles you want to look up.")], accentColor: DiscordColor.Red))
					.WithAllowedMentions(Mentions.None));
			return;
		}

		const string roleSelectId = "roles";
		var modal = new DiscordInteractionModalBuilder("Get role user IDs");
		modal.AddLabelComponent(new("Roles", "Export members who have any selected role.",
			new DiscordRoleSelectComponent("Select roles", roleSelectId, minOptions: 1, maxOptions: 25, required: true)));

		using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
		var submission = ctx.Client.GetInteractivity().WaitForModalAsync(modal.CustomId, timeout.Token);
		try
		{
			await ctx.CreateModalResponseAsync(modal);
		}
		catch
		{
			timeout.Cancel();
			throw;
		}

		var result = await submission;
		if (result.TimedOut)
			return;

		var interaction = result.Result.Interaction;
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != guild.Id)
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("This role export must be submitted by the administrator who opened it.", DiscordColor.Red));
			return;
		}

		var selection = interaction.Data.ModalComponents.OfType<DiscordLabelComponent>()
			.Select(label => label.Component).OfType<DiscordRoleSelectComponent>()
			.FirstOrDefault(component => component.CustomId is roleSelectId)?.SelectedValues;
		HashSet<ulong> roles = [];
		if (selection is not null)
			foreach (var value in selection)
				if (ulong.TryParse(value, out var id) && guild.GetRole(id) is not null)
					roles.Add(id);

		if (selection is null || roles.Count is 0 || roles.Count != selection.Length)
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("Select one or more valid roles from this guild.", DiscordColor.Red));
			return;
		}

		if (roles.Contains(guild.Id))
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("Select specific roles. @everyone would require listing the entire guild.", DiscordColor.Red));
			return;
		}

		try
		{
			var ids = await SearchRoleMemberIdsAsync(guild, roles);
			if (ids.Length is 0)
			{
				await interaction.EditOriginalResponseAsync(RoleExportResponse("No members have any of those roles.", DiscordColor.Yellow));
				return;
			}

			const string fileName = "user-ids.txt";
			await using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", ids) + "\n"));
			await interaction.EditOriginalResponseAsync(RoleExportResponse($"## Role export\nFound **{ids.Length}** matching members.", DiscordColor.Green,
				new DiscordFileDisplayComponent($"attachment://{fileName}", spoiler: false)).AddFile(fileName, file));
		}
		catch (NotIndexedException)
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("Discord is still indexing this guild for member search. Try again shortly.", DiscordColor.Yellow));
		}
		catch (UnauthorizedException)
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("The bot needs the Manage Server permission to search guild members.", DiscordColor.Red));
		}
		catch (Exception)
		{
			await interaction.EditOriginalResponseAsync(RoleExportResponse("Could not complete the member search. No partial list was exported. Try again shortly.", DiscordColor.Red));
		}
	}

	private static DiscordWebhookBuilder RoleExportResponse(string text, DiscordColor color, DiscordFileDisplayComponent? file = null)
	{
		List<DiscordComponent> components = [new DiscordTextDisplayComponent(text)];
		if (file is not null)
			components.Add(file);

		return new DiscordWebhookBuilder().WithV2Components()
			.AddComponents(new DiscordContainerComponent(components, accentColor: color))
			.WithAllowedMentions(Mentions.None);
	}


	private static async Task<ulong[]> SearchRoleMemberIdsAsync(DiscordGuild guild, HashSet<ulong> roleIds)
	{
		const int pageSize = 1000;
		const int maxRolesPerFilter = 10;
		HashSet<ulong> ids = [];

		foreach (var roles in roleIds.Order().Chunk(maxRolesPerFilter))
		{
			var search = new DiscordGuildMemberSearchParams
			{
				Limit = pageSize,
				Sort = MemberSortType.UserIdAsc,
				OrQuery = new DiscordMemberFilter
				{
					RoleIds = new DiscordQuery { OrQuery = [.. roles.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))] }
				}
			};
			var found = 0;
			var expected = 0;
			ulong previous = 0;
			while (true)
			{
				var page = await guild.SearchMembersAsync(search);
				expected = Math.Max(expected, page.TotalResultCount);
				foreach (var entry in page.Members)
				{
					if (entry.Member is not { } member || member.Id <= previous)
						throw new InvalidOperationException("The member search did not return an advancing user ID cursor.");
					previous = member.Id;
					ids.Add(member.Id);
					found++;
				}

				if (page.Members.Count < pageSize && found >= expected)
					break;
				if (page.Members.Count is 0)
					throw new InvalidOperationException("The member search ended before returning the reported total.");
				search.After = new DiscordMemberPaginationFilter { UserId = previous };
			}
		}

		return [.. ids.Order()];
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

		if (ctx.Guild?.GetDefaultChannel() is not { } channel)
		{
			await ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithV2Components()
					.AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("No default invite channel is available in this server.")], accentColor: DiscordColor.Red))
					.WithAllowedMentions(Mentions.None));
			return;
		}

		var modalBuilder = new DiscordInteractionModalBuilder("Locked invite creation");
		modalBuilder.AddTextDisplayComponent(new($"You can create an invite bound to a bunch of members of a source guild."));
		modalBuilder.AddTextDisplayComponent(new($"The selected source guild is **{guild.Name}** ({guild.Id})"));
		modalBuilder.AddLabelComponent(new("Roles", "Optional roles to assign", new DiscordRoleSelectComponent("No roles selected", "roles", 0, 5, required: false)));
		using var timeout = new CancellationTokenSource(DiscordBot.InteractivityTimeout);
		var submission = interactivity.WaitForModalAsync(modalBuilder.CustomId, timeout.Token);
		try
		{
			await ctx.CreateModalResponseAsync(modalBuilder);
		}
		catch
		{
			await timeout.CancelAsync();
			await submission;
			throw;
		}

		var modalResult = await submission;
		if (modalResult.TimedOut)
			return;

		var interaction = modalResult.Result.Interaction;
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != ctx.Interaction.GuildId)
		{
			await interaction.EditOriginalResponseAsync(CommandConfirmation.BuildResponse("Submit this form using the same account and server that opened it.", DiscordColor.Red));
			return;
		}

		var modalComponents = interaction.Data.ModalComponents;
		var roleSelectInput = (modalComponents
			.OfType<DiscordLabelComponent>()
			.FirstOrDefault(x => x.Component is DiscordRoleSelectComponent y && y.CustomId is "roles")?.Component as DiscordRoleSelectComponent)?.SelectedValues;

		var members = await guild.GetAllMembersAsync();
		List<ulong> userIds = [.. members.Select(x => x.Id)];

		if (userIds.Count is 0)
		{
			await interaction.EditOriginalResponseAsync(CommandConfirmation.BuildResponse("The source server returned no members. No invite was created.", DiscordColor.Yellow));
			return;
		}

		var selectedRoleIds = roleSelectInput?.Select(x => Convert.ToUInt64(x)).ToArray() ?? [];
		if (!await CommandConfirmation.WaitAsync(ctx.Client, interaction,
			$"## Create locked invite\n**Source:** {GuildLabel(guild.Name, guild.Id)}\n**Destination:** {channel.Mention}\n**Allowed users:** {userIds.Count}\n**Roles on join:** {FormatInviteRoles(selectedRoleIds)}",
			"Create invite", "Creating the invite..."))
			return;

		DiscordInvite invite;
		try
		{
			invite = await channel.CreateInviteAsync(maxAge: 0, reason: $"Invited created by {ctx.User.Username}", unique: true, roleIds: selectedRoleIds.Length is 0 ? null : selectedRoleIds);
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Locking invite to users..")], accentColor: DiscordColor.Blue)).WithAllowedMentions(Mentions.None));
			await invite.AddTargetUsersAsync(userIds);
		}
		catch (BadRequestException ex)
		{
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to lock invite to users ({ex.Code}): {ex.JsonMessage?.BlockCode("json") ?? "Server did not respond with an error"}")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
			return;
		}

		var titleRow = new DiscordTextDisplayComponent($"Invite Created Successfully".Header2());
		var userTitleRow = new DiscordTextDisplayComponent("This invite is locked to the following guild".Header3());
		var userRow = new DiscordTextDisplayComponent($"**{guild.Name}** ({guild.Id})".BlockCode());
		var roleTitleRow = new DiscordTextDisplayComponent("The following roles are assigned to the invite".Header3());
		var roleRow = new DiscordTextDisplayComponent(selectedRoleIds.Length is not 0 ? string.Join("\n", selectedRoleIds.Select(x => $"<@&{x}>")) : "No roles assigned");
		var inviteRow = new DiscordTextDisplayComponent($"Here is the invite link: {invite.Url}");
		var container = new DiscordContainerComponent([titleRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), userTitleRow, userRow, new DiscordSeparatorComponent(false, SeparatorSpacingSize.Small), roleTitleRow, roleRow, new DiscordSeparatorComponent(true, SeparatorSpacingSize.Large), inviteRow], accentColor: DiscordColor.Green);
		await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
	}
}
