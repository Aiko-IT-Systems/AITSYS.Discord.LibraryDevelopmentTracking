// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class TestBotRegistryEntry
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string[] MaintainerIds { get; set; }
	public string? Purpose { get; set; }
	public Guid? LibraryId { get; set; }
	public DateTimeOffset UpdatedAt { get; set; }
	public DateTimeOffset? RetiredAt { get; set; }
	public uint Revision { get; set; }
	public TestBotRegistryObservation? Observation { get; set; }
}

public sealed class TestBotRegistryObservation
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public DateTimeOffset LastSeenAt { get; set; }
}

public sealed class TestBotRegistryAuditEntry
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string ActorId { get; set; }
	public required string Action { get; set; }
	public DateTimeOffset OccurredAt { get; set; }
}

public static class TestBotRegistryModel
{
	public static void ConfigureTestBotRegistry(this ModelBuilder modelBuilder)
	{
		var bots = modelBuilder.Entity<TestBotRegistryEntry>();
		bots.ToTable("TestBotRegistry");
		bots.HasKey(entity => new { entity.GuildId, entity.BotId });
		bots.Property(entity => entity.GuildId).HasMaxLength(20);
		bots.Property(entity => entity.BotId).HasMaxLength(20);
		bots.Property(entity => entity.MaintainerIds).HasColumnType("text[]").IsRequired();
		bots.Property(entity => entity.Purpose).HasMaxLength(500);
		bots.Property(entity => entity.Revision).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		bots.HasOne<TrackedLibrary>().WithMany().HasForeignKey(entity => entity.LibraryId).OnDelete(DeleteBehavior.SetNull);

		var observations = modelBuilder.Entity<TestBotRegistryObservation>();
		observations.ToTable("TestBotRegistryObservations");
		observations.HasKey(entity => new { entity.GuildId, entity.BotId });
		observations.Property(entity => entity.GuildId).HasMaxLength(20);
		observations.Property(entity => entity.BotId).HasMaxLength(20);
		bots.HasOne(entity => entity.Observation).WithOne()
			.HasForeignKey<TestBotRegistryObservation>(entity => new { entity.GuildId, entity.BotId });

		var audits = modelBuilder.Entity<TestBotRegistryAuditEntry>();
		audits.ToTable("TestBotRegistryAudit");
		audits.HasKey(entity => entity.Id);
		audits.HasIndex(entity => new { entity.GuildId, entity.BotId, entity.OccurredAt });
		audits.Property(entity => entity.GuildId).HasMaxLength(20);
		audits.Property(entity => entity.BotId).HasMaxLength(20);
		audits.Property(entity => entity.ActorId).HasMaxLength(20);
		audits.Property(entity => entity.Action).HasMaxLength(12);
	}
}

public sealed record TestBotRegistryRow(string BotId, string[] MaintainerIds, string? Purpose,
	Guid? LibraryId, DateTimeOffset UpdatedAt, DateTimeOffset? RetiredAt, DateTimeOffset? LastSeenAt, uint Revision, string? RegistrationGuildId = null);

public sealed record TestBotRegistryMutation(string? GuildId, string? BotId, string?[]? MaintainerIds,
	string? Purpose, Guid? LibraryId, uint? ExpectedRevision, string? Action);

public sealed class TestBotRegistryException(int statusCode, string message) : Exception(message)
{
	public int StatusCode { get; } = statusCode;
}

public sealed class TestBotRegistryService(TrackerDbContext database)
{
	private const long RosterAssignmentLock = 6983950242685933741L;
	private const string ClearMaintainersAction = "unassign";

