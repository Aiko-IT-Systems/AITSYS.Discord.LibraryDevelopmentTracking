// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later. See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp.Entities;
using DisCatSharp.Enums;
using Microsoft.EntityFrameworkCore;

internal static class TestingAppChannelSmoke
{
	internal static void VerifyPermissions()
	{
		const ulong guild = 1;
		const ulong bot = 2;
		const ulong guest = 3;
		var botOverwrite = new DiscordOverwriteBuilder(bot).Allow(Permissions.SendMessages);
		var privatePlan = TestingAppChannelRoutes.BuildOverwrites(guild, true, [guest, guest, guild, bot], [botOverwrite]);
		Expect(privatePlan.Length is 3, "Private access deduplicates members and keeps the app overwrite.");
		Expect(privatePlan.Single(entry => entry.Target == guild) is { Type: OverwriteType.Role, Allowed: 0, Denied: Permissions.AccessChannels },
			"Private access explicitly denies View Channel for @everyone.");
		Expect(privatePlan.Single(entry => entry.Target == guest) is { Type: OverwriteType.Member, Denied: 0 } allowed
			&& allowed.Allowed == (Permissions.AccessChannels | Permissions.ReadMessageHistory),
			"Allowlisted humans only gain visibility and history, never management permissions.");
		Expect(privatePlan.Single(entry => entry.Target == bot).Allowed == Permissions.SendMessages, "Existing app permissions are preserved.");
		var publicPlan = TestingAppChannelRoutes.BuildOverwrites(guild, false, [guest], [botOverwrite]);
		Expect(publicPlan.Length is 1 && publicPlan[0].Target == bot, "Public access removes only the managed privacy overwrites.");
		Console.WriteLine("Passed: Testing app channel permission plans.");
	}

	internal static async Task VerifySyncStorageAsync(TrackerDbContext db, CancellationToken token)
	{
		const string guild = "994001";
		const string otherGuild = "994002";
		const string channel = "994003";
		const string app = "994004";
		var observed = new ObservedTestingChannel { GuildId = guild, ChannelId = channel, Name = "old" };
		DiscordChannel Decode(string parent, string name, int position) => Newtonsoft.Json.JsonConvert.DeserializeObject<DiscordChannel>($$"""
			{"id":"{{channel}}","type":21,"guild_id":"{{guild}}","parent_id":"{{parent}}","application_id":"{{app}}","name":"{{name}}","position":{{position}},
			"permission_overwrites":[{"id":"{{guild}}","type":0,"allow":"0","deny":"1024"}]}
			""")!;
		observed.Read(Decode("994005", "manual-app", 1));
		db.Add(observed);
		db.Add(new ObservedTestingChannel { GuildId = otherGuild, ChannelId = channel, Name = "unrelated" });
		await db.SaveChangesAsync(token);
		Expect(!await db.Set<ManagedTestingChannel>().AnyAsync(row => row.GuildId == guild && row.ChannelId == channel, token),
			"Observing a manually created app channel never gives the Activity deletion rights.");
		observed.Read(Decode("994006", "moved-app", 2));
		await db.SaveChangesAsync(token);
		db.ChangeTracker.Clear();
		var current = await db.Set<ObservedTestingChannel>().FindAsync([guild, channel], token);
		Expect(current is { Name: "moved-app", ParentId: "994006", ApplicationId: app, Position: 2 }
			&& current.OverwritesJson.Contains("1024", StringComparison.Ordinal), "Channel updates retain the app association and follow moves and overwrites.");
		db.Add(new ManagedTestingChannel { GuildId = guild, ChannelId = channel, CreatorId = "994007", ApplicationId = app });
		await db.SaveChangesAsync(token);
		await TestingChannelSync.ForgetAsync(db, guild, channel, token);
		await TestingChannelSync.ForgetAsync(db, guild, channel, token);
		Expect(!await db.Set<ManagedTestingChannel>().AnyAsync(row => row.GuildId == guild && row.ChannelId == channel, token)
			&& !await db.Set<ObservedTestingChannel>().AnyAsync(row => row.GuildId == guild && row.ChannelId == channel, token)
			&& await db.Set<ObservedTestingChannel>().AnyAsync(row => row.GuildId == otherGuild && row.ChannelId == channel, token),
			"Deletion removes only the exact server/channel mapping and is safe to replay.");
		Console.WriteLine("Passed: manual app channel observation, move, scoped deletion and preserved custody.");
	}


	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException(message);
	}
}
