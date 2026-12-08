// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

using Microsoft.Extensions.Hosting;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed class TrackerUpdates(TrackerReadCache cache) : BackgroundService
{
	private static readonly TimeSpan s_generationCheckInterval = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan s_heartbeat = TimeSpan.FromSeconds(20);
	private static readonly TimeSpan s_connectionLifetime = TimeSpan.FromMinutes(5);
	private readonly TrackerReadCache _cache = cache;
	private string? _observedGeneration;
	private TaskCompletionSource _nextChange = new(TaskCreationOptions.RunContinuationsAsynchronously);

	internal async Task PublishAsync()
	{
		this._cache.MarkInvalidationNeeded();
		try
		{
			var generation = await this._cache.FlushInvalidationAsync(CancellationToken.None);
			if (generation is not null)
				Volatile.Write(ref this._observedGeneration, generation);
		}
		finally
		{
			this.NotifyLocal();
		}
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(s_generationCheckInterval);
		while (await timer.WaitForNextTickAsync(stoppingToken))
		{
			await this._cache.FlushInvalidationAsync(stoppingToken);
			var generation = await this._cache.ObserveGenerationAsync(stoppingToken);
			if (generation is null)
				continue;

			var previous = Interlocked.Exchange(ref this._observedGeneration, generation);
			if (!string.Equals(previous, generation, StringComparison.Ordinal))
				this.NotifyLocal();
		}
	}

	private void NotifyLocal() =>
		Interlocked.Exchange(ref this._nextChange, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

	internal async IAsyncEnumerable<SseItem<string>> ReadAsync(Func<bool> isSessionActive, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var deadline = DateTimeOffset.UtcNow + s_connectionLifetime;
		var pending = Volatile.Read(ref this._nextChange).Task;
		yield return new SseItem<string>("{}", "ready");

		while (DateTimeOffset.UtcNow < deadline && isSessionActive())
		{
			var changed = false;
			try
			{
				await pending.WaitAsync(s_heartbeat, cancellationToken);
				changed = true;
			}
			catch (TimeoutException)
			{
			}

			if (!isSessionActive() || DateTimeOffset.UtcNow >= deadline)
				yield break;

			if (changed)
				pending = Volatile.Read(ref this._nextChange).Task;
			yield return new SseItem<string>("{}", changed ? "tracker-changed" : "heartbeat");
		}
	}
}
