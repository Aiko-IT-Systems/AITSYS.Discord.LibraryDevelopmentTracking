// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Exceptions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class TestBotRetirement
{
	internal static bool MatchesIntegration(DiscordIntegration integration, ulong botId)
		=> IsDiscordIntegration(integration) &&
			(integration.Application?.Id == botId || ReadIntegrationBotId(integration) == botId);

	private static bool IsDiscordIntegration(DiscordIntegration integration)
		=> string.Equals(integration.Type, "discord", StringComparison.Ordinal);

	internal static ulong? ReadIntegrationBotId(DiscordIntegration integration)
		=> integration.Application?.AdditionalProperties.TryGetValue("bot", out var embeddedBot) is true
			&& embeddedBot is JObject bot
			&& ulong.TryParse((bot["id"] as JValue)?.Value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
			&& id is not 0 ? id : null;

	internal static bool IsUnknownMember(string response)
	{
		try
		{
			var code = JObject.Parse(response)["code"];
			return code?.Type is JTokenType.Integer && string.Equals(code.ToString(), "10007", StringComparison.Ordinal);
		}
		catch (JsonException)
		{
			return false;
		}
	}

	internal static async Task<bool?> ReadPresenceAsync(DiscordClient discord, ulong guildId, ulong botId, CancellationToken token)
	{
		if (!discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
			return null;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(5));
		try
		{
			try
			{
				// The member cache can be incomplete or stale. Only Discord's explicit
				// Unknown Member response proves that this bot is not a guild member.
				_ = await guild.GetMemberAsync(botId, fetch: true, cancellationToken: timeout.Token);
				return true;
			}
			catch (NotFoundException ex) when (IsUnknownMember(ex.WebResponse.Response))
			{
			}

			return ReadIntegrationPresence(await guild.GetIntegrationsAsync(timeout.Token), botId);
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or JsonException
			|| (ex is OperationCanceledException && !token.IsCancellationRequested))
		{
			discord.Logger.LogWarning(ex, "Could not verify Discord presence of bot {BotId} in guild {GuildId}.", botId, guildId);
			return null;
		}
	}

	internal static bool? ReadIntegrationPresence(IReadOnlyList<DiscordIntegration> integrations, ulong botId)
	{
		if (integrations.Any(row => MatchesIntegration(row, botId)))
			return true;

		// Discord can truncate this list at 50. Also, a bot installation with an
		// unidentifiable bot could belong to an older app with a different snowflake.
		if (integrations.Count >= GuildAppIntegrations.SlotLimit
			|| integrations.Any(row => IsDiscordIntegration(row) && (row.Application is not { Id: not 0 }
				|| (row.Scopes?.Contains("bot", StringComparer.Ordinal) is true && ReadIntegrationBotId(row) is null))))
			return null;

		return false;
	}

	internal static Task<bool> ReconcileAsync(DiscordClient discord, TrackerDbContext database, IReadOnlySet<ulong> guildIds,
		ulong botId, string actorId, CancellationToken token)
		=> ReconcileAsync(database, guildIds, botId, actorId, (guild, cancellation) => ReadPresenceAsync(discord, guild, botId, cancellation), token);

	internal static async Task<bool> ReconcileAsync(TrackerDbContext database, IReadOnlySet<ulong> guildIds, ulong botId, string actorId,
		Func<ulong, CancellationToken, Task<bool?>> readPresence, CancellationToken token)
	{
		if (botId is 0 || guildIds.Count is 0)
			return false;

		var bot = TestBotJoinDiscovery.FormatId(botId);
		var guilds = guildIds.Select(TestBotJoinDiscovery.FormatId).ToArray();
		var now = DateTimeOffset.UtcNow;
		var active = database.Set<TestBotRegistryEntry>().AsNoTracking()
			.Where(row => row.BotId == bot && guilds.Contains(row.GuildId) && row.RetiredAt == null);
		var original = await active.Select(row => new { row.GuildId, row.Revision }).ToListAsync(token);
		var results = await Task.WhenAll(guildIds.Select(guild => readPresence(guild, token)));
		if (results.Any(present => present is not false))
			return false;

		await using var transaction = await database.Database.BeginTransactionAsync(token);
		var audits = new List<TestBotRegistryAuditEntry>();
		foreach (var row in original.OrderBy(row => row.GuildId, StringComparer.Ordinal))
		{
			// A later rejoin or registry edit means this verification is no longer
			// a safe basis for changing the registration. Roll back the entire set.
			var updated = await active.Where(candidate => candidate.GuildId == row.GuildId && candidate.Revision == row.Revision
				&& !database.Set<TestBotJoinEvidence>().Any(join => join.BotId == bot && guilds.Contains(join.GuildId) && join.JoinedAt >= now)
				&& !database.Set<TestBotRegistryObservation>().Any(observation => observation.BotId == bot
					&& guilds.Contains(observation.GuildId) && observation.LastSeenAt >= now))
				.ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.RetiredAt, now)
					.SetProperty(candidate => candidate.UpdatedAt, now), token);
			if (updated is 0)
				return false;

			audits.Add(new TestBotRegistryAuditEntry
			{
				GuildId = row.GuildId,
				BotId = bot,
				ActorId = actorId,
				Action = "auto-retire",
				OccurredAt = now
			});
		}

		if (await active.AnyAsync(token))
			return false;

		database.AddRange(audits);
		await database.SaveChangesAsync(token);
		await transaction.CommitAsync(token);
		return true;
	}

	internal static async Task OnRemovalAsync(DiscordClient discord, IServiceScopeFactory? factory, IReadOnlySet<ulong> guilds,
		ulong guildId, ulong? candidate, CancellationToken token, ulong integrationId = 0)
	{
		if (factory is null || !guilds.Contains(guildId))
			return;

		try
		{
			await using var scope = factory.CreateAsyncScope();
			var integrations = scope.ServiceProvider.GetRequiredService<GuildAppIntegrations>();
			if (integrationId is not 0 && integrations.ReadCachedBotId(guildId, integrationId) is ulong cachedBotId && cachedBotId is not 0)
				candidate = cachedBotId;
			integrations.Invalidate(guildId);
			if (candidate is not ulong botId || botId is 0)
				return;

			var database = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var bot = TestBotJoinDiscovery.FormatId(botId);
			if (!await database.Set<TestBotRegistryEntry>().AnyAsync(row => row.BotId == bot && row.RetiredAt == null, token))
				return;

			var actor = TestBotJoinDiscovery.FormatId(discord.CurrentUser.Id);
			if (await ReconcileAsync(discord, database, guilds, botId, actor, token))
				return;

			// Discord can deliver the first removal event before the other view
			// (membership or integrations) reflects that removal.
			await Task.Delay(TimeSpan.FromSeconds(3), token);
			await ReconcileAsync(discord, database, guilds, botId, actor, token);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			discord.Logger.LogWarning(ex, "Could not reconcile a Discord app removal in guild {GuildId}.", guildId);
		}
	}
}
