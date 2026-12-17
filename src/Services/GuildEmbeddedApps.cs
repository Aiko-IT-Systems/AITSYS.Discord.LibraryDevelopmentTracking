// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;

using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.Extensions.Caching.Memory;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed class GuildEmbeddedApps(IMemoryCache cache)
{
	private readonly ConcurrentDictionary<ulong, SemaphoreSlim> _refreshLocks = new();

	internal sealed record Snapshot(Dictionary<ulong, string> ByApplication, Dictionary<ulong, string> ByBot);

	internal async Task<Snapshot?> ReadAsync(DiscordGuild guild, CancellationToken token)
	{
		var key = ("guild-embedded-apps", guild.Id);
		if (cache.TryGetValue(key, out Snapshot? result))
			return result;
		var gate = this._refreshLocks.GetOrAdd(guild.Id, _ => new(1, 1));
		await gate.WaitAsync(token);
		try
		{
			if (cache.TryGetValue(key, out result))
				return result;

			using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
			deadline.CancelAfter(TimeSpan.FromSeconds(3));
			try
			{
				result = Summarize(await guild.GetEmbeddedApplicationsAsync(cancellationToken: deadline.Token));
				return cache.Set(key, result, TimeSpan.FromSeconds(30));
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or Newtonsoft.Json.JsonException
				|| (ex is OperationCanceledException && !token.IsCancellationRequested))
			{
				return cache.Set<Snapshot?>(key, null, TimeSpan.FromSeconds(15));
			}
		}
		finally
		{
			gate.Release();
		}
	}

	internal static Snapshot Summarize(IReadOnlyList<DiscordGuildEmbeddedApplication> items)
	{
		var candidates = items.Select(item => (AppId: item.Application.Id, BotId: item.Application.Bot?.Id, Status: item.Status.Supported
			? "enabled" : item.Status.Reason switch
			{
				GuildEmbeddedApplicationUnsupportedReason.RequiresBot => "requires-bot",
				GuildEmbeddedApplicationUnsupportedReason.SurfaceNotSupported => "surface-not-supported",
				_ => null
			})).ToArray();

		// Treat missing or ambiguous entries as unknown. Application and bot identities are distinct.
		return new(candidates.Where(row => row.AppId is not 0).GroupBy(row => row.AppId)
				.Where(group => group.Count() is 1 && group.First().Status is not null)
				.ToDictionary(group => group.Key, group => group.First().Status!),
			candidates.Where(row => row.BotId is not null and not 0).GroupBy(row => row.BotId!.Value)
				.Where(group => group.Count() is 1 && group.First().Status is not null)
				.ToDictionary(group => group.Key, group => group.First().Status!));
	}
}
