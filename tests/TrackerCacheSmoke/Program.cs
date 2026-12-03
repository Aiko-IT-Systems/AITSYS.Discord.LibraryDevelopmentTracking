// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
if (args.Length is not 0 && (args.Length is not 1 || !TryParsePort(args[0], out _)))
	throw new ArgumentException("Pass no arguments or a port for an isolated local Redis instance.");

var shared = new FaultInjectingCache();
await VerifySharedCacheAsync(shared, shared, timeout.Token);
await VerifyRecoveryAsync(shared, timeout.Token);
Console.WriteLine("Passed: shared generation, stale-fill isolation, remote SSE, generation loss, outage fallback, and retry.");

if (args is [var portArgument] && TryParsePort(portArgument, out var port))
{
	var options = Options.Create(new RedisCacheOptions
	{
		Configuration = $"127.0.0.1:{port}",
		InstanceName = $"tracker-cache-smoke:{Guid.NewGuid():N}:"
	});
	using var firstConnection = new RedisCache(options);
	using var secondConnection = new RedisCache(options);
	await VerifySharedCacheAsync(firstConnection, secondConnection, timeout.Token);
	Console.WriteLine("Passed: two independent StackExchange.Redis connections to isolated Redis.");
}

static async Task VerifySharedCacheAsync(IDistributedCache firstConnection, IDistributedCache secondConnection, CancellationToken cancellationToken)
{
	const string generationKey = "tracker:read-cache:generation:v1";
	const string dataKey = "tracker:sample";
	var lifetime = TimeSpan.FromMinutes(2);
	var first = new TrackerReadCache(firstConnection, NullLogger<TrackerReadCache>.Instance);
	var second = new TrackerReadCache(secondConnection, NullLogger<TrackerReadCache>.Instance);
	using var writer = new TrackerUpdates(first);
	using var observer = new TrackerUpdates(second);
	await using var events = observer.ReadAsync(() => true, cancellationToken).GetAsyncEnumerator(cancellationToken);
	Expect(await events.MoveNextAsync() && events.Current.EventType == "ready", "stream starts");

	var before = await first.GetGenerationAsync(cancellationToken);
	Expect(before is not null, "generation initializes");
	await observer.StartAsync(cancellationToken);
	Expect(await events.MoveNextAsync() && events.Current.EventType == "tracker-changed", "observer learns initial generation");

	await first.WriteAsync(dataKey, "old", before, lifetime, null, cancellationToken);
	Expect(await second.GetGenerationAsync(cancellationToken) == before, "replicas share a generation");
	Expect(await second.ReadAsync<string>(dataKey, before, null, cancellationToken) == "old", "replicas share cache entries");

	await writer.PublishAsync();
	var after = await second.GetGenerationAsync(cancellationToken);
	Expect(after is not null && after != before, "commit rotates the generation");
	Expect(await events.MoveNextAsync() && events.Current.EventType == "tracker-changed", "another replica refreshes its SSE stream");

	await first.WriteAsync(dataKey, "late-old-query", before, lifetime, null, cancellationToken);
	Expect(await second.ReadAsync<string>(dataKey, after, null, cancellationToken) is null, "late fills cannot populate the new generation");

	await firstConnection.RemoveAsync(generationKey, cancellationToken);
	var afterEviction = await second.GetGenerationAsync(cancellationToken);
	Expect(afterEviction is not null && afterEviction != before && afterEviction != after, "eviction cannot reuse prior tokens");
	Expect(await second.ReadAsync<string>(dataKey, afterEviction, null, cancellationToken) is null, "eviction cannot resurrect cached data");
	await observer.StopAsync(cancellationToken);
}

static async Task VerifyRecoveryAsync(FaultInjectingCache shared, CancellationToken cancellationToken)
{
	var first = new TrackerReadCache(shared, NullLogger<TrackerReadCache>.Instance);
	var second = new TrackerReadCache(shared, NullLogger<TrackerReadCache>.Instance);
	using var writer = new TrackerUpdates(first);
	var before = await first.GetGenerationAsync(cancellationToken);
	shared.Fail = true;
	await writer.PublishAsync();
	Expect(await second.GetGenerationAsync(cancellationToken) is null, "unavailable Redis bypasses cache");
	shared.Fail = false;
	Expect(await first.GetGenerationAsync(cancellationToken) is null, "writer bypasses stale cache until invalidation succeeds");
	Expect(await first.FlushInvalidationAsync(cancellationToken) is not null, "failed invalidation retries");
	var after = await second.GetGenerationAsync(cancellationToken);
	Expect(after is not null && after != before, "recovery rotates shared generation");
}

static bool TryParsePort(string input, out int port)
	=> int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

static void Expect(bool condition, string message)
{
	if (!condition)
		throw new InvalidOperationException($"Failed: {message}.");
}

file sealed class FaultInjectingCache : IDistributedCache
{
	private readonly MemoryDistributedCache _inner = new(Options.Create(new MemoryDistributedCacheOptions()));

	internal bool Fail { get; set; }

	public byte[]? Get(string key) => this.Fail ? throw new IOException("Simulated outage.") : this._inner.Get(key);
	public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(this.Get(key));
	public void Refresh(string key) => this._inner.Refresh(key);
	public Task RefreshAsync(string key, CancellationToken token = default) => this._inner.RefreshAsync(key, token);
	public void Remove(string key) => this._inner.Remove(key);
	public Task RemoveAsync(string key, CancellationToken token = default) => this._inner.RemoveAsync(key, token);

	public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
	{
		if (this.Fail)
			throw new IOException("Simulated outage.");

		this._inner.Set(key, value, options);
	}

	public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
	{
		this.Set(key, value, options);
		return Task.CompletedTask;
	}
}
