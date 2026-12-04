// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using DisCatSharp.Entities;
using DisCatSharp.Enums;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class TestBotJoinEvidence
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string InstallerId { get; set; }
	public DateTimeOffset JoinedAt { get; set; }
}

internal static class TestBotJoinDiscovery
{
	internal static string FormatId(ulong id) => id.ToString(CultureInfo.InvariantCulture);

	internal static void ConfigureTestBotJoinEvidence(this ModelBuilder modelBuilder)
	{
		var joins = modelBuilder.Entity<TestBotJoinEvidence>();
		joins.ToTable("TestBotJoinEvidence");
		joins.HasKey(join => new { join.GuildId, join.BotId });
		joins.Property(join => join.GuildId).HasMaxLength(20);
		joins.Property(join => join.BotId).HasMaxLength(20);
		joins.Property(join => join.InstallerId).HasMaxLength(20);
	}

	internal static TestBotJoinEvidence? Read(ulong guildId, DiscordMessage message)
		=> guildId is not 0 && message.Id is not 0 && message.MessageType is MessageType.GuildMemberJoin
			&& message.Author is { IsBot: true, Id: not 0 } bot && message.Actor is { IsBot: false, Id: not 0 } installer
			&& bot.Id != installer.Id
			? new()
			{
				GuildId = FormatId(guildId),
				BotId = FormatId(bot.Id),
				InstallerId = FormatId(installer.Id),
				JoinedAt = message.CreationTimestamp
			}
			: null;

	internal static Task<TestBotJoinEvidence?> FindAsync(TrackerDbContext database, string guildId, string botId,
		DateTimeOffset joinedAt, CancellationToken token)
		=> database.Set<TestBotJoinEvidence>().AsNoTracking().SingleOrDefaultAsync(join =>
			join.GuildId == guildId && join.BotId == botId && join.JoinedAt == joinedAt.ToUniversalTime(), token);

	internal static async Task<(bool Recorded, bool Restored, bool HasMaintainers)> RecordLiveJoinAsync(TrackerDbContext database,
		TestBotJoinEvidence join, CancellationToken token)
	{
		await using var transaction = await database.Database.BeginTransactionAsync(token);
		if (await StoreAsync(database, join.GuildId, [join], token) is 0)
			return default;

		// Only restore the registration in the server the bot actually rejoined.
		var entry = database.Set<TestBotRegistryEntry>().Where(row => row.GuildId == join.GuildId && row.BotId == join.BotId);
		var joinedAt = join.JoinedAt.ToUniversalTime();
		var now = DateTimeOffset.UtcNow;
		var restored = await entry.Where(row => row.RetiredAt < joinedAt).ExecuteUpdateAsync(setters => setters
			.SetProperty(row => row.RetiredAt, (DateTimeOffset?)null)
			.SetProperty(row => row.UpdatedAt, now), token) is not 0;

		var hasMaintainers = false;
		if (restored)
		{
			var maintainers = await entry.Select(row => row.MaintainerIds).SingleAsync(token);
			hasMaintainers = maintainers.Length is not 0;
			database.Add(new TestBotRegistryAuditEntry
			{
				GuildId = join.GuildId,
				BotId = join.BotId,
				ActorId = join.InstallerId,
				Action = "auto-restore",
				OccurredAt = now
			});
			await database.SaveChangesAsync(token);
			await new TestBotRegistryService(database).RecordObservedAsync(join.GuildId, [join.BotId], token);
		}

		await transaction.CommitAsync(token);
		return (true, restored, hasMaintainers);
	}

	private static Task<int> StoreAsync(TrackerDbContext database, string guildId, IReadOnlyCollection<TestBotJoinEvidence> evidence,
		CancellationToken token)
	{
		if (evidence.Count is 0)
			return Task.FromResult(0);

		var entries = evidence.Where(entry => entry.GuildId == guildId).GroupBy(entry => entry.BotId, StringComparer.Ordinal)
			.Select(group => group.MaxBy(entry => entry.JoinedAt)!).OrderBy(entry => entry.BotId, StringComparer.Ordinal).ToArray();
		var botIds = entries.Select(entry => entry.BotId).ToArray();
		var installerIds = entries.Select(entry => entry.InstallerId).ToArray();
		var joinedAt = entries.Select(entry => entry.JoinedAt.ToUniversalTime()).ToArray();

		return database.Database.ExecuteSqlAsync($"""
			INSERT INTO "TestBotJoinEvidence" ("GuildId", "BotId", "InstallerId", "JoinedAt")
			SELECT {guildId}, candidate."BotId", candidate."InstallerId", candidate."JoinedAt"
			FROM unnest({botIds}, {installerIds}, {joinedAt}) AS candidate("BotId", "InstallerId", "JoinedAt")
			ORDER BY candidate."BotId"
			ON CONFLICT ("GuildId", "BotId") DO UPDATE SET
				"InstallerId" = EXCLUDED."InstallerId", "JoinedAt" = EXCLUDED."JoinedAt"
			WHERE "TestBotJoinEvidence"."JoinedAt" < EXCLUDED."JoinedAt"
			""", token);
	}
}
