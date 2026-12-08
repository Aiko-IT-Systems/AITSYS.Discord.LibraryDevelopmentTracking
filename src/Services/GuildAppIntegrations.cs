// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp.Entities;
using DisCatSharp.Exceptions;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed class GuildAppIntegrations(IMemoryCache cache, ILogger<GuildAppIntegrations> logger)
{
	internal const int SlotLimit = 50;
	private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _refreshLocks = new();

	internal ulong? ReadCachedBotId(ulong guildId, ulong integrationId)
		=> cache.TryGetValue(("guild-app-integrations", guildId), out Snapshot? snapshot)
			? snapshot?.BotIdsByIntegrationId.GetValueOrDefault(integrationId) : null;

	internal void Invalidate(ulong guildId)
		=> cache.Remove(("guild-app-integrations", guildId));

	internal Task<Snapshot?> ReadAsync(DiscordGuild guild, CancellationToken token)
		=> this.ReadAsync(guild.Id, guild.GetIntegrationsAsync, token);

	internal async Task<Snapshot?> ReadAsync(ulong guildId, Func<CancellationToken, Task<IReadOnlyList<DiscordIntegration>>> fetch, CancellationToken token)
	{
		var key = ("guild-app-integrations", guildId);
		if (cache.TryGetValue(key, out Snapshot? snapshot))
			return snapshot;

		var refreshLock = this._refreshLocks.GetOrAdd(guildId, _ => new(1, 1));
		await refreshLock.WaitAsync(token);
		try
		{
			if (cache.TryGetValue(key, out snapshot))
				return snapshot;

			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
			timeout.CancelAfter(TimeSpan.FromSeconds(3));
			try
			{
				snapshot = Summarize(await fetch(timeout.Token));
				return cache.Set(key, snapshot, TimeSpan.FromMinutes(1));
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or JsonException
				|| (ex is OperationCanceledException && !token.IsCancellationRequested))
			{
				logger.LogWarning(ex, "Could not read Discord app integrations for guild {GuildId}.", guildId);
				return cache.Set<Snapshot?>(key, null, TimeSpan.FromSeconds(30));
			}
		}
		finally
		{
			refreshLock.Release();
		}
	}

	internal static bool IsDiscordIntegration(DiscordIntegration integration)
		=> string.Equals(integration.Type, "discord", StringComparison.Ordinal);

	internal static ulong? ReadIntegrationBotId(DiscordIntegration integration)
		=> integration.Application?.AdditionalProperties.TryGetValue("bot", out var embeddedBot) is true
			&& embeddedBot is JObject bot
			&& DiscordSnowflake.TryParse((bot["id"] as JValue)?.Value?.ToString(), out var id) ? id : null;

	internal static Snapshot Summarize(IReadOnlyList<DiscordIntegration> integrations)
	{
		var count = 0;
		var installers = new Dictionary<ulong, DiscordUser>();
		var ambiguous = new HashSet<ulong>();
		var botIds = new Dictionary<ulong, ulong>();
		var applications = new Dictionary<ulong, ulong>();
		foreach (var integration in integrations)
		{
			if (!IsDiscordIntegration(integration))
				continue;

			++count;
			var linkedBotId = ReadIntegrationBotId(integration);
			if (integration.Id is not 0)
			{
				if (linkedBotId is { } bot)
					botIds[integration.Id] = bot;
				if (integration.Application is { Id: not 0 } app)
					applications[integration.Id] = app.Id;
			}
			// The pinned DisCatSharp release exposes application.bot as extension data. The
			// application snowflake is not always the bot snowflake. A commands-only app
			// still occupies a slot, but its installer isn't evidence of a bot install.
			if (integration.Scopes?.Contains("bot", StringComparer.Ordinal) is not true
				|| integration.User is not { Id: not 0, IsBot: false } installer
				|| linkedBotId is not { } botId)
				continue;

			if (!installers.TryAdd(botId, installer) && installers[botId].Id != installer.Id)
				ambiguous.Add(botId);
		}
		foreach (var botId in ambiguous)
			installers.Remove(botId);

		return new(count, installers, botIds, applications);
	}

	internal sealed record Snapshot(int Apps, IReadOnlyDictionary<ulong, DiscordUser> Installers,
		IReadOnlyDictionary<ulong, ulong> BotIdsByIntegrationId, IReadOnlyDictionary<ulong, ulong> ApplicationIdsByIntegrationId)
	{
		internal ulong? FindRemovalTarget(ulong botId, ulong trackerBotId)
		{
			if (botId is 0 || trackerBotId is 0 || botId == trackerBotId)
				return null;
			var matches = this.BotIdsByIntegrationId.Where(pair => pair.Value == botId).Select(pair => pair.Key)
				.Union(this.ApplicationIdsByIntegrationId.Where(pair => pair.Value == botId).Select(pair => pair.Key)).ToArray();
			return matches is [var id] && this.BotIdsByIntegrationId.GetValueOrDefault(id) != trackerBotId
				&& this.ApplicationIdsByIntegrationId.GetValueOrDefault(id) != trackerBotId ? id : null;
		}

		public int Free => Math.Max(0, SlotLimit - this.Apps);
	}
}
