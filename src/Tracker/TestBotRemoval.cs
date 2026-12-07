// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later. See <https://www.gnu.org/licenses/> for details.

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.Extensions.Logging;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class TestBotRemoval
{
	internal static bool IsAppChannel(DiscordChannel channel, ulong guildId, ulong applicationId)
		=> guildId is not 0 && applicationId is not 0 && channel.Id is not 0
			&& channel.GuildId == guildId && channel.ApplicationId == applicationId
			&& channel.Type is not (ChannelType.Category or ChannelType.Private or ChannelType.Group);

	internal static async Task<bool> CleanAppChannelsAsync(DiscordClient discord, DiscordGuild guild,
		ulong applicationId, string reason, ILogger logger, CancellationToken token)
	{
		// Delete Guild Integration returns Missing Access for these installations. Never call it
		// here or infer channel ownership from a name, permission overwrite or bot member ID.
		IReadOnlyList<DiscordChannel> channels;
		try
		{
			channels = await guild.GetChannelsAsync(token);
		}
		catch (Exception ex) when (IsCleanupError(ex))
		{
			logger.LogWarning(ex, "Bot was kicked, but channels for app {ApplicationId} in guild {GuildId} could not be listed.", applicationId, guild.Id);
			return false;
		}

		var complete = true;
		// Guild channel lists are scoped by the request, but can omit guild_id. Only delete
		// after fetching the exact channel and verifying both identifiers on that response.
		foreach (var candidate in channels.Where(channel => channel.ApplicationId == applicationId))
		{
			if (token.IsCancellationRequested)
				return false;
			try
			{
				var current = await discord.GetChannelAsync(candidate.Id, fetch: true, cancellationToken: token);
				if (current.Id != candidate.Id || !IsAppChannel(current, guild.Id, applicationId))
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
				logger.LogWarning(ex, "Bot was kicked, but channel {ChannelId} for app {ApplicationId} in guild {GuildId} could not be cleaned up.", candidate.Id, applicationId, guild.Id);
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
