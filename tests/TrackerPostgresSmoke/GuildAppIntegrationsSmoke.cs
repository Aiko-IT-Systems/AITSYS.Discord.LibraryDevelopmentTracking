// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.Entities;
using DisCatSharp.Net.Serialization;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

internal static class GuildAppIntegrationsSmoke
{
	internal static async Task VerifyAsync(CancellationToken token)
	{
		const string payload = """
			[
				{"id":"100","type":"discord","enabled":true,"application":{"id":"101","bot":{"id":"102","bot":true}},"user":{"id":"103","username":"installer"},"scopes":["bot"]},
				{"id":"110","type":"discord","enabled":true,"application":{"id":"111","bot":{"id":"112","bot":true}},"user":{"id":"113","username":"commands_installer"},"scopes":["applications.commands"]},
				{"id":"120","type":"twitch","enabled":true,"user":{"id":"123","username":"streamer"}},
				{"id":"130","type":"discord","enabled":true,"application":{"id":"131"},"scopes":["applications.commands"]},
				{"id":"140","type":"discord","enabled":true,"application":{"id":"141","bot":{"id":"142","bot":true}},"user":{"id":"143","username":"first"},"scopes":["bot"]},
				{"id":"150","type":"discord","enabled":true,"application":{"id":"151","bot":{"id":"142","bot":true}},"user":{"id":"153","username":"conflicting"},"scopes":["bot"]}
			]
			""";
		var items = DiscordJson.DeserializeIEnumerableObject<List<DiscordIntegration>>(payload, null);
		var summary = GuildAppIntegrations.Summarize(items);
		Expect(summary.Apps is 5 && summary.Free is 45, "count every Discord app, including commands-only, but not unrelated integrations");
		Expect(summary.Installers is { Count: 1 } && summary.Installers.GetValueOrDefault(102UL)?.Id is 103,
			"match the embedded bot ID rather than the application ID, ignoring commands-only and ambiguous attribution");
		Expect(GuildAppIntegrations.Summarize([.. Enumerable.Repeat(items[0], 49)]).Free is 1
			&& GuildAppIntegrations.Summarize([.. Enumerable.Repeat(items[0], 50)]).Free is 0
			&& GuildAppIntegrations.Summarize([.. Enumerable.Repeat(items[0], 51)]).Free is 0, "clamp the full-server count at zero");

		using var cache = new MemoryCache(new MemoryCacheOptions());
		var service = new GuildAppIntegrations(cache, NullLogger<GuildAppIntegrations>.Instance);
		var requests = 0;
		var reads = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => service.ReadAsync(1, async cancellation =>
		{
			Interlocked.Increment(ref requests);
			await Task.Delay(20, cancellation);
			return items;
		}, token)));
		Expect(requests is 1 && reads.All(row => row?.Free is 45), "concurrent viewers share a guild refresh");
		Expect((await service.ReadAsync(2, _ => Task.FromResult<IReadOnlyList<DiscordIntegration>>([]), token))?.Free is 50,
			"other guilds use their own snapshot");

		var failures = 0;
		for (var attempt = 0; attempt < 2; ++attempt)
			Expect(await service.ReadAsync(3, _ =>
			{
				++failures;
				throw new HttpRequestException("Test connection failure");
			}, token) is null, "unavailable integrations do not appear as a free server");
		Expect(failures is 1, "failed reads are briefly cached");
		Console.WriteLine("Passed: Discord integration capacity, installer attribution, and guild cache isolation.");
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException(message);
	}
}
