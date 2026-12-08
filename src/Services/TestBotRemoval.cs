// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.Extensions.Logging;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal static class TestBotRemoval
{
	internal sealed record VerifiedChannel(ulong Id, ChannelType Type);

	internal sealed record ChannelCleanupPlan(IReadOnlyList<VerifiedChannel> Channels, bool Complete)
	{
		internal static ChannelCleanupPlan Empty { get; } = new([], true);
	}

	internal static bool IsAppChannel(DiscordChannel channel, ulong guildId, ulong applicationId, ulong? trackerId = null)
		=> IsEligibleChannel(channel, guildId, applicationId, trackerId) && channel.ApplicationId == applicationId;

	internal static bool IsVerifiedChannelAfterKick(DiscordChannel current, VerifiedChannel verified, ulong guildId, ulong applicationId, ulong? trackerId = null)
		=> IsEligibleChannel(current, guildId, applicationId, trackerId) && current.Id == verified.Id && current.Type == verified.Type
			&& (current.ApplicationId is null || current.ApplicationId == applicationId);

	private static bool IsEligibleChannel(DiscordChannel channel, ulong guildId, ulong applicationId, ulong? trackerId)
		=> guildId is not 0 && applicationId is not 0 && channel.Id is not 0 && channel.GuildId == guildId
			&& channel.Type is not (ChannelType.Category or ChannelType.Private or ChannelType.Group)
			&& !TrackerAppChannelProtection.IsProtected(channel.Id, channel.ApplicationId ?? applicationId, trackerId);

	internal static async Task<ChannelCleanupPlan> DiscoverAppChannelsAsync(DiscordClient discord, DiscordGuild guild,
		ulong applicationId, ILogger logger, CancellationToken token)
	{
		if (applicationId is 0)
			return ChannelCleanupPlan.Empty;

		IReadOnlyList<DiscordChannel> channels;
		try
		{
			channels = await guild.GetChannelsAsync(token);
		}
		catch (Exception ex) when (IsCleanupError(ex))
		{
			logger.LogWarning(ex, "Channels for app {ApplicationId} in guild {GuildId} could not be listed before kicking.", applicationId, guild.Id);
			return new([], false);
		}

		List<VerifiedChannel> verified = [];
		var complete = true;
		// Discord can clear application_id during the kick. Prove the guild and app
		// on a fresh channel response now, and carry only IDs verified in this operation.
		foreach (var candidate in channels.Where(channel => IsAppChannel(channel, guild.Id, applicationId, discord.CurrentUser?.Id)).DistinctBy(channel => channel.Id))
		{
			if (token.IsCancellationRequested)
				return new(verified, false);
			try
			{
				var current = await discord.GetChannelAsync(candidate.Id, fetch: true, cancellationToken: token);
				if (current.Id == candidate.Id && IsAppChannel(current, guild.Id, applicationId, discord.CurrentUser?.Id))
					verified.Add(new(current.Id, current.Type));
				else
					complete = false;
			}
			catch (NotFoundException ex) when (IsUnknownChannel(ex.WebResponse.Response))
			{
				// The channel is already gone.
			}
			catch (Exception ex) when (IsCleanupError(ex))
			{
				complete = false;
				logger.LogWarning(ex, "Could not verify channel {ChannelId} for app {ApplicationId} in guild {GuildId} before kicking.", candidate.Id, applicationId, guild.Id);
			}
		}

		return new(verified, complete);
	}

	internal static async Task<bool> CleanAppChannelsAsync(DiscordClient discord, DiscordGuild guild,
		ulong applicationId, ChannelCleanupPlan plan, string reason, ILogger logger, CancellationToken token)
	{
		var complete = plan.Complete;
		foreach (var verified in plan.Channels)
		{
			if (token.IsCancellationRequested)
				return false;
			try
			{
				var current = await discord.GetChannelAsync(verified.Id, fetch: true, cancellationToken: token);
				if (!IsVerifiedChannelAfterKick(current, verified, guild.Id, applicationId, discord.CurrentUser?.Id))
				{
					complete = false;
					continue;
				}

				await current.DeleteAsync(reason, token);
			}
			catch (NotFoundException ex) when (IsUnknownChannel(ex.WebResponse.Response))
			{
				// Discord or another moderator already removed it.
			}
			catch (Exception ex) when (IsCleanupError(ex))
			{
				complete = false;
				logger.LogWarning(ex, "Bot was kicked, but channel {ChannelId} for app {ApplicationId} in guild {GuildId} could not be cleaned up.", verified.Id, applicationId, guild.Id);
			}
		}

		return complete;
	}

	private static bool IsCleanupError(Exception ex)
		=> ex is DisCatSharpException or HttpRequestException or JsonException or OperationCanceledException;

	private static bool IsUnknownChannel(string response)
	{
		try
		{
			return JObject.Parse(response)["code"] is { Type: JTokenType.Integer } code && code.Value<int>() is 10003;
		}
		catch (JsonException)
		{
			return false;
		}
	}
}
