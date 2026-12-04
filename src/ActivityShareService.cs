// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using DisCatSharp;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

/// <summary>
/// Uploads and caches Discord Activity attachments. Tokens stay server-side;
/// the browser receives only the short-lived CDN URL.
/// </summary>
internal sealed class ActivityShareService(
	DiscordClient discordClient,
	IDistributedCache cache,
	ILogger<ActivityShareService> logger)
{
	private static readonly TimeSpan s_activityAttachmentExpirySafetyMargin = TimeSpan.FromMinutes(5);



	private readonly DiscordClient _discordClient = discordClient;

	private readonly IDistributedCache _cache = cache;

	private readonly ILogger<ActivityShareService> _logger = logger;

	public async Task<string> CreateActivityAttachmentAsync(
		string accessToken,
		Stream content,
		string fileName,
		string contentType,
		CancellationToken cancellationToken)
	{
		var upload = await this._discordClient.CreateActivityAttachmentAsync(
			accessToken,
			content,
			fileName,
			contentType,
			cancellationToken);
		var mediaUrl = upload.Attachment?.Url?.ToString();
		return string.IsNullOrWhiteSpace(mediaUrl)
			? throw new InvalidOperationException("Discord did not return a shareable Activity attachment URL.")
			: mediaUrl;
	}

	public async Task<string> GetOrCreateDiscordMediaAttachmentAsync(
		Guid featureId,
		Guid mediaId,
		Func<CancellationToken, Task<string>> createAttachment,
		CancellationToken cancellationToken)
	{
		var cacheKey = $"activity:discord-media-attachment:{featureId:N}:{mediaId:N}:v1";
		try
		{
			var cachedUrl = await this._cache.GetStringAsync(cacheKey, cancellationToken);
			if (!string.IsNullOrWhiteSpace(cachedUrl))
			{
				if (GetSafeActivityAttachmentCacheLifetime(cachedUrl) is { } cacheLifetime && cacheLifetime > TimeSpan.Zero)
					return cachedUrl;

				await this._cache.RemoveAsync(cacheKey, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogDebug(ex, "Discord media attachment cache read failed for feature {FeatureId} and media {MediaId}; creating a fresh attachment.", featureId, mediaId);
		}

		var url = await createAttachment(cancellationToken);
		var lifetime = GetSafeActivityAttachmentCacheLifetime(url);
		if (lifetime <= TimeSpan.Zero)
			return url;

		try
		{
			await this._cache.SetStringAsync(
				cacheKey,
				url,
				new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime },
				cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogDebug(ex, "Discord media attachment cache write failed for feature {FeatureId} and media {MediaId}.", featureId, mediaId);
		}

		return url;
	}

	private static TimeSpan GetSafeActivityAttachmentCacheLifetime(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
			return TimeSpan.Zero;

		foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var pair = parameter.Split('=', 2);
			if (!Uri.UnescapeDataString(pair[0]).Equals("ex", StringComparison.Ordinal))
				continue;

			var value = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
			if (!long.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var expirySeconds))
				return TimeSpan.Zero;

			try
			{
				var safeExpiry = DateTimeOffset.FromUnixTimeSeconds(expirySeconds) - s_activityAttachmentExpirySafetyMargin;
				var lifetime = safeExpiry - DateTimeOffset.UtcNow;
				return lifetime > TimeSpan.Zero ? lifetime : TimeSpan.Zero;
			}
			catch (ArgumentOutOfRangeException)
			{
				return TimeSpan.Zero;
			}
		}

		return TimeSpan.Zero;
	}
}

internal sealed record ActivityShareImageResponse(string MediaUrl);

internal sealed record ActivityMediaViewerResponse(string Url);
