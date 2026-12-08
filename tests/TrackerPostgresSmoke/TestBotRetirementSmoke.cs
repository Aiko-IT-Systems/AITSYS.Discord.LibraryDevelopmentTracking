// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.Entities;
using DisCatSharp.Net.Serialization;

using Microsoft.EntityFrameworkCore;

internal static class TestBotRetirementSmoke
{
	internal static void VerifyPresence()
	{
		const string payload = """
			[
				{"id":"100","type":"discord","application":{"id":"101","bot":{"id":"102","bot":true}},"scopes":["bot"]},
				{"id":"110","type":"discord","application":{"id":"111"},"scopes":["applications.commands"]},
				{"id":"120","type":"discord","application":{"id":"121"},"scopes":["bot"]},
				{"id":"130","type":"twitch","application":{"id":"131"}}
			]
			""";
		var items = DiscordJson.DeserializeIEnumerableObject<List<DiscordIntegration>>(payload, null);
		const string channelsPayload = """
			[
				{"id":"200","guild_id":"10","type":0,"application_id":"101"},
				{"id":"201","guild_id":"10","type":0,"application_id":"102"},
				{"id":"202","guild_id":"11","type":0,"application_id":"101"},
				{"id":"203","guild_id":"10","type":4,"application_id":"101"},
				{"id":"204","type":3,"application_id":"101"},
				{"id":"205","guild_id":"10","type":0}
			]
			""";
		var channels = DiscordJson.DeserializeIEnumerableObject<List<DiscordChannel>>(channelsPayload, null);
		Expect(channels.Where(channel => BotRemoval.IsAppChannel(channel, 10, 101))
			.Select(channel => channel.Id).SequenceEqual([200UL]),
			"channel cleanup matches the exact app in the selected guild and excludes categories and DMs");
		var verified = new BotRemoval.VerifiedChannel(channels[0].Id, channels[0].Type);
		const string afterKickPayload = """
			[
				{"id":"200","guild_id":"10","type":0,"application_id":null},
				{"id":"200","guild_id":"10","type":0,"application_id":"102"},
				{"id":"200","guild_id":"11","type":0,"application_id":null},
				{"id":"200","guild_id":"10","type":4,"application_id":null},
				{"id":"206","guild_id":"10","type":0,"application_id":null}
			]
			""";
		var afterKick = DiscordJson.DeserializeIEnumerableObject<List<DiscordChannel>>(afterKickPayload, null);
		Expect(!BotRemoval.IsAppChannel(afterKick[0], 10, 101)
			&& BotRemoval.IsVerifiedChannelAfterKick(afterKick[0], verified, 10, 101)
			&& afterKick.Skip(1).All(channel => !BotRemoval.IsVerifiedChannelAfterKick(channel, verified, 10, 101)),
			"only a pre-verified channel may be cleaned after Discord clears the app ID, never a relinked or different channel");
		const string protectedPayload = """
			[
				{"id":"1549864449371021403","guild_id":"10","type":21,"application_id":"101"},
				{"id":"1556051284597936179","guild_id":"10","type":21,"application_id":null}
			]
			""";
		var protectedChannels = DiscordJson.DeserializeIEnumerableObject<List<DiscordChannel>>(protectedPayload, null);
		Expect(!BotRemoval.IsAppChannel(protectedChannels[0], 10, 101)
			&& !BotRemoval.IsVerifiedChannelAfterKick(protectedChannels[1], new(protectedChannels[1].Id, protectedChannels[1].Type), 10, 101)
			&& !BotRemoval.IsAppChannel(channels[0], 10, 101, trackerId: 101)
			&& !BotRemoval.IsVerifiedChannelAfterKick(afterKick[0], verified, 10, 101, trackerId: 101),
			"bot removal cleanup must never delete fixed tracker channels or channels associated with the tracker app");
		var integrationSnapshot = GuildAppIntegrations.Summarize(items);
		Expect(integrationSnapshot.FindRemovalTarget(102, 999) == 100
			&& integrationSnapshot.FindRemovalTarget(111, 999) == 110 && integrationSnapshot.FindRemovalTarget(131, 999) is null
			&& integrationSnapshot.FindRemovalTarget(101, 102) is null,
			"registry exposes only matching Discord integrations and protects the tracker");
		Expect(BotRegistryRoutes.MatchRemovableIntegration(items, 102, 100, 999)?.Id == 100
			&& BotRegistryRoutes.MatchRemovableIntegration(items, 111, 110, 999)?.Id == 110
			&& BotRegistryRoutes.MatchRemovableIntegration(items, 102, 110, 999) is null
			&& BotRegistryRoutes.MatchRemovableIntegration(items, 101, 100, 102) is null
			&& BotRegistryRoutes.MatchRemovableIntegration(items, 131, 130, 999) is null
			&& BotRegistryRoutes.MatchRemovableIntegration([items[0], items[0]], 102, 100, 999) is null,
			"direct removal requires an exact, unambiguous integration and never targets the tracker");
		Expect(BotRetirement.IsUnknownMember("""{"code":10007}""")
			&& !BotRetirement.IsUnknownMember("""{"code":10004}""")
			&& !BotRetirement.IsUnknownMember("Not Found"), "only an explicit Unknown Member proves member absence");
		Expect(BotRetirement.ReadIntegrationPresence(items, 102) is true
			&& BotRetirement.ReadIntegrationPresence(items, 111) is true,
			"legacy distinct bot IDs and commands-only Discord app IDs count as presence");
		Expect(BotRetirement.ReadIntegrationPresence([items[0], items[1], items[3]], 131) is false,
			"unrelated third-party integrations don't count as bot presence");
		Expect(BotRetirement.ReadIntegrationPresence(items, 999) is null
			&& BotRetirement.ReadIntegrationPresence([.. Enumerable.Repeat(items[1], 50)], 999) is null,
			"an ambiguous legacy bot ID or capped list cannot prove absence");
	}