	public async Task<IReadOnlyList<TestBotRegistryRow>> ListAsync(string guildId, CancellationToken cancellationToken,
		string[]? visibleBotIds = null, string[]? configuredGuildIds = null)
	{
		var query = database.Set<TestBotRegistryEntry>().AsNoTracking();
		query = visibleBotIds is { Length: > 0 } && configuredGuildIds is { Length: > 0 }
			? query.Where(entity => entity.GuildId == guildId
				|| (configuredGuildIds.Contains(entity.GuildId) && visibleBotIds.Contains(entity.BotId)))
			: query.Where(entity => entity.GuildId == guildId);

		var candidates = await query.OrderByDescending(entity => entity.GuildId == guildId)
			.ThenBy(entity => entity.RetiredAt != null).ThenBy(entity => entity.GuildId)
			.Select(entity => new TestBotRegistryRow(entity.BotId, entity.MaintainerIds, entity.Purpose,
				entity.LibraryId, entity.UpdatedAt, entity.RetiredAt, entity.Observation == null ? null : entity.Observation.LastSeenAt,
				entity.Revision, entity.GuildId))
			.ToListAsync(cancellationToken);

		// A local registration wins; otherwise prefer an active source and never copy it.
		return [.. candidates.DistinctBy(entity => entity.BotId).OrderBy(entity => entity.RetiredAt != null).ThenBy(entity => entity.BotId)];
	}

	public async Task<TestBotRegistryRow> MutateAsync(TestBotRegistryMutation request, string actorId, CancellationToken cancellationToken)
	{
		var guildId = ValidateSnowflake(request.GuildId, "Server ID");
		var botId = ValidateSnowflake(request.BotId, "Bot ID");
		actorId = ValidateSnowflake(actorId, "Actor ID");
		var action = request.Action;
		if (action is not ("save" or "retire" or "restore"))
			throw new TestBotRegistryException(400, "Choose whether to save, retire, or restore the bot.");

		var entry = await database.Set<TestBotRegistryEntry>().Include(entity => entity.Observation)
			.SingleOrDefaultAsync(entity => entity.GuildId == guildId && entity.BotId == botId, cancellationToken);
		var creating = request.ExpectedRevision is null && action is "save";
		var now = DateTimeOffset.UtcNow;
		if (creating)
		{
			if (entry is not null)
				throw new TestBotRegistryException(409, "That bot is already registered in this server.");
			entry = new() { GuildId = guildId, BotId = botId, MaintainerIds = [] };
		}
		else
		{
			if (request.ExpectedRevision is null)
				throw new TestBotRegistryException(400, "Reload the bot before changing its status.");
			if (entry is null)
				throw new TestBotRegistryException(404, "That bot isn't registered in this server.");
			if (entry.Revision != request.ExpectedRevision || action is "restore" != entry.RetiredAt is not null)
				throw new TestBotRegistryException(409, "This bot or its status changed. Reload the registry before trying again.");
		}

		var auditAction = action;
		if (action is "retire")
			entry.RetiredAt = now;
		else if (action is "restore")
			entry.RetiredAt = null;
		else
		{
			if (request.MaintainerIds is not { Length: <= 10 } || (creating && request.MaintainerIds.Length is 0))
				throw new TestBotRegistryException(400, creating ? "Enter between 1 and 10 maintainer IDs." : "Provide a list of up to 10 maintainer IDs.");
			var maintainers = request.MaintainerIds.Select(id => ValidateSnowflake(id, "Maintainer ID")).Distinct(StringComparer.Ordinal).ToArray();
			var purpose = request.Purpose?.Trim();
			if (purpose?.Length > 500 || purpose?.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) == true)
				throw new TestBotRegistryException(400, "Keep the purpose to 500 characters, without control characters.");
			if (request.LibraryId is Guid libraryId && request.LibraryId != entry.LibraryId
				&& !await database.Libraries.AnyAsync(entity => entity.Id == libraryId && entity.IsActive, cancellationToken))
				throw new TestBotRegistryException(400, "Choose an active library.");

			auditAction = creating ? "register" : (entry.MaintainerIds.Length is not 0 && maintainers.Length is 0) ? ClearMaintainersAction : "update";
			entry.MaintainerIds = maintainers;
			entry.Purpose = string.IsNullOrEmpty(purpose) ? null : purpose;
			entry.LibraryId = request.LibraryId;
		}

