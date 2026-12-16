// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later. See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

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
		VerifyCustomOverwrites(guild, bot);
		VerifyDeletionCustody();
		VerifyChannelInventory();
		VerifyChannelCapacity();
		VerifyCategoryPlacement();
		Console.WriteLine("Passed: Testing app channel permission plans.");
	}

	private static void VerifyCategoryPlacement()
	{
		(ulong Id, int Position)[] snapshot = [(10, 4), (20, 7), (30, 8), (40, 9999), (50, 10000), (60, 12), (70, 2)];
		var managed = new HashSet<ulong> { 30, 70 };
		var plan = TestingAppChannelRoutes.PlanCategoryOrder(snapshot, 20, 40, 50, managed);
		Expect(plan is not null && plan.SequenceEqual(new (ulong, int)[] { (10, 4), (20, 7), (70, 8), (30, 9), (50, 10), (60, 11), (40, 12) }),
			"New app categories are placed after existing Tracker categories and the default position is the baseline; Internal goes last.");
		Expect(TestingAppChannelRoutes.PlanCategoryOrder(snapshot, 20, 20, 50, managed) is null
			&& TestingAppChannelRoutes.PlanCategoryOrder(snapshot, 20, 40, 90, managed) is null,
			"Overlapping or missing placement anchors fail closed.");
	}

	private static void VerifyChannelInventory()
	{
		static DiscordChannel Decode(string json) => Newtonsoft.Json.JsonConvert.DeserializeObject<DiscordChannel>(json)!;
		var category = Decode("""{"id":"100","type":4,"name":"category"}""");
		var regularChild = Decode("""{"id":"101","type":21,"name":"app","parent_id":"100","application_id":"200"}""");
		var protectedChild = Decode("""{"id":"1549864449371021403","type":21,"name":"tracking","parent_id":"100"}""");
		var unrelated = Decode("""{"id":"103","type":21,"name":"other","parent_id":"102"}""");
		var inventory = new GuildChannelInventory([category, regularChild, unrelated, protectedChild]);

		Expect(ReferenceEquals(inventory.FindById(category.Id), category) && inventory.FindById(999) is null && inventory.GetChildren(999).Count is 0,
			"The indexed snapshot finds channels by ID and handles missing categories.");
		Expect(inventory.GetChildren(category.Id).SequenceEqual([regularChild, protectedChild]) && inventory.GetChildren(102).SequenceEqual([unrelated]),
			"Children stay in Discord order and are isolated by parent.");
		Expect(TrackerAppChannelProtection.IsProtectedTarget(category, inventory.GetChildren(category.Id), 999),
			"The indexed children keep a protected channel visible to the cascade guard even when its app ID is missing.");
	}

	private static void VerifyChannelCapacity()
	{
		const ulong defaultCategory = 1;
		const ulong ownCategory = 2;
		var channels = new List<(ChannelType, ulong?)>();
		channels.AddRange(Enumerable.Repeat((ChannelType.Category, (ulong?)null), 50));
		channels.AddRange(Enumerable.Repeat((ChannelType.Application, (ulong?)defaultCategory), 49));
		channels.Add((ChannelType.Voice, defaultCategory));
		channels.AddRange(Enumerable.Repeat((ChannelType.Application, (ulong?)ownCategory), 10));
		channels.AddRange(Enumerable.Repeat((ChannelType.Text, (ulong?)null), 389));
		channels.Add((ChannelType.PublicThread, defaultCategory));
		var capacity = TestingAppChannelRoutes.MeasureCapacity(channels);
		Expect(capacity.ServerChannels is { Remaining: 1, Limit: 500 } && capacity.ServerCategories is { Remaining: 0, Limit: 50 },
			"Categories consume guild channel slots, and threads do not.");
		Expect(capacity.ChildSlots(defaultCategory) is { Remaining: 0, Limit: 50 }
			&& capacity.ChildSlots(ownCategory, selfService: true) is { Remaining: 0, Limit: 10 },
			"Other channel types count too, and the tracker-specific child limit stays separate.");
		Expect(TestingAppChannelRoutes.CreationCapacityError(capacity, false, 1, 3, false) is null
			&& TestingAppChannelRoutes.CreationCapacityError(capacity, true, 0, null, false) is not null,
			"A capped category count does not stop adding a channel to a different category.");
		Expect(TestingAppChannelRoutes.CreationCapacityError(capacity, false, 1, defaultCategory, false) is not null
			&& TestingAppChannelRoutes.CreationCapacityError(capacity, false, 1, ownCategory, true) is not null,
			"Each full destination is blocked independently.");
		channels.RemoveAt(0);
		channels.Add((ChannelType.Text, null));
		capacity = TestingAppChannelRoutes.MeasureCapacity(channels);
		Expect(capacity.ServerCategories.Remaining is 1 && TestingAppChannelRoutes.CreationCapacityError(capacity, true, 0, null, false) is null
			&& TestingAppChannelRoutes.CreationCapacityError(capacity, true, 1, null, false) is not null,
			"A category with an initial app channel requires two server slots.");
		channels.AddRange([(ChannelType.Text, null), (ChannelType.Text, null)]);
		capacity = TestingAppChannelRoutes.MeasureCapacity(channels);
		Expect(capacity.ServerChannels.Remaining is 0 && TestingAppChannelRoutes.CreationCapacityError(capacity, false, 1, 3, false) is not null,
			"Over-cap counts are clamped and all creation is blocked.");
		Console.WriteLine("Passed: Testing channel and category capacity accounts for all eligible guild channels and separate creation limits.");
	}

	private static void VerifyDeletionCustody()
	{
		const ulong guildId = 123456789012345678;
		const ulong channelId = 123456789012345679;
		const string appId = "123456789012345680";
		DiscordChannel Decode(int type, string app) => Newtonsoft.Json.JsonConvert.DeserializeObject<DiscordChannel>($$"""
			{"id":"{{channelId}}","guild_id":"{{guildId}}","type":{{type}},"name":"fixture","application_id":{{app}},"permission_overwrites":[]}
			""")!;
		var appChannel = Decode(21, $"\"{appId}\"");
		var unlinked = Decode(21, "null");
		var category = Decode(4, "null");
		var managed = new Dictionary<ulong, ManagedTestingChannel>();
		bool Check(DiscordChannel channel, bool cascade = false, ulong guild = guildId)
			=> TestingAppChannelRoutes.IsDeletionTargetInScope(guild, channel, managed, requireActivityManagement: cascade);
		Expect(Check(appChannel), "A manually created, app-linked channel does not require an Activity record for standalone deletion.");
		Expect(!Check(appChannel, cascade: true) && !Check(category), "Category deletion still requires records for both the category and its children.");
		Expect(!Check(unlinked) && !Check(appChannel, guild: guildId + 1), "Unlinked and wrong-guild targets are ineligible.");
		var record = new ManagedTestingChannel { GuildId = guildId.ToString(), ChannelId = channelId.ToString(), CreatorId = "123456789012345682", ApplicationId = appId };
		managed[channelId] = record;
		Expect(Check(appChannel) && Check(appChannel, cascade: true), "Activity-created channels remain eligible for either deletion path.");
		record.ApplicationId = "123456789012345681";
		Expect(!Check(appChannel) && !Check(appChannel, cascade: true), "A mismatching management record must not grant deletion.");
		record.ApplicationId = null;
		Expect(Check(category, cascade: true), "An Activity-managed category retains its existing deletion eligibility.");
		Console.WriteLine("Passed: standalone app channel deletion allows missing Activity records, not category cascades.");
	}

	private static void VerifyCustomOverwrites(ulong guild, ulong bot)
	{
		const ulong role = 4;
		const ulong oldGuest = 5;
		const ulong newGuest = 6;
		const ulong customMember = 7;
		const ulong deniedMember = 8;
		const Permissions view = Permissions.AccessChannels;
		var botOverwrite = new DiscordOverwriteBuilder(bot).Allow(Permissions.ManageMessages);
		var everyone = new DiscordOverwriteBuilder(guild, OverwriteType.Role).Deny(view | Permissions.SendMessages);
		var customRole = new DiscordOverwriteBuilder(role, OverwriteType.Role).Allow(view).Deny(Permissions.EmbedLinks);
		var custom = new DiscordOverwriteBuilder(customMember).Allow(view | Permissions.EmbedLinks);
		var denied = new DiscordOverwriteBuilder(deniedMember).Deny(view);
		var old = new DiscordOverwriteBuilder(oldGuest).Allow(view | Permissions.ReadMessageHistory);
		DiscordOverwriteBuilder[] current = [botOverwrite, everyone, customRole, custom, denied, old];
		bool Structural(ulong id) => id == bot;
		var updated = TestingChannelAccessOverwrites.PlanEdit(guild, true, true, [newGuest], current, Structural)!;
		foreach (var untouched in current.Where(overwrite => overwrite.Target != oldGuest))
		{
			var preserved = updated.Single(overwrite => overwrite.Target == untouched.Target);
			Expect(preserved.Type == untouched.Type && preserved.Allowed == untouched.Allowed && preserved.Denied == untouched.Denied,
				"An allowlist edit preserves role, app, and custom member overrides.");
		}
		Expect(!updated.Any(overwrite => overwrite.Target == oldGuest) && updated.Any(overwrite => overwrite.Target == newGuest && overwrite.Allowed == (view | Permissions.ReadMessageHistory)),
			"Only ordinary guest grants are replaced.");
		Expect(TestingChannelAccessOverwrites.PlanEdit(guild, true, false, [], current, Structural) is null,
			"A visibility toggle cannot ignore retained role or custom member View Channel rules.");
		Expect(TestingChannelAccessOverwrites.PlanEdit(guild, true, true, [deniedMember], current, Structural) is null,
			"Adding a guest cannot override a custom member deny.");
		Expect(TestingChannelAccessOverwrites.PlanEdit(guild, true, true, [customMember], current, Structural) is null,
			"A custom grant cannot be mistaken for a removable ordinary guest grant.");
		var opened = TestingChannelAccessOverwrites.PlanEdit(guild, true, false, [], [everyone, old, botOverwrite], Structural)!;
		Expect(opened.Single(overwrite => overwrite.Target == guild).Denied == Permissions.SendMessages && !opened.Any(overwrite => overwrite.Target == oldGuest),
			"When no advanced rules affect visibility, going public removes only the everyone View Channel deny and simple guest grants.");
	}

	internal static async Task VerifyCrossServerMaintainersAsync(TrackerDbContext db, CancellationToken token)
	{
		const string target = "995101";
		const string linked = "995102";
		const string unrelated = "995103";
		const string owner = "995104";
		var now = DateTimeOffset.UtcNow;
		db.AddRange(
			new BotRegistryEntry { GuildId = target, BotId = "995111", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995111", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995112", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995113", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995114", MaintainerIds = ["995105"], UpdatedAt = now },
			new BotRegistryEntry { GuildId = unrelated, BotId = "995115", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995116", MaintainerIds = [owner], RetiredAt = now, UpdatedAt = now },
			new BotRegistryEntry { GuildId = linked, BotId = "995117", MaintainerIds = [owner], UpdatedAt = now },
			new BotRegistryEntry { GuildId = target, BotId = "995117", MaintainerIds = [owner], RetiredAt = now, UpdatedAt = now });
		await db.SaveChangesAsync(token);

		List<ulong> verified = [];
		var apps = await TestingAppChannelRoutes.ListChannelMaintainerBotsAsync(db, owner, target, [target, linked], (botId, _) =>
		{
			verified.Add(botId);
			return Task.FromResult(botId == 995112);
		}, token);
		Expect(apps.ToHashSet().SetEquals([995111UL, 995112UL]), "Active local registrations and installed cross-server bots are manageable once each.");
		Expect(verified.ToHashSet().SetEquals([995112UL, 995113UL]), "Only active, owned, non-retired cross-server candidates require install verification.");
		Expect(!await db.Set<BotRegistryEntry>().AnyAsync(row => row.GuildId == target && row.BotId == "995112", token),
			"Authorizing a cross-server app channel does not create a duplicate registration.");
		Console.WriteLine("Passed: cross-server app channel management requires an active maintainer and verified installation.");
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
