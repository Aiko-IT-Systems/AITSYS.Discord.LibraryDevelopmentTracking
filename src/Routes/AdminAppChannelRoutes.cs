// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using static AITSYS.Discord.LibraryDevelopmentTracking.Helpers.TrackerHttpResults;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class AdminAppChannelRoutes
{
	private const Permissions View = Permissions.AccessChannels;
	private sealed record Person(string Id, string Username, string? DisplayName = null, string? AvatarHash = null, bool IsBot = false, string? AppChannelEligibility = null);
	private sealed record Channel(string Id, string Name, string? Category, string? ApplicationId, Person? Bot, bool Registered,
		Person[] ExplicitUsers, bool HasRoleGrants, bool EveryoneDenied, bool Preview = false, bool Protected = false, string? AppChannelEligibility = null);
	private sealed record Snapshot(Channel[] Channels, Person[] BotsWithoutVisibleChannels, bool Preview = false, Person[]? UnsupportedBots = null);

	internal static void Map(RouteGroupBuilder routes, DiscordClient discord, IReadOnlySet<ulong> guildIds, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		var previewDeletes = new ConcurrentDictionary<(ulong Guild, string Channel), byte>();
		var configuredGuildIds = guildIds.Select(DiscordSnowflake.Format).ToArray();
		routes.MapGet("/{guildId}/app-channels", async (HttpContext context, ActivityAuthService auth, BotRegistryService registry, ActivitySystemHealth health, GuildEmbeddedApps embeddedApps, string guildId, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);
			if (!DiscordSnowflake.TryParseCanonical(guildId, out var id) || !guildIds.Contains(id))
				return Results.NotFound();
			context.Response.Headers.CacheControl = "no-store";
			if (designPreview)
			{
				if (!auth.IsDesignModeActive)
					return Results.NotFound();
				var (fixtureChannels, fixtureBots) = Preview();
				return Results.Json(BuildSnapshot(fixtureChannels.Where(channel => !previewDeletes.ContainsKey((id, channel.Id))), fixtureBots) with { Preview = true, UnsupportedBots = fixtureBots.Where(bot => bot.AppChannelEligibility == "surface-not-supported").ToArray() });
			}
			if (!discord.Guilds.TryGetValue(id, out var guild) || guild.IsUnavailable)
				return Error(503, "Discord channels are temporarily unavailable.");
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.StatusCode(403);
			try
			{
				if (await guild.TryGetMemberAsync(session.UserId, fetch: true, cancellationToken: token) is not { IsBot: false } member)
					return Results.StatusCode(403);
				var all = await health.ReadGuildChannelsAsync(guild, token);
				var visibleBotIds = guild.Members.Values.Where(member => member.IsBot)
					.Select(member => DiscordSnowflake.Format(member.Id)).ToArray();
				var registered = await registry.ListActiveBotIdsAsync(guildId, visibleBotIds, configuredGuildIds, token);
				var categories = all.Where(channel => channel.GuildId == id && channel.Type == ChannelType.Category && TestingChannelAccessOverwrites.CanView(channel, member))
					.ToDictionary(channel => channel.Id, channel => channel.Name);
				var eligibility = await embeddedApps.ReadAsync(guild, token);
				var visible = all.Where(channel => channel.GuildId == id && channel.Type == ChannelType.Application && TestingChannelAccessOverwrites.CanView(channel, member))
					.Select(channel =>
					{
						var row = Describe(guild, channel, categories, registered, discord.CurrentUser?.Id);
						return DiscordSnowflake.TryParseCanonical(row.ApplicationId, out var applicationId)
							? row with { AppChannelEligibility = eligibility?.ByApplication.GetValueOrDefault(applicationId) } : row;
					});
				var registeredPeople = registered.Select(bot =>
				{
					var person = ToPerson(guild, bot, isBot: true);
					return DiscordSnowflake.TryParseCanonical(bot, out var botId)
						? person with { AppChannelEligibility = eligibility?.ByBot.GetValueOrDefault(botId) } : person;
				}).ToArray();
				return Results.Json(BuildSnapshot(visible, registeredPeople) with
				{
					UnsupportedBots = eligibility is null ? null : registeredPeople.Where(bot => bot.AppChannelEligibility == "surface-not-supported").ToArray()
				});
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
			{
				return Error(503, "Discord channels are temporarily unavailable.");
			}
		});

		routes.MapDelete("/{guildId}/app-channels/{channelId}", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			ILogger<DiscordBot> logger, string guildId, string channelId, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(403);
			if (!DiscordSnowflake.TryParseCanonical(guildId, out var id) || !guildIds.Contains(id) || !DiscordSnowflake.TryParseCanonical(channelId, out var target))
				return Results.NotFound();
			context.Response.Headers.CacheControl = "no-store";
			if (designPreview)
			{
				if (!auth.IsDesignModeActive)
					return Results.NotFound();
				var previewChannel = Preview().Channels.FirstOrDefault(channel => channel.Id == channelId);
				return previewChannel?.Protected == true
					? Error(403, TrackerAppChannelProtection.Message)
					: previewChannel is null || !previewDeletes.TryAdd((id, channelId), 0)
					? Results.NotFound()
					: Results.Json(new { deleted = true });
			}
			if (!discord.Guilds.TryGetValue(id, out var guild) || guild.IsUnavailable)
				return Error(503, "Discord channels are temporarily unavailable.");
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.StatusCode(403);
			var gate = TestingChannelSync.Gate(id);
			if (!await gate.WaitAsync(0, token))
				return Error(409, "Another channel change is in progress. Try again in a moment.");
			try
			{
				if (await guild.TryGetMemberAsync(session.UserId, fetch: true, cancellationToken: token) is not { IsBot: false } member)
					return Results.StatusCode(403);
				DiscordChannel channel;
				try
				{
					channel = await discord.GetChannelAsync(target, fetch: true, cancellationToken: token);
				}
				catch (UnauthorizedException)
				{
					return Results.NotFound();
				}
				if (channel.Id != target || channel.GuildId != id || channel.Type != ChannelType.Application || !TestingChannelAccessOverwrites.CanView(channel, member))
					return Results.NotFound();
				var trackerId = discord.CurrentUser?.Id ?? guild.CurrentMember?.Id;
				if (TrackerAppChannelProtection.IsProtected(channel, trackerId))
					return Error(403, TrackerAppChannelProtection.Message);
				if (trackerId is null or 0)
					return Error(503, "Tracker identity is temporarily unavailable.");
				await channel.DeleteAsync($"Deleted from Tracker Admin by {session.UserId}", token);
				try
				{
					await TestingChannelSync.ForgetAsync(db, guildId, channelId, CancellationToken.None);
				}
				catch (DbUpdateException ex)
				{
					logger.LogWarning(ex, "Discord deleted app channel {ChannelId} in guild {GuildId}, but tracker cleanup failed.", target, id);
				}
				return Results.Json(new { deleted = true });
			}
			catch (NotFoundException)
			{
				return Results.NotFound();
			}
			catch (UnauthorizedException)
			{
				return Error(403, "Discord did not allow the tracker to delete this channel.");
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
			{
				logger.LogWarning(ex, "Could not delete app channel {ChannelId} in guild {GuildId}.", target, id);
				return Error(503, "Discord could not confirm deletion. Refresh before retrying.");
			}
			finally
			{
				gate.Release();
			}
		});
	}

	private static Channel Describe(DiscordGuild guild, DiscordChannel channel, Dictionary<ulong, string> categories, IReadOnlySet<string> registered, ulong? trackerId)
	{
		var application = channel.ApplicationId is { } app ? DiscordSnowflake.Format(app) : null;
		var tracker = trackerId ?? guild.CurrentMember?.Id;
		var explicitUsers = channel.PermissionOverwrites
			.Where(overwrite => overwrite.Type == OverwriteType.Member && (overwrite.Allowed & View) != 0
				&& overwrite.Id != channel.ApplicationId && overwrite.Id != tracker)
			.Select(overwrite => ToPerson(guild, DiscordSnowflake.Format(overwrite.Id)))
			.Where(person => !person.IsBot).OrderBy(person => person.DisplayName ?? person.Username, StringComparer.OrdinalIgnoreCase).ToArray();
		var roleGrants = channel.PermissionOverwrites.Any(overwrite =>
			overwrite.Type == OverwriteType.Role && overwrite.Id != guild.Id && (overwrite.Allowed & View) != 0);
		var everyoneDenied = TestingChannelAccessOverwrites.EveryoneDeniesView(channel, guild.Id);
		return new(DiscordSnowflake.Format(channel.Id), channel.Name, channel.ParentId is { } parent ? categories.GetValueOrDefault(parent) : null,
			application, application is null ? null : ToPerson(guild, application, isBot: true), application is not null && registered.Contains(application),
			explicitUsers, roleGrants, everyoneDenied, Protected: TrackerAppChannelProtection.IsProtected(channel, tracker));
	}

	private static Person ToPerson(DiscordGuild guild, string id, bool isBot = false)
		=> DiscordSnowflake.TryParseCanonical(id, out var memberId) && guild.Members.TryGetValue(memberId, out var member)
			? new(id, member.Username, member.DisplayName, member.AvatarHash, member.IsBot)
			: new(id, id, IsBot: isBot);

	private static Snapshot BuildSnapshot(IEnumerable<Channel> channels, IEnumerable<Person> registered)
	{
		var visible = channels.OrderBy(channel => channel.Name, StringComparer.OrdinalIgnoreCase).ThenBy(channel => channel.Id, StringComparer.Ordinal).ToArray();
		var associations = visible.Where(channel => channel.Registered && channel.ApplicationId is not null)
			.Select(channel => channel.ApplicationId!).ToHashSet(StringComparer.Ordinal);
		return new(visible, [.. registered.Where(bot => !associations.Contains(bot.Id))
			.OrderBy(bot => bot.DisplayName ?? bot.Username, StringComparer.OrdinalIgnoreCase).ThenBy(bot => bot.Id, StringComparer.Ordinal)]);
	}

	private static (Channel[] Channels, Person[] Bots) Preview()
	{
		Person catBot = new("900000000000000201", "catbot", "Cat Bot", IsBot: true);
		Person otherBot = new("900000000000000202", "unlinkedbot", "Unregistered Bot", IsBot: true);
		Person sleepyBot = new("900000000000000203", "sleepybot", "Sleepy Bot", IsBot: true, AppChannelEligibility: "surface-not-supported");
		Person guest = new("900000000000000204", "localtester", "Local Tester");
		return ([
			new("900000000000000211", "cat-playground", "App Channels", catBot.Id, catBot, true, [guest], true, true, Preview: true, AppChannelEligibility: "enabled"),
			new("900000000000000212", "unregistered-bot", "App Channels", otherBot.Id, otherBot, false, [], false, false, Preview: true),
			new(DiscordSnowflake.Format(TrackerAppChannelProtection.CapTrackingChannelId), "missing-app-id", null, null, null, false, [], false, true, Preview: true,
				Protected: TrackerAppChannelProtection.IsProtected(TrackerAppChannelProtection.CapTrackingChannelId, null, null))
		], [catBot, sleepyBot]);
	}

}