		entry.UpdatedAt = now;
		if (creating)
			database.Add(entry);
		database.Add(new TestBotRegistryAuditEntry
		{
			GuildId = guildId,
			BotId = botId,
			ActorId = actorId,
			Action = auditAction,
			OccurredAt = now
		});

		try
		{
			await database.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateConcurrencyException)
		{
			throw new TestBotRegistryException(409, "This bot changed during your edit. Reload the registry before trying again.");
		}
		catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
		{
			throw new TestBotRegistryException(409, "The bot or linked library changed. Reload the registry before trying again.");
		}

		return new(entry.BotId, entry.MaintainerIds, entry.Purpose, entry.LibraryId,
			entry.UpdatedAt, entry.RetiredAt, entry.Observation?.LastSeenAt, entry.Revision, entry.GuildId);
	}

	internal async Task AssignJoinOwnerAsync(string guildId, string botId, DateTimeOffset joinedAt, ulong actor, ulong owner,
		bool administrator, bool allowSelfAssignment, string[] allowedGuildIds, CancellationToken token)
	{
		if (!allowedGuildIds.Contains(guildId, StringComparer.Ordinal))
			throw new TestBotRegistryException(403, "That server is not configured for the test-bot registry.");

		await using var transaction = await database.Database.BeginTransactionAsync(token);
		await database.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);

		// Hold the evidence row so a newer join cannot supersede it between validation and saving.
		var joins = await database.Set<TestBotJoinEvidence>().FromSql($"""
			SELECT * FROM "TestBotJoinEvidence"
			WHERE "GuildId" = {guildId} AND "BotId" = {botId}
			FOR UPDATE
			""").AsNoTracking().ToListAsync(token);
		if (joins.SingleOrDefault() is not { } join || join.JoinedAt != joinedAt)
			throw new TestBotRegistryException(409, "This is no longer the latest join notice for that bot.");
		if (!TestBotJoinInteractions.CanAssign(administrator, allowSelfAssignment, actor,
			ulong.Parse(join.InstallerId, CultureInfo.InvariantCulture), owner))
			throw new TestBotRegistryException(403, "Only a server admin or the eligible installer can assign an owner here.");

		var bots = database.Set<TestBotRegistryEntry>();
		var entry = await bots.SingleOrDefaultAsync(row => row.GuildId == guildId && row.BotId == botId, token);
		if (entry is null)
		{
			if (await bots.AnyAsync(row => row.BotId == botId && allowedGuildIds.Contains(row.GuildId), token))
				throw new TestBotRegistryException(409, "This bot already has a registration in another server. Manage it there.");
			entry = new() { GuildId = guildId, BotId = botId, MaintainerIds = [] };
			database.Add(entry);
		}
		else if (entry.RetiredAt is not null || entry.MaintainerIds.Length is not 0)
			throw new TestBotRegistryException(409, "This bot is retired or already has an owner. Manage it in the registry.");

		// A join notice must not undo an intentional unassignment in the registry.
		if (await database.Set<TestBotRegistryAuditEntry>().AnyAsync(row => row.GuildId == guildId && row.BotId == botId
			&& row.Action == ClearMaintainersAction && row.OccurredAt >= joinedAt, token))
			throw new TestBotRegistryException(409, "The maintainers were cleared after this join. Manage the bot in the registry.");

		var now = DateTimeOffset.UtcNow;
		entry.MaintainerIds = [TestBotJoinDiscovery.FormatId(owner)];
		entry.UpdatedAt = now;
		database.Add(new TestBotRegistryAuditEntry
		{
			GuildId = guildId,
			BotId = botId,
			ActorId = TestBotJoinDiscovery.FormatId(actor),
			Action = "assign-owner",
			OccurredAt = now
		});

		try
		{
			await database.SaveChangesAsync(token);
			await this.RecordObservedAsync(guildId, [botId], token);
			await transaction.CommitAsync(token);
		}
		catch (DbUpdateConcurrencyException)
		{
			throw new TestBotRegistryException(409, "This bot changed during assignment. Check the registry before trying again.");
		}
		catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
		{
			throw new TestBotRegistryException(409, "This bot was registered while you were assigning an owner. Check the registry.");
		}
	}

	internal Task<string[]> ReadRegisteredBotIdsAsync(string[] botIds, string[] guildIds, CancellationToken token)
		=> database.Set<TestBotRegistryEntry>().AsNoTracking()
			.Where(entry => botIds.Contains(entry.BotId) && guildIds.Contains(entry.GuildId))
			.Select(entry => entry.BotId).Distinct().ToArrayAsync(token);

	internal async Task<int> ImportMissingAsync(string guildId, string[] allowedGuildIds, string[] botIds, string actorId,
		CancellationToken token)
	{
		if (botIds.Length is 0)
			return 0;

		var now = DateTimeOffset.UtcNow;
		await using var transaction = await database.Database.BeginTransactionAsync(token);
		// Serialize roster imports across replicas and servers. Manual registration still uses the per-server unique key.
		await database.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
		var added = await database.Database.ExecuteSqlAsync($"""
			WITH added AS (
				INSERT INTO "TestBotRegistry" ("GuildId", "BotId", "MaintainerIds", "UpdatedAt")
				SELECT {guildId}, candidate."BotId", ARRAY[]::text[], {now}
				FROM (SELECT DISTINCT unnest({botIds}) AS "BotId") AS candidate
				WHERE NOT EXISTS (
					SELECT 1 FROM "TestBotRegistry" AS registered
					WHERE registered."BotId" = candidate."BotId" AND registered."GuildId" = ANY({allowedGuildIds})
				)
				ORDER BY candidate."BotId"
				ON CONFLICT ("GuildId", "BotId") DO NOTHING
				RETURNING "GuildId", "BotId"
			), audited AS (
				INSERT INTO "TestBotRegistryAudit" ("Id", "GuildId", "BotId", "ActorId", "Action", "OccurredAt")
				SELECT gen_random_uuid(), "GuildId", "BotId", {actorId}, 'import', {now} FROM added
			)
			INSERT INTO "TestBotRegistryObservations" ("GuildId", "BotId", "LastSeenAt")
			SELECT "GuildId", "BotId", {now} FROM added
			""", token);
		await transaction.CommitAsync(token);
		return added;
	}

	public Task<int> RecordObservedAsync(string guildId, IReadOnlyCollection<string> seenBotIds, CancellationToken cancellationToken)
	{
		if (seenBotIds.Count is 0)
			return Task.FromResult(0);

		var ids = seenBotIds.Distinct(StringComparer.Ordinal).ToArray();
		var now = DateTimeOffset.UtcNow;
		return database.Database.ExecuteSqlAsync($"""
			INSERT INTO "TestBotRegistryObservations" ("GuildId", "BotId", "LastSeenAt")
			SELECT "GuildId", "BotId", {now} FROM "TestBotRegistry"
			WHERE "GuildId" = {guildId} AND "BotId" = ANY({ids}) AND "RetiredAt" IS NULL
			ON CONFLICT ("GuildId", "BotId") DO UPDATE SET "LastSeenAt" = EXCLUDED."LastSeenAt"
			WHERE "TestBotRegistryObservations"."LastSeenAt" < EXCLUDED."LastSeenAt"
			""", cancellationToken);
	}

	private static string ValidateSnowflake(string? value, string label)
	{
		value = value?.Trim();
		return value is not { Length: >= 1 and <= 20 } || value[0] is '0'
			|| value.Any(character => !char.IsAsciiDigit(character))
			|| !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var snowflake) || snowflake is 0
			? throw new TestBotRegistryException(400, $"{label} must be a non-zero Discord snowflake.")
			: value;
	}
}
