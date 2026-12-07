// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later. See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Text.Json;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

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
		this.ApplicationId = channel.ApplicationId is { } app ? GuildRoleSettings.Format(app) : null;
		this.ParentId = channel.ParentId is { } parent ? GuildRoleSettings.Format(parent) : null;
		this.Name = channel.Name;
		this.Type = (int)channel.Type;
		this.Position = channel.Position;
		this.OverwritesJson = JsonSerializer.Serialize(channel.PermissionOverwrites.OrderBy(x => x.Id).ThenBy(x => x.Type)
			.Select(x => new { id = GuildRoleSettings.Format(x.Id), type = (int)x.Type, allow = GuildRoleSettings.Format((ulong)x.Allowed), deny = GuildRoleSettings.Format((ulong)x.Denied) }));
	}
}

internal static class TestingChannelSync
{
	private static readonly ConcurrentDictionary<ulong, SemaphoreSlim> s_guildGates = new();

	internal static SemaphoreSlim Gate(ulong guild) => s_guildGates.GetOrAdd(guild, _ => new(1, 1));

	internal static async Task OnChannelAsync(DiscordClient discord, IServiceScopeFactory? factory, IReadOnlySet<ulong> configured,
		DiscordGuild? guild, DiscordChannel? channel, bool deleted, CancellationToken token)
	{
		if (factory is null || guild is null || channel is null || !configured.Contains(guild.Id)
			|| channel.Id is 0 || channel.Type is not (ChannelType.Application or ChannelType.Category))
			return;

		var gate = Gate(guild.Id);
		await gate.WaitAsync(token);
		try
		{
			await using var scope = factory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var server = GuildRoleSettings.Format(guild.Id);
			var id = GuildRoleSettings.Format(channel.Id);
			if (deleted)
			{
				await ForgetAsync(db, server, id, token);
				return;
			}

			// A gateway update is a signal to read the current channel. A delayed event
			// cannot move it back to an old parent or repopulate a deleted channel.
			var current = await discord.GetChannelAsync(channel.Id, fetch: true, cancellationToken: token);
			if (current.GuildId != guild.Id)
				return;
			var observed = await db.Set<ObservedTestingChannel>().FindAsync([server, id], token);
			var knownCategory = current.Type == ChannelType.Category && (observed is not null
				|| await db.Set<ManagedTestingChannel>().AnyAsync(row => row.GuildId == server && row.ChannelId == id, token)
				|| await db.Set<ObservedTestingChannel>().AnyAsync(row => row.GuildId == server && row.ParentId == id, token));
			if (current.Type != ChannelType.Application && !knownCategory)
				return;

			Observe(db, observed, server, current);
			if (current.Type == ChannelType.Application && current.Parent is { Type: ChannelType.Category } parent && parent.GuildId == guild.Id)
			{
				var parentId = GuildRoleSettings.Format(parent.Id);
				var existing = await db.Set<ObservedTestingChannel>().FindAsync([server, parentId], token);
				if (existing is null)
					Observe(db, null, server, parent);
			}
			await db.SaveChangesAsync(token);
		}
		catch (NotFoundException)
		{
			// It disappeared before the refresh. The deletion event or next full sync handles it.
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or DbUpdateException)
		{
			discord.Logger.LogWarning(ex, "Could not sync channel {ChannelId} in server {GuildId}.", channel.Id, guild.Id);
		}
		finally
		{
			gate.Release();
		}
	}

	internal static async Task OnGuildAvailableAsync(IServiceScopeFactory? factory, IReadOnlySet<ulong> configured, DiscordGuild guild,
		ILogger logger, CancellationToken token)
	{
		if (factory is null || !configured.Contains(guild.Id) || guild.IsUnavailable)
			return;
		try
		{
			await using var scope = factory.CreateAsyncScope();
			await RefreshAsync(scope.ServiceProvider.GetRequiredService<TrackerDbContext>(), guild, token);
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or DbUpdateException)
		{
			logger.LogWarning(ex, "Could not refresh app channels in server {GuildId}.", guild.Id);
		}
	}

	internal static async Task<IReadOnlyList<DiscordChannel>> RefreshAsync(TrackerDbContext db, DiscordGuild guild, CancellationToken token)
	{
		var gate = Gate(guild.Id);
		await gate.WaitAsync(token);
		try
		{
			var listed = await guild.GetChannelsAsync(token);
			var existing = listed.Where(channel => channel.GuildId == guild.Id && channel.Id is not 0).ToArray();
			var server = GuildRoleSettings.Format(guild.Id);
			var observed = await db.Set<ObservedTestingChannel>().Where(row => row.GuildId == server).ToDictionaryAsync(row => row.ChannelId, token);
			var managed = await db.Set<ManagedTestingChannel>().Where(row => row.GuildId == server).ToArrayAsync(token);
			var applicationParents = existing.Where(channel => channel.Type == ChannelType.Application && channel.ParentId.HasValue)
				.Select(channel => GuildRoleSettings.Format(channel.ParentId!.Value)).ToHashSet(StringComparer.Ordinal);
			var managedCategories = managed.Where(row => row.ApplicationId is null).Select(row => row.ChannelId).ToHashSet(StringComparer.Ordinal);
			foreach (var channel in existing.Where(channel => channel.Type == ChannelType.Application
				|| channel.Type == ChannelType.Category && (applicationParents.Contains(GuildRoleSettings.Format(channel.Id)) || managedCategories.Contains(GuildRoleSettings.Format(channel.Id)))))
				Observe(db, observed.GetValueOrDefault(GuildRoleSettings.Format(channel.Id)), server, channel);

			// An incomplete listing must never erase the database. Only an administrator
			// can use a nonempty, successful guild listing as proof of absence.
			if (existing.Length > 0 && guild.CurrentMember is { } self
				&& (self.Id == guild.OwnerId || self.Roles.Any(role => (role.Permissions & Permissions.Administrator) != 0)))
			{
				var present = existing.Select(channel => GuildRoleSettings.Format(channel.Id)).ToHashSet(StringComparer.Ordinal);
				db.RemoveRange(observed.Values.Where(row => !present.Contains(row.ChannelId)));
				db.RemoveRange(managed.Where(row => !present.Contains(row.ChannelId)));
			}
			await db.SaveChangesAsync(token);
			return existing;
		}
		finally
		{
			gate.Release();
		}
	}

	internal static async Task ForgetAsync(TrackerDbContext db, string guild, string channel, CancellationToken token)
	{
		var observed = await db.Set<ObservedTestingChannel>().FindAsync([guild, channel], token);
		var managed = await db.Set<ManagedTestingChannel>().FindAsync([guild, channel], token);
		if (observed is not null)
			db.Remove(observed);
		if (managed is not null)
			db.Remove(managed);
		if (observed is not null || managed is not null)
			await db.SaveChangesAsync(token);
	}

	private static void Observe(TrackerDbContext db, ObservedTestingChannel? row, string server, DiscordChannel channel)
	{
		if (row is null)
		{
			row = new() { GuildId = server, ChannelId = GuildRoleSettings.Format(channel.Id), Name = channel.Name };
			db.Add(row);
		}
		row.Read(channel);
	}
}
