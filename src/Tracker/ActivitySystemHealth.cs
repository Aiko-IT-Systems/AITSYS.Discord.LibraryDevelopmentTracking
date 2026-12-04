// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Diagnostics;

using DisCatSharp;
using DisCatSharp.Enums.Core;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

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
	private readonly bool _designPreview;
	private HealthSnapshot? _snapshot;
	private long _heartbeatTicks;

	internal ActivitySystemHealth(IServiceScopeFactory scopes, ILogger<ActivitySystemHealth> logger, DiscordClient client, bool designPreview)
	{
		this._scopes = scopes;
		this._logger = logger;
		this._client = client;
		this._designPreview = designPreview;
		if (designPreview)
			return;

		client.Heartbeated += (_, _) =>
		{
			Interlocked.Exchange(ref this._heartbeatTicks, DateTimeOffset.UtcNow.UtcTicks);
			return Task.CompletedTask;
		};
		client.SocketClosed += (_, _) =>
		{
			Interlocked.Exchange(ref this._heartbeatTicks, 0);
			return Task.CompletedTask;
		};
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
				stats?.GetValueOrDefault(DisCatSharpStatisticType.Guilds), stats?.GetValueOrDefault(DisCatSharpStatisticType.Users), this._recent.Reverse().ToArray());
		}
		finally
		{
			this._sampleGate.Release();
		}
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
	internal sealed record HealthSnapshot(DateTimeOffset CheckedAt, HealthCheck[] Checks, int RestWorkers, int QueuedRestRequests, int ImpairedRestWorkers, int? CachedGuilds, int? ReportedMembers, HealthObservation[] Recent);
}
