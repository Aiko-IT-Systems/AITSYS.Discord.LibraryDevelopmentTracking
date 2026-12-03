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
				var res = await ctx.Client.GetInviteTargetUsersAsync(invite.Code);
				if (res.Count is not 0)
					await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Here is their invite link: {invite.Url}")], accentColor: DiscordColor.Green)).WithAllowedMentions(Mentions.None));
				else
					await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to create an invite for {user.Mention()}.")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
			}
			else
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents([container.AddComponent(new DiscordTextDisplayComponent("Creating invite.."))]).DisableAllComponents());
				var selectedRoleIds = result.Result.Values.Select(x => Convert.ToUInt64(x));
				var invite = await ctx.Guild!.GetDefaultChannel()!.CreateInviteAsync(unique: true, roleIds: [.. selectedRoleIds], targetUserIds: [user.Id]);
				var res = await ctx.Client.GetInviteTargetUsersAsync(invite.Code);
				if (res.Count is not 0)
					await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"You have selected the roles <@&{string.Join(">, <@&", selectedRoleIds)}>\nHere is their invite link: {invite.Url}")], accentColor: DiscordColor.Green)).WithAllowedMentions(Mentions.None));
				else
					await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Failed to create an invite for {user.Mention()}.")], accentColor: DiscordColor.Red)).WithAllowedMentions(Mentions.None));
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

	[SlashCommand("update_invite_users_bulk", "Replace the allowed users on an existing invite in this server")]
	[ApplicationCommandRequireUserPermissions(Permissions.Administrator, ignoreDms: false)]
	public async Task UpdateInviteUsersBulkAsync(
		InteractionContext ctx,
		[Option("invite", "An invite code or Discord invite link in this server")] string inviteInput)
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
			return;

		var interaction = result.Result.Interaction;
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != guild.Id)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Submit this form from the same server and account that opened it.", DiscordColor.Red));
			return;
		}

		var input = interaction.Data.ModalComponents.OfType<DiscordLabelComponent>()
			.Select(label => label.Component).OfType<DiscordTextInputComponent>()
			.FirstOrDefault(component => component.CustomId == userIdsField)?.Value;
		HashSet<ulong> ids = [];
		var lines = input?.Split('\n') ?? [];
		for (var i = 0; i < lines.Length; i++)
		{
			var line = lines[i].Trim();
			if (line.Length is 0)
				continue;
			if (!ulong.TryParse(line, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) || id is 0)
			{
				await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response($"Line **{i + 1}** is not a valid user ID. No changes were made.", DiscordColor.Red));
				return;
			}
			ids.Add(id);
		}

		if (ids.Count is 0)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Supply at least one user ID. An empty list cannot be applied.", DiscordColor.Red));
			return;
		}

		DiscordInvite invite;
		HashSet<ulong> current;
		try
		{
			invite = await ctx.Client.GetInviteByCodeAsync(code);
			if (invite.Guild?.Id != guild.Id)
			{
				await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("That invite does not belong to this server. No changes were made.", DiscordColor.Red));
				return;
			}
			current = (await invite.GetTargetUsersAsync()).ToHashSet();
		}
		catch (NotFoundException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("Discord could not find the invite or its target-user list. No changes were made.", DiscordColor.Red));
			return;
		}
		catch (UnauthorizedException)
		{
			await interaction.EditOriginalResponseAsync(InviteTargetUpdate.Response("The bot could not access the invite's target-user list. Check its permissions. No changes were made.", DiscordColor.Red));
			return;
		}

		var details = $"**Invite:** `{code}` in this server.\nThe pasted list will replace the allowed users. The invite link and roles will stay the same.";
		await InviteTargetUpdate.ApplyAsync(ctx.Client, interaction, guild.Id, invite, current, ids, details);
	}

	[SlashCommand("sync_invite_users", "Sync an existing locked invite with non-bot members of this guild")]
	[ApplicationCommandRequireUserPermissions(Permissions.Administrator, ignoreDms: false)]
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

			current = (await invite.GetTargetUsersAsync()).ToHashSet();
			if (current.Count == 0)
			{
				await ctx.EditResponseAsync(InviteTargetUpdate.Response("This command only syncs invites that already have a nonempty target-user list.", DiscordColor.Yellow));
				return;
			}

			var members = await guild.GetAllMembersAsync();
			desired = members.Where(member => !member.IsBot).Select(member => member.Id).ToHashSet();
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
		await InviteTargetUpdate.ApplyAsync(ctx.Client, ctx.Interaction, guild.Id, invite, current, desired, route);
	}

	private static string GuildLabel(string name, ulong id) => $"{name.Replace('\r', ' ').Replace('\n', ' ').Sanitize()} (`{id}`)";


	[SlashCommand("get_role_user_ids", "Export user IDs for members with any of the selected roles")]
	[ApplicationCommandRequireUserPermissions(Permissions.Administrator, ignoreDms: false)]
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
