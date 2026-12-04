// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;
using DisCatSharp.Entities;

internal static class RegistryMemberCacheSmoke
{
	internal static void Verify(DiscordClient client, Type routes)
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
			var rows = new TestBotRegistryRow[]
			{
				new(bot.ToString(), "Registry label", [human.ToString(), unknown.ToString()], null, null, DateTimeOffset.UtcNow, null, null, 1),
				new(unknown.ToString(), "Missing bot", [], null, null, DateTimeOffset.UtcNow, null, null, 1)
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
			Console.WriteLine("Passed: cached identities and guild nicknames, positive registered and suggested bot locations, and unavailable cache handling.");
		}
		finally
		{
			caches.TryRemove(selected, out _);
			caches.TryRemove(other, out _);
			caches.TryRemove(unconfigured, out _);
			caches.TryRemove(unavailable, out _);
		}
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
