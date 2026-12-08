// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Data;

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
