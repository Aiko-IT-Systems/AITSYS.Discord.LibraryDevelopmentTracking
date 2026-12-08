// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

internal sealed class ManagedTestingChannel
{
	public required string GuildId { get; set; }
	public required string ChannelId { get; set; }
	public required string CreatorId { get; set; }
	public string? ApplicationId { get; set; }

	internal static void Configure(ModelBuilder modelBuilder)
	{
		var channels = modelBuilder.Entity<ManagedTestingChannel>();
		channels.ToTable("ManagedTestingChannels");
		channels.HasKey(row => new { row.GuildId, row.ChannelId });
		channels.Property(row => row.GuildId).HasMaxLength(20);
		channels.Property(row => row.ChannelId).HasMaxLength(20);
		channels.Property(row => row.CreatorId).HasMaxLength(20);
		channels.Property(row => row.ApplicationId).HasMaxLength(20);
	}
}
