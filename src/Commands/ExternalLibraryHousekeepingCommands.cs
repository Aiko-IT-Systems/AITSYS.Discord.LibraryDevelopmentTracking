// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.ApplicationCommands;
using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Commands;

[SlashCommandGroup("external_housekeeping", "Restricted housekeeping commands for external guilds", integrationTypes: [ApplicationCommandIntegrationTypes.UserInstall], allowedContexts: [InteractionContextType.Guild])]
public class ExternalLibraryHousekeepingCommands : ApplicationCommandsModule
{
	[SlashCommand("sync_invite_users", "Sync an existing locked invite with non-bot members of this guild")]
	[RequireTeamMemberOrDiscordStaff]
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
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class RequireTeamMemberOrDiscordStaffAttribute : ApplicationCommandCheckBaseAttribute
{
	private static readonly ApplicationCommandRequireTeamMemberAttribute s_teamMemberCheck = new();

	public override Task<bool> ExecuteChecksAsync(BaseContext ctx)
		=> ctx.User.IsStaff
			? Task.FromResult(true)
			: ctx.Client.CurrentApplication is not null
				? s_teamMemberCheck.ExecuteChecksAsync(ctx)
				: Task.FromResult(false);
}