	internal static async Task VerifyAsync(TrackerDbContext database, CancellationToken token)
	{
		const ulong botId = 987655;
		const string bot = "987655";
		const string actor = "998113";
		HashSet<ulong> guilds = [987651, 987652];
		database.AddRange(new[] { "987651", "987652", "987653" }.Select(guildId => new BotRegistryEntry
		{
			GuildId = guildId,
			BotId = bot,
			MaintainerIds = ["987657"],
			Purpose = "Preserve me",
			UpdatedAt = DateTimeOffset.UtcNow
		}));
		await database.SaveChangesAsync(token);

		foreach (bool? secondGuild in new bool?[] { true, null })
		{
			Expect(!await BotRetirement.ReconcileAsync(database, guilds, botId, actor,
				(guild, _) => Task.FromResult(guild is 987651 ? false : secondGuild), token),
				"presence or unknown in the second guild prevents retirement");
			Expect(await database.Set<BotRegistryEntry>().CountAsync(row => row.BotId == bot && row.RetiredAt == null, token) is 3,
				"no registrations retire while presence is possible");
		}

		Expect(await BotRetirement.ReconcileAsync(database, guilds, botId, actor,
			(_, _) => Task.FromResult<bool?>(false), token), "absence in both configured guilds retires their registrations");
		Expect(await BotRetirement.ReconcileAsync(database, guilds, botId, actor,
			(_, _) => Task.FromResult<bool?>(false), token), "duplicate removal events are idempotent");
		var rows = await database.Set<BotRegistryEntry>().AsNoTracking().Where(row => row.BotId == bot).ToListAsync(token);
		Expect(rows.Count(row => row.RetiredAt is not null) is 2 && rows.Single(row => row.GuildId == "987653").RetiredAt is null
			&& rows.All(row => row.MaintainerIds.SequenceEqual(["987657"]) && row.Purpose == "Preserve me"),
			"retirement is limited to configured guilds and preserves registry metadata");
		Expect(await database.Set<BotRegistryAuditEntry>().CountAsync(row => row.BotId == bot
			&& row.Action == "auto-retire" && row.ActorId == actor, token) is 2, "record one audit entry for each retired row");
		Console.WriteLine("Passed: last-install retirement, uncertain presence, configured guild boundaries, and retained metadata.");
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException(message);
	}
}
