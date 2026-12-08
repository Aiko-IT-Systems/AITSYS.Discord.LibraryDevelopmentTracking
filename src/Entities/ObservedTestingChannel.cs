// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp.Entities;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

internal sealed class ObservedTestingChannel
{
	public required string GuildId { get; set; }
	public required string ChannelId { get; set; }
	public string? ApplicationId { get; set; }
	public string? ParentId { get; set; }
	public required string Name { get; set; }
	public int Position { get; set; }
	public int Type { get; set; }
	public string OverwritesJson { get; set; } = "[]";

	internal static void Configure(ModelBuilder builder)
	{
		var channels = builder.Entity<ObservedTestingChannel>();
		channels.ToTable("ObservedTestingChannels");
		channels.HasKey(row => new { row.GuildId, row.ChannelId });
		channels.HasIndex(row => new { row.GuildId, row.ApplicationId });
		channels.Property(row => row.GuildId).HasMaxLength(20);
		channels.Property(row => row.ChannelId).HasMaxLength(20);
		channels.Property(row => row.ApplicationId).HasMaxLength(20);
		channels.Property(row => row.ParentId).HasMaxLength(20);
		channels.Property(row => row.Name).HasMaxLength(100);
		channels.Property(row => row.OverwritesJson).HasColumnType("jsonb");
	}

	internal void Read(DiscordChannel channel)
	{
		this.ApplicationId = channel.ApplicationId is { } app ? DiscordSnowflake.Format(app) : null;
		this.ParentId = channel.ParentId is { } parent ? DiscordSnowflake.Format(parent) : null;
		this.Name = channel.Name;
		this.Type = (int)channel.Type;
		this.Position = channel.Position;
		this.OverwritesJson = JsonSerializer.Serialize(channel.PermissionOverwrites.OrderBy(x => x.Id).ThenBy(x => x.Type)
			.Select(x => new { id = DiscordSnowflake.Format(x.Id), type = (int)x.Type, allow = DiscordSnowflake.Format((ulong)x.Allowed), deny = DiscordSnowflake.Format((ulong)x.Denied) }));
	}
}
