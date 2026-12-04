// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Reflection;

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp.Entities;

using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json;

internal static class BotJoinDiscoverySmoke
{
	internal static async Task VerifyAsync(TrackerDbContext database, DbContextOptions<TrackerDbContext> options, CancellationToken token)
	{
		var discovery = typeof(TrackerDbContext).Assembly.GetType("AITSYS.Discord.LibraryDevelopmentTracking.Tracker.TestBotJoinDiscovery", true)!;
		var read = discovery.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)!;
		var store = discovery.GetMethod("StoreAsync", BindingFlags.Static | BindingFlags.NonPublic)!;

		TestBotJoinEvidence? Parse(int type, bool bot, string actor)
		{
			var payload = $$"""
				{
					"id": "1446400000000000000", "type": {{type}},
					"author": { "id": "402", "username": "bot", "bot": {{(bot ? "true" : "false")}} },
					"actor": {{actor}}
				}
				""";
			var message = JsonConvert.DeserializeObject<DiscordMessage>(payload)!;
			return (TestBotJoinEvidence?)read.Invoke(null, [401UL, message]);
		}

		const string installer = """{"id":"404","username":"installer","bot":false}""";
		var join = Parse(7, true, installer);
		Expect(join is { GuildId: "401", BotId: "402", InstallerId: "404" }, "Discord's author is the bot and actor is the installer");
		Expect(Parse(0, true, installer) is null && Parse(7, false, installer) is null && Parse(7, true, "null") is null
			&& Parse(7, true, """{"id":"404","username":"other bot","bot":true}""") is null,
			"ordinary messages, human joins, missing actors, and bot actors are ignored");

		Task<int> Write(params TestBotJoinEvidence[] values) => (Task<int>)store.Invoke(null, [database, "401", values, token])!;
		var older = new TestBotJoinEvidence { GuildId = "401", BotId = "402", InstallerId = "405", JoinedAt = join!.JoinedAt.AddMinutes(-1) };
		var unregistered = new TestBotJoinEvidence { GuildId = "401", BotId = "407", InstallerId = "409", JoinedAt = join.JoinedAt };
		var otherGuild = new TestBotJoinEvidence { GuildId = "499", BotId = "411", InstallerId = "404", JoinedAt = join.JoinedAt };
		Expect(await Write(older, join, unregistered, otherGuild) == 2, "one latest hint per bot and guild");
		Expect(await Write(join, older) == 0, "replays and older history do not overwrite new data");
		var evidence = await database.Set<TestBotJoinEvidence>().AsNoTracking().Where(row => row.GuildId == "401").ToArrayAsync(token);
		Expect(evidence.Length == 2 && evidence.Any(row => row.BotId == "402" && row.InstallerId == "404")
			&& !await database.Set<TestBotJoinEvidence>().AnyAsync(row => row.GuildId == "499", token), "only targeted evidence is persisted");
		var registrations = await database.Set<TestBotRegistryEntry>().AsNoTracking().Where(row => row.GuildId == "401").ToArrayAsync(token);
		Expect(registrations is [{ BotId: "402", RetiredAt: not null, MaintainerIds: ["403"] }], "existing registry state and manual assignments are untouched");
		Console.WriteLine("Passed: join actor extraction, durable installer evidence, replay safety, and no registry mutations.");

