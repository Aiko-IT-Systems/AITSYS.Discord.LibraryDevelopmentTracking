// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class RegistryMemberCacheSmoke
{
	internal static async Task VerifyAsync(DiscordClient client, Type routes, CancellationToken token)
	{
		const ulong selected = 123456789012345678;
		const ulong other = 123456789012345679;
		const ulong unconfigured = 123456789012345680;
		const ulong unavailable = 123456789012345681;
		const ulong bot = 123456789012345682;
		const ulong human = 123456789012345683;
		const ulong unknown = 123456789012345684;
		const ulong unrelated = 123456789012345685;
		var caches = (ConcurrentDictionary<ulong, DiscordGuild>)typeof(DiscordClient)
			.GetField("GuildsInternal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client)!;
		caches[selected] = MakeGuild(selected, false, MakeMember(bot, "test-bot", "Test bot", true),
			MakeMember(human, "maintainer", "Selected nickname", false), MakeMember(unrelated, "unrelated", "Unrelated member", false));
		caches[other] = MakeGuild(other, false, MakeMember(bot, "test-bot", "Other bot nickname", true),
			MakeMember(human, "maintainer", "Other nickname", false));
		caches[unconfigured] = MakeGuild(unconfigured, false, MakeMember(bot, "test-bot", "Unconfigured bot", true));
		caches[unavailable] = MakeGuild(unavailable, true, MakeMember(bot, "test-bot", "Unavailable bot", true));
		try
		{
			var reader = routes.GetMethod("ReadRegisteredPeople", BindingFlags.Static | BindingFlags.NonPublic)!;
			var rows = new BotRegistryRow[]
			{
				new(bot.ToString(), [human.ToString(), unknown.ToString()], null, null, DateTimeOffset.UtcNow, null, null, 1),
				new(unknown.ToString(), [], null, null, DateTimeOffset.UtcNow, null, null, 1)
			};
			var result = JsonSerializer.SerializeToElement(reader.Invoke(null, [client, new HashSet<ulong> { selected, other, unavailable }, selected, rows]));
			var people = result.GetProperty("People").EnumerateArray().ToDictionary(person => person.GetProperty("Id").GetString()!);
			var locations = result.GetProperty("BotGuilds");
			if (people.Count is not 2 || !people[bot.ToString()].GetProperty("IsBot").GetBoolean()
				|| people[human.ToString()].GetProperty("DisplayName").GetString() != "Selected nickname"
				|| people[human.ToString()].GetProperty("Username").GetString() != "maintainer"
				|| people[human.ToString()].GetProperty("AvatarHash").GetString() != "fixture-avatar"
				|| locations.EnumerateObject().Count() is not 1
				|| !locations.GetProperty(bot.ToString()).EnumerateArray().Select(value => value.GetString())
					.SequenceEqual([selected.ToString(), other.ToString()]))
				throw new InvalidOperationException("The registry must expose only linked people and confirmed, allowlisted cached bot locations.");

			var directory = routes.GetMethod("GetAvailableMembers", BindingFlags.Static | BindingFlags.NonPublic)!;
			var selectedMembers = (IReadOnlyDictionary<ulong, DiscordMember>)directory.Invoke(null, [client, selected])!;
			if (selectedMembers.Count is not 3 || directory.Invoke(null, [client, unavailable]) is not null
				|| directory.Invoke(null, [client, unknown]) is not null)
				throw new InvalidOperationException("The registry directory must use the selected cache only and omit unavailable guilds.");
			var suggestions = routes.GetMethod("ReadSuggestedBotLocations", BindingFlags.Static | BindingFlags.NonPublic)!;
			var suggested = (Dictionary<string, List<string>>)suggestions.Invoke(null,
				[client, new HashSet<ulong> { selected, other, unavailable }, selected, selectedMembers.Values.ToArray()])!;
			if (suggested.Count is not 1 || !suggested[bot.ToString()].SequenceEqual([selected.ToString(), other.ToString()]))
				throw new InvalidOperationException("The selected cache must suggest only known positive locations for bots.");
			var lookups = 0;
			var allowedGuilds = new HashSet<ulong> { selected, other, unavailable };
			Task<DiscordUser> FetchAsync(ulong id, CancellationToken _)
			{
				lookups++;
				if (id == unknown)
					return Task.FromResult<DiscordUser>(MakeMember(id, "restored-bot", "Unused nickname", true));
				throw new HttpRequestException("Simulated Discord lookup failure.");
			}

			await BotRegistryRoutes.WarmBotIdentityAsync(client, allowedGuilds, bot, NullLogger.Instance, token, FetchAsync);
			await BotRegistryRoutes.WarmBotIdentityAsync(client, allowedGuilds, unknown, NullLogger.Instance, token, FetchAsync);
			await BotRegistryRoutes.WarmBotIdentityAsync(client, allowedGuilds, unknown, NullLogger.Instance, token, FetchAsync);
			var resolved = JsonSerializer.SerializeToElement(reader.Invoke(null, [client, allowedGuilds, selected, rows]));
			if (lookups is not 1
				|| !resolved.GetProperty("People").EnumerateArray().Any(person => person.GetProperty("Id").GetString() == unknown.ToString()
					&& person.GetProperty("Username").GetString() == "restored-bot")
				|| resolved.GetProperty("BotGuilds").TryGetProperty(unknown.ToString(), out _))
				throw new InvalidOperationException("The restored bot should use one fallback lookup without claiming guild presence.");

			await BotRegistryRoutes.WarmBotIdentityAsync(client, allowedGuilds, 123456789012345686, NullLogger.Instance, token, FetchAsync);
			Console.WriteLine("Passed: cached identities, bot location precedence, and best-effort restore lookup on a cache miss.");
		}
		finally
		{
			caches.TryRemove(selected, out _);
			caches.TryRemove(other, out _);
			caches.TryRemove(unconfigured, out _);
			caches.TryRemove(unavailable, out _);
			client.UserCache.TryRemove(unknown, out _);
		}
	}

	internal static async Task VerifyListingsAsync(TrackerDbContext database, CancellationToken token)
	{
		const string local = "100000000000000011";
		const string remote = "100000000000000012";
		const string secondRemote = "100000000000000013";
		const string excluded = "100000000000000014";
		var now = DateTimeOffset.UtcNow;
		var entries = new BotRegistryEntry[]
		{
			new() { GuildId = local, BotId = "101", MaintainerIds = ["106"], UpdatedAt = now },
			new() { GuildId = remote, BotId = "101", MaintainerIds = ["106"], UpdatedAt = now },
			new() { GuildId = remote, BotId = "102", MaintainerIds = ["106"], UpdatedAt = now, RetiredAt = now },
			new() { GuildId = secondRemote, BotId = "102", MaintainerIds = ["106"], UpdatedAt = now },
			new() { GuildId = remote, BotId = "103", MaintainerIds = ["106"], UpdatedAt = now },
			new() { GuildId = excluded, BotId = "104", MaintainerIds = ["106"], UpdatedAt = now },
			new() { GuildId = remote, BotId = "105", MaintainerIds = ["106"], UpdatedAt = now, RetiredAt = now }
		};
		database.AddRange(entries);
		await database.SaveChangesAsync(token);
		var service = new BotRegistryService(database);
		var offline = await service.ListAsync(local, token);
		string[] presentBots = ["101", "102", "104", "105"];
		string[] configuredGuilds = [local, remote, secondRemote];
		var crossListed = await service.ListAsync(local, token, presentBots, configuredGuilds);
		var active = await service.ListActiveBotIdsAsync(local, presentBots, configuredGuilds, token);
		var noPresence = await service.ListActiveBotIdsAsync(local, [], configuredGuilds, token);
		if (!active.SetEquals(["101", "102"]) || !noPresence.SetEquals(["101"]))
			throw new InvalidOperationException("The App Channels inventory must include active local and installed cross-server registrations, but never unseen, retired, or unconfigured remote bots.");
		if (offline.Count is not 1 || offline[0].RegistrationGuildId != local
			|| crossListed.Count is not 3
			|| !crossListed.Any(row => row.BotId == "101" && row.RegistrationGuildId == local)
			|| !crossListed.Any(row => row.BotId == "102" && row.RegistrationGuildId == secondRemote && row.RetiredAt is null)
			|| !crossListed.Any(row => row.BotId == "105" && row.RegistrationGuildId == remote && row.RetiredAt is not null)
			|| await database.Set<BotRegistryEntry>().CountAsync(row => row.GuildId == local, token) is not 1)
			throw new InvalidOperationException("Cross-listed bots must be seen locally and retain one original registration.");
		database.RemoveRange(entries);
		await database.SaveChangesAsync(token);
		Console.WriteLine("Passed: local and cache-backed cross-server registry listings, source precedence, and no copied registrations.");
		await VerifyRestoreAsync(database, service, local, token);
	}

	private static async Task VerifyRestoreAsync(TrackerDbContext database, BotRegistryService service, string guildId, CancellationToken token)
	{
		const string botId = "201";
		const string actor = "202";
		var created = await service.MutateAsync(new(guildId, botId, ["203"], "Keep this purpose", null, null, "save"), actor, token);
		await service.RecordObservedAsync(guildId, [botId], token);
		var retired = await service.MutateAsync(new(guildId, botId, null, null, null, created.Revision, "retire"), actor, token);
		try
		{
			await service.MutateAsync(new(guildId, botId, null, null, null, created.Revision, "restore"), actor, token);
			throw new InvalidOperationException("Stale bot restore should be rejected.");
		}
		catch (BotRegistryException ex) when (ex.StatusCode is 409) { }

		var restored = await service.MutateAsync(new(guildId, botId, null, null, null, retired.Revision, "restore"), actor, token);
		if (retired.RetiredAt is null || restored.RetiredAt is not null || restored.Revision == retired.Revision
			|| !restored.MaintainerIds.SequenceEqual(["203"]) || restored.Purpose != "Keep this purpose" || restored.LastSeenAt is null
			|| !await database.Set<BotRegistryAuditEntry>().AnyAsync(row => row.GuildId == guildId && row.BotId == botId && row.Action == "restore", token))
			throw new InvalidOperationException("Restore should change only the bot status and retain the metadata, observation, and audit history.");
		Console.WriteLine("Passed: label-free registration, stale restore rejection, and audited restore with metadata intact.");
	}

	internal static async Task VerifyTestingGuestSearchAsync()
	{
		const ulong human = 123456789012345680;
		const ulong requester = 123456789012345681;
		const ulong bot = 123456789012345682;
		var guest = MakeMember(human, "alice", "Bee", false);
		var members = new[] { guest, MakeMember(requester, "alice2", "Bee requester", false), MakeMember(bot, "alice3", "Bee bot", true) }
			.ToDictionary(member => member.Id);
		if (TestingAppChannelRoutes.ReadGuestOptions(members, () => true, requester) is not [var eligible] || eligible.Id != guest.Id
			|| TestingAppChannelRoutes.ReadGuestOptions(members, () => false, requester) is not null)
			throw new InvalidOperationException("Preload returns eligible humans only, and skips a cold cache.");
		var connected = true;
		bool DisconnectDuringPreload() { var wasConnected = connected; connected = false; return wasConnected; }
		if (TestingAppChannelRoutes.ReadGuestOptions(members, DisconnectDuringPreload, requester) is not null)
			throw new InvalidOperationException("Preload discards a snapshot if the cache disconnects before it finishes.");
		var largeRoster = Enumerable.Range(1, 501).ToDictionary(id => (ulong)id, _ => guest);
		if (TestingAppChannelRoutes.ReadGuestOptions(largeRoster, () => true, requester) is not null)
			throw new InvalidOperationException("Large guilds use bounded search rather than sending the whole membership list.");
		Console.WriteLine("Passed: Testing preloads only complete, bounded member snapshots.");
		var restReads = 0;
		Task<DiscordMember?> Fetch(ulong id)
		{
			restReads++;
			return Task.FromResult(members.GetValueOrDefault(id));
		}
		Task<IReadOnlyList<DiscordMember>> Search()
		{
			restReads++;
			return Task.FromResult<IReadOnlyList<DiscordMember>>([.. members.Values]);
		}
		foreach (var query in new[] { "A", "be", human.ToString() })
			if (!(await TestingAppChannelRoutes.FindGuestMembersAsync(members, () => true, requester, query, Fetch, Search)).SequenceEqual([guest]))
				throw new InvalidOperationException("Warm guest search must match username, nickname or exact ID, excluding bots and the requester.");
		if ((await TestingAppChannelRoutes.FindGuestMembersAsync(members, () => true, requester, "missing", Fetch, Search)).Length is not 0
			|| restReads is not 0)
			throw new InvalidOperationException("A warm cache miss must not make a REST request.");
		foreach (var query in new[] { "b", human.ToString() })
			if (!(await TestingAppChannelRoutes.FindGuestMembersAsync(members, () => false, requester, query, Fetch, Search)).SequenceEqual([guest]))
				throw new InvalidOperationException("Cold guest search must use REST while filtering the same ineligible members.");
		var firstCheck = true;
		bool DisconnectDuringSearch() { var pending = firstCheck; firstCheck = false; return pending; }
		_ = await TestingAppChannelRoutes.FindGuestMembersAsync(members, DisconnectDuringSearch, requester, "b", Fetch, Search);
		if (restReads is not 3)
			throw new InvalidOperationException("The picker must fall back exactly once if the cache is cold or disconnects during search.");

		Console.WriteLine("Passed: Testing guest search uses warm guild members and falls back only when needed.");
	}

	private static DiscordGuild MakeGuild(ulong id, bool unavailable, params DiscordMember[] members)
	{
		var guild = (DiscordGuild)Activator.CreateInstance(typeof(DiscordGuild), nonPublic: true)!;
		typeof(DiscordGuild).GetProperty(nameof(DiscordGuild.Id))!.SetValue(guild, id);
		typeof(DiscordGuild).GetProperty(nameof(DiscordGuild.IsUnavailable))!.SetValue(guild, unavailable);
		var cache = (ConcurrentDictionary<ulong, DiscordMember>)typeof(DiscordGuild)
			.GetField("MembersInternal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(guild)!;
		foreach (var member in members)
			cache.TryAdd(member.Id, member);
		return guild;
	}

	private static DiscordMember MakeMember(ulong id, string username, string nickname, bool isBot)
	{
		var user = (DiscordUser)Activator.CreateInstance(typeof(DiscordUser), nonPublic: true)!;
		typeof(DiscordUser).GetProperty(nameof(DiscordUser.Id))!.SetValue(user, id);
		typeof(DiscordUser).GetProperty(nameof(DiscordUser.Username))!.SetValue(user, username);
		typeof(DiscordUser).GetProperty(nameof(DiscordUser.IsBot))!.SetValue(user, isBot);
		typeof(DiscordUser).GetProperty(nameof(DiscordUser.AvatarHash))!.SetValue(user, "fixture-avatar");
		var constructor = typeof(DiscordMember).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(DiscordUser)], null)!;
		var member = (DiscordMember)constructor.Invoke([user]);
		typeof(DiscordMember).GetProperty(nameof(DiscordMember.Nickname))!.SetValue(member, nickname);
		return member;
	}
}
