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
	internal static async Task VerifyAsync(TrackerDbContext database, CancellationToken token)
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
	}

	private static void Expect(bool condition, string detail)
	{
		if (!condition)
			throw new InvalidOperationException(detail);
	}
}