		var registry = new TestBotRegistryService(database);
		var registryType = typeof(TestBotRegistryService);
		var readExisting = registryType.GetMethod("ReadRegisteredBotIdsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
		var bulkImport = registryType.GetMethod("ImportMissingAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
		var allowed = new[] { "401", "498" };
		var candidateIds = new[] { "402", "407", "408" };
		var existing = await (Task<string[]>)readExisting.Invoke(registry, [candidateIds, allowed, token])!;
		Expect(existing.SequenceEqual(["402"]), "roster preview excludes existing registrations, even retired ones");
		Task<int> Import(string guildId) => (Task<int>)bulkImport.Invoke(registry, [guildId, allowed, candidateIds, "404", token])!;

		Expect(await Import("401") == 2, "one bulk import adds all missing bots");
		Expect(await Import("401") == 0 && await Import("498") == 0, "bulk import is idempotent and skips known bots across configured servers");
		var imported = await database.Set<TestBotRegistryEntry>().Include(row => row.Observation).AsNoTracking()
			.Where(row => row.GuildId == "401" && row.BotId != "402").OrderBy(row => row.BotId).ToArrayAsync(token);
		Expect(imported is [{ BotId: "407" }, { BotId: "408" }]
			&& imported.All(row => row.MaintainerIds.Length is 0 && row.Observation is not null), "new records are observed and have no inferred maintainers");
		var audited = await database.Set<TestBotRegistryAuditEntry>().AsNoTracking()
			.Where(row => row.GuildId == "401" && row.Action == "import").OrderBy(row => row.BotId).ToArrayAsync(token);
		Expect(audited.Select(row => row.BotId).SequenceEqual(["407", "408"]) && audited.All(row => row.ActorId == "404"),
			"only inserted accounts receive an import audit entry with the confirming admin");
		var updated = await registry.MutateAsync(new("401", "407", [], "Keep unassigned", null, imported[0].Revision, "save"), "404", token);
		Expect(updated.Purpose == "Keep unassigned" && updated.MaintainerIds.Length is 0, "an imported bot can be edited without assigning an owner");
		Console.WriteLine("Passed: bulk import preview, replay safety, cross-server protection, audit and blank maintainers.");
		await VerifyOwnerAssignmentAsync(join, Write, options, token);
		await VerifyAutoRestoreAsync(options, token);
	}

	private static async Task VerifyOwnerAssignmentAsync(TestBotJoinEvidence join, Func<TestBotJoinEvidence[], Task<int>> write,
		DbContextOptions<TrackerDbContext> options, CancellationToken token)
	{
		var handlers = typeof(TrackerDbContext).Assembly.GetType("AITSYS.Discord.LibraryDevelopmentTracking.Tracker.TestBotJoinInteractions", true)!;
		var build = handlers.GetMethod("BuildAnnouncement", BindingFlags.Static | BindingFlags.NonPublic)!;
		var notice = (DiscordMessageBuilder)build.Invoke(null, [join, 1446400000000000000UL, 555UL, false, false])!;
		var components = (IEnumerable<DiscordComponent>)typeof(DiscordMessageBuilder).GetProperty("Components",
			BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(notice)!;
		var card = (DiscordContainerComponent)components.Single();
		var text = card.Components.OfType<DiscordTextDisplayComponent>().Single().Content;
		var actions = card.Components.OfType<DiscordActionRowComponent>().Single().Components.OfType<DiscordButtonComponent>().ToArray();
		Expect(text.Contains("Bot: <@402>") && text.Contains("Added by: <@404>")
			&& text.Contains("/401/555/1446400000000000000") && notice.EnforceNonce
			&& actions is [
				{ Label: "Assign myself as owner", Style: DisCatSharp.Enums.ButtonStyle.Primary, CustomId: "test-bot-owner-self:402:1446400000000000000" },
				{ Label: "Assign different owner", Style: DisCatSharp.Enums.ButtonStyle.Secondary, CustomId: "test-bot-owner-other:402:1446400000000000000" }
			], "the Discord card binds both actions to the original join and shows separate installer info");

		var assign = typeof(TestBotRegistryService).GetMethod("AssignJoinOwnerAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
		var allowed = new[] { "401", "498" };
		async Task<int> Assign(string guild, string bot, DateTimeOffset when, ulong actor, ulong owner, bool admin = false, bool self = true)
		{
			await using var context = new TrackerDbContext(options);
			try
			{
				await (Task)assign.Invoke(new TestBotRegistryService(context), [guild, bot, when, actor, owner, admin, self, allowed, token])!;
				return 200;
			}
			catch (TestBotRegistryException ex)
			{
				return ex.StatusCode;
			}
		}

		await write([
			new() { GuildId = "401", BotId = "410", InstallerId = "404", JoinedAt = join.JoinedAt },
			new() { GuildId = "401", BotId = "412", InstallerId = "404", JoinedAt = join.JoinedAt },
			new() { GuildId = "401", BotId = "413", InstallerId = "404", JoinedAt = join.JoinedAt.AddSeconds(1) }
		]);
		Expect(await Assign("499", "410", join.JoinedAt, 404, 404, admin: true) == 403
			&& await Assign("401", "410", join.JoinedAt, 405, 405) == 403
			&& await Assign("401", "410", join.JoinedAt, 404, 405) == 403
			&& await Assign("401", "410", join.JoinedAt, 404, 404, self: false) == 403,
			"other users, assigning someone else, and self-assignment in the primary guild are denied");
		Expect(await Assign("401", "402", join.JoinedAt, 404, 404, admin: true) == 409
			&& await Assign("401", "413", join.JoinedAt, 404, 404, admin: true) == 409,
			"retired bots and stale join notices are rejected");
		Expect(await Assign("401", "410", join.JoinedAt, 404, 404) == 200
			&& await Assign("401", "410", join.JoinedAt, 405, 405, admin: true) == 409,
			"an eligible installer can claim a new bot without risking overwrite");
		var racing = await Task.WhenAll(Assign("401", "412", join.JoinedAt, 404, 404),
			Assign("401", "412", join.JoinedAt, 405, 405, admin: true));
		Expect(racing.Order().SequenceEqual([200, 409]), "exactly one concurrent assignment wins");
		Expect(await Assign("401", "407", join.JoinedAt, 405, 409, admin: true, self: false) == 200,
			"an admin can choose a different owner for a previously imported bot");

		await using var verify = new TrackerDbContext(options);
		var assigned = await verify.Set<TestBotRegistryEntry>().Include(row => row.Observation).AsNoTracking()
			.SingleAsync(row => row.GuildId == "401" && row.BotId == "407", token);
		var audit = await verify.Set<TestBotRegistryAuditEntry>().AsNoTracking()
			.Where(row => row.GuildId == "401" && row.Action == "assign-owner").ToArrayAsync(token);
		Expect(assigned.Purpose == "Keep unassigned" && assigned.MaintainerIds.SequenceEqual(["409"])
			&& assigned.Observation is not null && audit.Length == 3 && audit.Any(row => row.BotId == "407" && row.ActorId == "405"),
			"existing metadata survives and only successful assignments are audited");
		var registry = new TestBotRegistryService(verify);
		var cleared = await registry.MutateAsync(new("401", "407", [], assigned.Purpose, assigned.LibraryId, assigned.Revision, "save"), "405", token);
		var saved = (await registry.ListAsync("401", token)).Single(row => row.BotId == "407");
		Expect(saved.MaintainerIds.Length is 0 && saved.Purpose == assigned.Purpose && saved.LastSeenAt == assigned.Observation?.LastSeenAt
			&& saved.Revision == cleared.Revision && saved.Revision != assigned.Revision, "the last maintainer can be removed without changing other details");
		Expect(await Assign("401", "407", join.JoinedAt, 409, 409) == 409, "an older join notice cannot undo an intentional unassignment");
		var rejoinedAt = DateTimeOffset.FromUnixTimeMilliseconds(saved.UpdatedAt.ToUnixTimeMilliseconds() + 1000);
		await write([new() { GuildId = "401", BotId = "407", InstallerId = "404", JoinedAt = rejoinedAt }]);
		Expect(await Assign("401", "407", rejoinedAt, 404, 404) == 200, "a newer join notice can assign an owner again");

		var registered = await registry.MutateAsync(new("401", "414", [], "Assign later", null, null, "save"), "405", token);
		var omitted = await registry.MutateAsync(new("401", "415", null, null, null, null, "save"), "405", token);
		var manualRegistrations = (await registry.ListAsync("401", token)).Where(row => row.BotId is "414" or "415").ToArray();
		Expect(registered.MaintainerIds.Length is 0 && omitted.MaintainerIds.Length is 0 && manualRegistrations.Length is 2
			&& manualRegistrations.All(row => row.MaintainerIds.Length is 0), "manual registration accepts empty and omitted maintainers");
		Expect(await verify.Set<TestBotRegistryAuditEntry>().AsNoTracking()
			.CountAsync(row => row.GuildId == "401" && (row.BotId == "414" || row.BotId == "415") && row.Action == "register", token) is 2,
			"unassigned registrations are audited normally");

		async Task ExpectInvalidMaintainersAsync(TestBotRegistryMutation mutation)
		{
			try
			{
				await registry.MutateAsync(mutation, "405", token);
				throw new InvalidOperationException("Invalid maintainer input was accepted.");
			}
			catch (TestBotRegistryException ex) when (ex.StatusCode is 400)
			{
			}
		}
		await ExpectInvalidMaintainersAsync(new("401", "416", ["bad-id"], null, null, null, "save"));
		await ExpectInvalidMaintainersAsync(new("401", "416", [.. Enumerable.Repeat("405", 11)], null, null, null, "save"));
		await ExpectInvalidMaintainersAsync(new("401", "414", null, registered.Purpose, null, registered.Revision, "save"));
		Console.WriteLine("Passed: manual registration without maintainers, with ID and update validation intact.");
		Console.WriteLine("Passed: Discord join card, owner permission checks, stale joins, race safety, durable assignments and clearing maintainers.");
	}

	private static async Task VerifyAutoRestoreAsync(DbContextOptions<TrackerDbContext> options, CancellationToken token)
	{
		await using var db = new TrackerDbContext(options);
		var library = new TrackedLibrary { Key = "auto-restore-fixture", Name = "Auto-restore fixture", Language = "C#" };
		var retiredAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 3000);
		var owned = new TestBotRegistryEntry
		{
			GuildId = "498", BotId = "422", LibraryId = library.Id, MaintainerIds = ["403", "406"],
			Purpose = "Keep the original details", UpdatedAt = retiredAt, RetiredAt = retiredAt
		};
		var unassigned = new TestBotRegistryEntry
		{
			GuildId = "498", BotId = "423", MaintainerIds = [], UpdatedAt = retiredAt, RetiredAt = retiredAt
		};
		db.AddRange(library, owned, unassigned);
		await db.SaveChangesAsync(token);
		var originalRevision = owned.Revision;

		var discovery = typeof(TrackerDbContext).Assembly.GetType("AITSYS.Discord.LibraryDevelopmentTracking.Tracker.TestBotJoinDiscovery", true)!;
		var record = discovery.GetMethod("RecordLiveJoinAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
		async Task<(bool, bool, bool)> RecordAsync(TestBotJoinEvidence join)
		{
			await using var context = new TrackerDbContext(options);
			return await (Task<(bool, bool, bool)>)record.Invoke(null, [context, join, token])!;
		}

		var joinedAt = retiredAt.AddSeconds(1);
		var join = new TestBotJoinEvidence { GuildId = "498", BotId = "422", InstallerId = "405", JoinedAt = joinedAt };
		Expect(await RecordAsync(new() { GuildId = "401", BotId = "422", InstallerId = "405", JoinedAt = joinedAt }) == (true, false, false)
			&& await RecordAsync(new() { GuildId = "498", BotId = "422", InstallerId = "405", JoinedAt = retiredAt.AddSeconds(-1) }) == (true, false, false)
			&& await db.Set<TestBotRegistryEntry>().AnyAsync(row => row.GuildId == "498" && row.BotId == "422" && row.RetiredAt != null, token),
			"joins in another server or before retirement do not restore the registration");

		var results = await Task.WhenAll(RecordAsync(join), RecordAsync(join));
		Expect(results.Count(result => result == (true, true, true)) is 1 && results.Count(result => result == default) is 1,
			"only one replica restores and announces a fresh join");
		var restored = await db.Set<TestBotRegistryEntry>().Include(row => row.Observation).AsNoTracking()
			.SingleAsync(row => row.GuildId == "498" && row.BotId == "422", token);
		Expect(restored.RetiredAt is null && restored.Revision != originalRevision && restored.Observation is not null
			&& restored.LibraryId == library.Id && restored.Purpose == owned.Purpose && restored.MaintainerIds.SequenceEqual(owned.MaintainerIds),
			"the original record is active and observed with all existing details");
		var audit = await db.Set<TestBotRegistryAuditEntry>().AsNoTracking()
			.SingleAsync(row => row.GuildId == "498" && row.BotId == "422", token);
		Expect(audit.Action == "auto-restore" && audit.ActorId == "405"
			&& !await db.Set<TestBotRegistryEntry>().AnyAsync(row => row.GuildId == "401" && row.BotId == "422", token),
			"restoration is attributed to the installer without duplicating registration");

		var registry = new TestBotRegistryService(db);
		// Use a fresh context for the manual retirement so it sees the new revision from the live event.
		await using (var admin = new TrackerDbContext(options))
			await new TestBotRegistryService(admin).MutateAsync(new("498", "422", null, null, null, restored.Revision, "retire"), "406", token);
		Expect(await RecordAsync(join) == default && (await registry.ListAsync("498", token)).Single(row => row.BotId == "422").RetiredAt is not null,
			"replaying the same join after manual retirement cannot restore the record again");
		Expect(await RecordAsync(new() { GuildId = "498", BotId = "423", InstallerId = "405", JoinedAt = joinedAt }) == (true, true, false),
			"an unassigned bot is restored without inferring an owner");

		var handlers = typeof(TrackerDbContext).Assembly.GetType("AITSYS.Discord.LibraryDevelopmentTracking.Tracker.TestBotJoinInteractions", true)!;
		var build = handlers.GetMethod("BuildAnnouncement", BindingFlags.Static | BindingFlags.NonPublic)!;
		var property = typeof(DiscordMessageBuilder).GetProperty("Components", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
		DiscordContainerComponent Card(bool hasMaintainers)
		{
			var notice = build.Invoke(null, [join, 1446400000000000000UL, null, true, hasMaintainers]);
			return ((IEnumerable<DiscordComponent>)property.GetValue(notice)!).OfType<DiscordContainerComponent>().Single();
		}
		var noticeWithOwner = Card(true);
		Expect(noticeWithOwner.Components.OfType<DiscordTextDisplayComponent>().Single().Content.Contains("Test bot restored")
			&& !noticeWithOwner.Components.OfType<DiscordActionRowComponent>().Any()
			&& Card(false).Components.OfType<DiscordActionRowComponent>().Any(), "the restoration notice offers assignment only when unassigned");
		Console.WriteLine("Passed: live rejoin restores the original bot once, preserves its details, and respects later retirement.");
	}

	private static void Expect(bool condition, string detail)
	{
		if (!condition)
			throw new InvalidOperationException(detail);
	}
}
