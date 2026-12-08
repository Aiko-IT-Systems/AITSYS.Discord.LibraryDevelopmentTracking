// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed class TrackerReadCache(IDistributedCache cache, ILogger<TrackerReadCache> logger)
{
	private const string GenerationKey = "tracker:read-cache:generation:v1";
	private readonly IDistributedCache _cache = cache;
	private readonly ILogger<TrackerReadCache> _logger = logger;
	private long _revision;
	private long _flushedRevision;

	private bool HasPendingInvalidation() => Interlocked.Read(ref this._revision) != Interlocked.Read(ref this._flushedRevision);

	internal async Task<string?> GetGenerationAsync(CancellationToken cancellationToken)
	{
		if (this.HasPendingInvalidation())
			return null;

		var generation = await this.ObserveGenerationAsync(cancellationToken);
		// If invalidation started while the request was reading Redis, skip the cache.
		return !this.HasPendingInvalidation() ? generation : null;
	}

	internal async Task<string?> ObserveGenerationAsync(CancellationToken cancellationToken, bool required = false)
	{
		try
		{
			var generation = await this._cache.GetStringAsync(GenerationKey, cancellationToken);
			if (generation is not null)
				return generation;

			// A random token never resurrects old entries, even if Redis evicts this key
			// or another replica is initializing it at the same time.
			return await this.RotateGenerationAsync(cancellationToken);
		}
		catch (Exception ex) when (!required && ex is not OperationCanceledException)
		{
			this._logger.LogDebug(ex, "Tracker cache generation unavailable; using PostgreSQL.");
			return null;
		}
	}

	internal async Task<T?> ReadAsync<T>(string key, string? generation, JsonSerializerOptions? options, CancellationToken cancellationToken, bool required = false)
	{
		if (generation is null || (!required && this.HasPendingInvalidation()))
			return default;

		try
		{
			var value = await this._cache.GetStringAsync(GetKey(key, generation), cancellationToken);
			return value is null || (!required && this.HasPendingInvalidation())
				? default
				: JsonSerializer.Deserialize<T>(value, options);
		}
		catch (Exception ex) when (!required && ex is not OperationCanceledException)
		{
			this._logger.LogDebug("Tracker read cache unavailable ({ExceptionType}); using PostgreSQL.", ex.GetType().Name);
			return default;
		}
	}

	internal async Task WriteAsync<T>(string key, T value, string? generation, TimeSpan lifetime, JsonSerializerOptions? options, CancellationToken cancellationToken, bool required = false)
	{
		if (generation is null || (!required && this.HasPendingInvalidation()))
			return;

		try
		{
			// A slow query can fill only the generation it saw before executing.
			// Invalidated generations are unreachable and expire naturally.
			await this._cache.SetStringAsync(GetKey(key, generation), JsonSerializer.Serialize(value, options),
				new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime }, cancellationToken);
		}
		catch (Exception ex) when (!required && ex is not OperationCanceledException)
		{
			this._logger.LogDebug("Tracker cache write failed ({ExceptionType}).", ex.GetType().Name);
		}
	}

	internal async Task<string> GetRequiredPublicGenerationAsync(CancellationToken cancellationToken)
	{
		var generation = await this.ObserveGenerationAsync(cancellationToken, required: true);
		if (this.HasPendingInvalidation() || generation is null)
			throw new PublicTrackerCacheUnavailableException();

		return generation;
	}

	internal void MarkInvalidationNeeded() => Interlocked.Increment(ref this._revision);

	internal async Task<string?> FlushInvalidationAsync(CancellationToken cancellationToken)
	{
		var revision = Interlocked.Read(ref this._revision);
		if (revision == Interlocked.Read(ref this._flushedRevision))
			return null;

		try
		{
			var generation = await this.RotateGenerationAsync(cancellationToken);
			var flushed = Interlocked.Read(ref this._flushedRevision);
			while (flushed < revision)
			{
				var previous = Interlocked.CompareExchange(ref this._flushedRevision, revision, flushed);
				if (previous == flushed)
					break;

				flushed = previous;
			}
			return generation;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogDebug(ex, "Tracker cache invalidation failed; will retry.");
			return null;
		}
	}

	private async Task<string> RotateGenerationAsync(CancellationToken cancellationToken)
	{
		var generation = Guid.NewGuid().ToString("N");
		await this._cache.SetStringAsync(GenerationKey, generation, cancellationToken);
		return generation;
	}

	private static string GetKey(string key, string generation) => $"tracker-cache:{generation}:{key}";
}

internal sealed class PublicTrackerCacheUnavailableException : Exception;
