// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums.Core;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using StackExchange.Redis;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed class ActivitySystemHealth
{
	private static readonly TimeSpan s_sampleLifetime = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan s_probeTimeout = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan s_staleHeartbeat = TimeSpan.FromMinutes(2);
	private readonly SemaphoreSlim _sampleGate = new(1, 1);
	private readonly Queue<HealthObservation> _recent = new();
	private readonly IServiceScopeFactory _scopes;
	private readonly ILogger<ActivitySystemHealth> _logger;
	private readonly DiscordClient _client;
	private readonly ConcurrentDictionary<ulong, DiscordGuild> _warmedMemberGuilds = new();
	private readonly bool _designPreview;
	private readonly Func<IConnectionMultiplexer?> _redisConnection;
	private HealthSnapshot? _snapshot;
	private long _heartbeatTicks;
	private int _gatewayCaughtUp;

	internal ActivitySystemHealth(IServiceScopeFactory scopes, ILogger<ActivitySystemHealth> logger, DiscordClient client, bool designPreview, Func<IConnectionMultiplexer?> redisConnection)
	{
		this._scopes = scopes;
		this._logger = logger;
		this._client = client;
		this._designPreview = designPreview;
		this._redisConnection = redisConnection;
		if (designPreview)
			return;

		client.Heartbeated += (_, _) =>
		{
			Interlocked.Exchange(ref this._heartbeatTicks, DateTimeOffset.UtcNow.UtcTicks);
			return Task.CompletedTask;
		};
		client.GuildDownloadCompleted += (_, _) =>
		{
			Volatile.Write(ref this._gatewayCaughtUp, 1);
			return Task.CompletedTask;
		};
		client.Resumed += (_, _) =>
		{
			Volatile.Write(ref this._gatewayCaughtUp, 1);
			return Task.CompletedTask;
		};
		client.SocketClosed += (_, _) =>
		{
			Volatile.Write(ref this._gatewayCaughtUp, 0);
			Interlocked.Exchange(ref this._heartbeatTicks, 0);
			return Task.CompletedTask;
		};
	}

	internal bool HasLiveGuildCache(DiscordGuild guild)
	{
		var heartbeatTicks = Interlocked.Read(ref this._heartbeatTicks);
		return heartbeatTicks is not 0 && DateTimeOffset.UtcNow.UtcTicks - heartbeatTicks <= s_staleHeartbeat.Ticks
			&& Volatile.Read(ref this._gatewayCaughtUp) is 1 && !guild.IsUnavailable
			&& ReferenceEquals(this._client.Guilds.GetValueOrDefault(guild.Id), guild);
	}

	internal void ResetMemberCacheReadiness()
		=> this._warmedMemberGuilds.Clear();

	internal void MarkMemberCacheWarm(DiscordGuild guild)
	{
		if (ReferenceEquals(this._client.Guilds.GetValueOrDefault(guild.Id), guild))
			this._warmedMemberGuilds[guild.Id] = guild;
	}

	internal bool HasLiveGuildMemberCache(DiscordGuild guild)
		=> this.HasLiveGuildCache(guild) && ReferenceEquals(this._warmedMemberGuilds.GetValueOrDefault(guild.Id), guild)
			&& guild.MemberCount is { } count && guild.Members.Count == count;

	internal Task<IReadOnlyList<DiscordChannel>> ReadGuildChannelsAsync(DiscordGuild guild, CancellationToken token)
	{
		if (this.HasLiveGuildCache(guild) && guild.Channels.Values.ToArray() is { Length: > 0 } channels
			&& this.HasLiveGuildCache(guild))
			return Task.FromResult<IReadOnlyList<DiscordChannel>>(channels);
		return guild.GetChannelsAsync(token);
	}

	internal async Task<HealthSnapshot> SampleAsync(CancellationToken cancellationToken)
	{
		await this._sampleGate.WaitAsync(cancellationToken);
		try
		{
			if (this._snapshot is { } cached && DateTimeOffset.UtcNow - cached.CheckedAt < s_sampleLifetime)
				return cached;

			await using var scope = this._scopes.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var cache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
			var postgres = this.ProbeAsync("PostgreSQL", "Unavailable", "Tracker data may not load or save.", token => db.Database.CanConnectAsync(token), cancellationToken);
			var redis = this.ProbeAsync("Redis", "Degraded", "Caching and cross-replica updates may be delayed.", async token =>
			{
				// Use the same Redis client as the tracker. A missing key is a successful read.
				_ = await cache.GetAsync("tracker:health:read-probe:v1", token).WaitAsync(token);
				return true;
			}, cancellationToken);
			await Task.WhenAll(postgres, redis);
			var postgresStats = this.TryReadMetricsAsync("PostgreSQL", (await postgres).State is "Healthy",
				token => ReadPostgresMetricsAsync(db, token), cancellationToken);
			var redisStats = this.TryReadMetricsAsync("Redis", (await redis).State is "Healthy",
				token => ReadRedisMetricsAsync(this._redisConnection(), token), cancellationToken);
			await Task.WhenAll(postgresStats, redisStats);

			var checkedAt = DateTimeOffset.UtcNow;
			var heartbeatTicks = Interlocked.Read(ref this._heartbeatTicks);
			var lastHeartbeat = heartbeatTicks is 0 ? (DateTimeOffset?)null : new(heartbeatTicks, TimeSpan.Zero);
			var gateway = this._designPreview
				? new HealthCheck("Discord Gateway", "Disabled", null, "Design preview does not connect to the Gateway.")
				: lastHeartbeat is null || checkedAt - lastHeartbeat > s_staleHeartbeat
					? new("Discord Gateway", "Degraded", null, "No recent heartbeat acknowledgement.")
					: new("Discord Gateway", "Healthy", this._client.Ping, "Receiving heartbeat acknowledgements.");

			var diagnostics = this._client.RestDiagnostics;
			var buckets = diagnostics.GetBucketSnapshots();
			var impairedWorkers = buckets.Count(static bucket => bucket.IsFaulted || bucket.ConsecutiveFailures > 0);
			var rest = new HealthCheck("Discord REST", impairedWorkers > 0 ? "Degraded" : "Observed", null,
				impairedWorkers > 0 ? "One or more REST buckets report failures." : "Local queue telemetry only; no external request was sent.");
			HealthCheck[] checks = [await postgres, await redis, gateway, rest];
			foreach (var check in checks)
			{
				if (check.State is not ("Degraded" or "Unavailable")
					|| this._snapshot?.Checks.Any(previous => previous.Name == check.Name && previous.State == check.State) is true)
					continue;

				if (this._recent.Count is 10)
					this._recent.Dequeue();
				this._recent.Enqueue(new(checkedAt, check.Name, check.Detail));
			}

			var stats = gateway.State is "Healthy" ? this._client.Statistics : null;
			return this._snapshot = new(checkedAt, checks, diagnostics.ActiveWorkerCount, diagnostics.TotalQueuedRequests, impairedWorkers,
				stats?.GetValueOrDefault(DisCatSharpStatisticType.Guilds), stats?.GetValueOrDefault(DisCatSharpStatisticType.Users), [.. this._recent.Reverse()],
				await postgresStats, await redisStats, lastHeartbeat is null ? null : Math.Max(0, (long)(checkedAt - lastHeartbeat.Value).TotalSeconds),
				new(buckets.Sum(static bucket => bucket.Processed), buckets.Sum(static bucket => bucket.Retried),
					buckets.Sum(static bucket => bucket.TimedOut), buckets.Sum(static bucket => bucket.Cancelled)));
		}
		finally
		{
			this._sampleGate.Release();
		}
	}

	private async Task<T?> TryReadMetricsAsync<T>(string name, bool enabled, Func<CancellationToken, Task<T?>> read, CancellationToken cancellationToken) where T : class
	{
		if (!enabled)
			return null;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(s_probeTimeout);
		try
		{
			return await read(timeout.Token);
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			this._logger.LogDebug(ex, "{Dependency} health metrics unavailable.", name);
			return null;
		}
	}

	internal static async Task<PostgresMetrics?> ReadPostgresMetricsAsync(TrackerDbContext db, CancellationToken token)
	{
		await db.Database.OpenConnectionAsync(token);
		try
		{
			await using var command = db.Database.GetDbConnection().CreateCommand();
			command.CommandTimeout = (int)s_probeTimeout.TotalSeconds;
			command.CommandText = """
				SELECT (SELECT count(*) FROM pg_stat_user_tables), pg_database_size(current_database()),
				       GREATEST(0, floor(EXTRACT(EPOCH FROM clock_timestamp() - pg_postmaster_start_time())))::bigint
				""";
			await using var reader = await command.ExecuteReaderAsync(token);
			return await reader.ReadAsync(token) ? new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)) : null;
		}
		finally
		{
			await db.Database.CloseConnectionAsync();
		}
	}

	internal static async Task<RedisMetrics?> ReadRedisMetricsAsync(IConnectionMultiplexer? connection, CancellationToken token)
	{
		if (connection is not { IsConnected: true })
			return null;

		var db = connection.GetDatabase();
		async Task<RedisResult?> ReadAsync(string command, params object[] values)
		{
			try
			{
				return await db.ExecuteAsync(command, values).WaitAsync(token);
			}
			catch (Exception ex) when (ex is RedisException or OperationCanceledException)
			{
				return null;
			}
		}

		var keys = ReadAsync("DBSIZE");
		var memory = ReadAsync("INFO", "memory");
		var server = ReadAsync("INFO", "server");
		await Task.WhenAll(keys, memory, server);
		var result = new RedisMetrics((long?)(await keys), ParseRedisInfo((string?)(await memory), "used_memory"),
			ParseRedisInfo((string?)(await server), "uptime_in_seconds"));
		return result is { DatabaseKeys: null, UsedMemoryBytes: null, UptimeSeconds: null } ? null : result;
	}

	private static long? ParseRedisInfo(string? section, string field)
	{
		var prefix = field + ":";
		var line = section?.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
		return line is not null && long.TryParse(line.AsSpan(prefix.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
	}

	private async Task<HealthCheck> ProbeAsync(string name, string failureState, string failureDetail, Func<CancellationToken, Task<bool>> probe, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(s_probeTimeout);
		var start = Stopwatch.GetTimestamp();
		try
		{
			if (await probe(timeout.Token))
				return new(name, "Healthy", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "Responding.");

			cancellationToken.ThrowIfCancellationRequested();
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			this._logger.LogDebug(ex, "{Dependency} health probe failed.", name);
		}

		return new(name, failureState, null, failureDetail);
	}

	internal sealed record HealthCheck(string Name, string State, double? LatencyMs, string Detail);
	internal sealed record HealthObservation(DateTimeOffset ObservedAt, string Name, string Detail);
	internal sealed record HealthSnapshot(DateTimeOffset CheckedAt, HealthCheck[] Checks, int RestWorkers, int QueuedRestRequests, int ImpairedRestWorkers, int? CachedGuilds, int? ReportedMembers, HealthObservation[] Recent,
		PostgresMetrics? Postgres, RedisMetrics? Redis, long? LastHeartbeatSecondsAgo, RestMetrics Rest);
	internal sealed record PostgresMetrics(long Tables, long DatabaseBytes, long UptimeSeconds);
	internal sealed record RedisMetrics(long? DatabaseKeys, long? UsedMemoryBytes, long? UptimeSeconds);
	internal sealed record RestMetrics(long Processed, long Retried, long TimedOut, long Cancelled);
}
