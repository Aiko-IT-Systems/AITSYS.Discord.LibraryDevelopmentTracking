// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Globalization;

using DisCatSharp;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

/// <summary>
/// Bridges authenticated Activity sessions to Discord's Activity attachment and
/// quick-link APIs. Tokens remain server-side; the browser only receives the
/// short-lived CDN URL needed by the Embedded App SDK.
/// </summary>
internal sealed class ActivityShareService(
	DiscordClient discordClient,
	IHttpClientFactory httpClientFactory,
	IDistributedCache cache,
	ILogger<ActivityShareService> logger)
{
	private static readonly Uri s_emojiImageBaseUri = new("https://www.emoji.family/api/emojis/");
	private static readonly TimeSpan s_activityAttachmentExpirySafetyMargin = TimeSpan.FromMinutes(5);

	private readonly ConcurrentDictionary<string, byte> _attemptedQuickLinks = new(StringComparer.Ordinal);

	private readonly SemaphoreSlim _quickLinkGate = new(1, 1);

	private readonly DiscordClient _discordClient = discordClient;

	private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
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

	/// <summary>
	/// Creates the richer Discord preview for a configured notion at most once
	/// per app process. Both successful and failed attempts are remembered: this
	/// API is best-effort and must never retry-spam Discord after a bad request.
	/// </summary>
	public async Task TryProvisionQuickLinkAsync(
		TrackedNotionDetails notion,
		string accessToken,
		CancellationToken cancellationToken)
	{
		if (!this._attemptedQuickLinks.TryAdd(notion.CustomId, 0))
			return;

		await this._quickLinkGate.WaitAsync(cancellationToken);
		try
		{
			var image = await this.GetNotionIconDataUrlAsync(notion.Icon, cancellationToken);
			await this._discordClient.CreateActivityQuickLinkAsync(
				accessToken,
				notion.CustomId,
				Truncate(notion.Description ?? "Read-only Discord library implementation statistics.", 200),
				Truncate(notion.Title, 100),
				image,
				cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogDebug(ex, "Discord quick-link preview provisioning failed for notion {NotionId}; the custom launch route remains usable.", notion.Id);
		}
		finally
		{
			this._quickLinkGate.Release();
		}
	}

	private async Task<string> GetNotionIconDataUrlAsync(string? icon, CancellationToken cancellationToken)
	{
		var emoji = string.IsNullOrWhiteSpace(icon) ? "📄" : icon;
		var relativePath = $"{Uri.EscapeDataString(emoji)}/fluent/png/512";
		var imageUri = new Uri(s_emojiImageBaseUri, relativePath);
		using var response = await this._httpClientFactory.CreateClient().GetAsync(imageUri, cancellationToken);
		response.EnsureSuccessStatusCode();
		var imageBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
		return $"data:image/png;base64,{Convert.ToBase64String(imageBytes)}";
	}

	private static string Truncate(string value, int maximumLength)
		=> value.Length <= maximumLength ? value : value[..(maximumLength - 1)].TrimEnd() + "…";
}

internal sealed record ActivityShareImageResponse(string MediaUrl);

internal sealed record ActivityMediaViewerResponse(string Url);
