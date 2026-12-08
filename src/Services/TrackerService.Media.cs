// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
	public async Task<FeatureMediaDto> AddFeatureMediaAsync(Guid featureId, string description, string contentType, long contentLength, Stream content, bool isPublic = false, CancellationToken cancellationToken = default)
	{
		if (description.Trim().Length is < 1 or > 300)
			throw new ArgumentException("Provide a description of 1–300 characters for this media.", nameof(description));
		var signature = new byte[12];
		var signatureLength = 0;
		while (signatureLength < signature.Length)
		{
			var read = await content.ReadAsync(signature.AsMemory(signatureLength), cancellationToken);
			if (read == 0)
				break;
			signatureLength += read;
		}
		var extension = GetValidatedMediaExtension(contentType, signature.AsSpan(0, signatureLength), out var normalizedContentType, out var maxSize);
		if (contentLength is < 1 || contentLength > maxSize)
			throw new ArgumentException($"This media file must be {maxSize / (1024 * 1024)} MB or smaller.", nameof(content));
		// Do not hold a database lock during the upload. Check the cap under the
		// per-feature lock and remove the staged object if the database rejects it.
		var storageKey = await this._mediaStore.SaveAsync(content, signature.AsMemory(0, signatureLength), contentLength, maxSize, extension, cancellationToken);
		TrackedFeature feature;
		TrackedFeatureMedia media;
		try
		{
			await using var transaction = await this._db.BeginGalleryWriteAsync(featureId, cancellationToken);
			feature = await this._db.Features.Include(item => item.Media)
				.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
				?? throw new KeyNotFoundException("The tracker was not found.");
			if (feature.Media.Count >= 8)
				throw new ArgumentException("A tracker can have up to eight gallery items.", nameof(featureId));

			media = new TrackedFeatureMedia
			{
				FeatureId = featureId,
				StorageKey = storageKey,
				ContentType = normalizedContentType,
				Description = description.Trim(),
				IsPublic = isPublic,
				SortOrder = feature.Media.Select(item => item.SortOrder).DefaultIfEmpty(-1).Max() + 1
			};
			this._db.FeatureMedia.Add(media);
			await this.CommitWriteAsync(transaction, cancellationToken);
		}
		catch
		{
			await this._mediaStore.DeleteAsync(storageKey);
			throw;
		}
		await this.InvalidateTrackerAsync();
		return ToFeatureMediaDto(featureId, media);
	}

	public async Task DeleteFeatureMediaAsync(Guid featureId, Guid mediaId, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.Include(item => item.Feature)
			.FirstOrDefaultAsync(item => item.Id == mediaId && item.FeatureId == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The tracker media item was not found.");
		this._db.FeatureMedia.Remove(media);
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
		await this._mediaStore.DeleteAsync(media.StorageKey);
	}

	public async Task SetFeatureMediaPublicAsync(Guid featureId, Guid mediaId, bool isPublic, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.Include(item => item.Feature)
			.FirstOrDefaultAsync(item => item.Id == mediaId && item.FeatureId == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The tracker attachment was not found.");
		if (media.IsPublic == isPublic)
			return;

		media.IsPublic = isPublic;
		media.Feature.UpdatedAt = DateTimeOffset.UtcNow;
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
	}

	public async Task<FeatureMediaFile?> GetFeatureMediaAsync(Guid featureId, Guid mediaId, bool includeUnpublished, bool disabledOnly = false, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.AsNoTracking()
			.Where(item => item.Id == mediaId && item.FeatureId == featureId && (disabledOnly ? !item.Feature.IsActive : item.Feature.IsActive && (includeUnpublished || (item.IsPublic && item.Feature.IsPublic))))
			.Select(item => new { item.StorageKey, item.ContentType })
			.FirstOrDefaultAsync(cancellationToken);
		if (media is null)
			return null;
		var path = this._mediaStore.GetPath(media.StorageKey);
		return path is null ? null : new FeatureMediaFile(path, media.ContentType);
	}

	private static string GetValidatedMediaExtension(string contentType, ReadOnlySpan<byte> content, out string normalizedContentType, out long maxSize)
	{
		if (contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase) && content.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }))
		{
			normalizedContentType = "image/png";
			maxSize = 50L * 1024 * 1024;
			return ".png";
		}
		if (contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) && content.Length >= 3 && content[0] == 0xff && content[1] == 0xd8 && content[2] == 0xff)
		{
			normalizedContentType = "image/jpeg";
			maxSize = 50L * 1024 * 1024;
			return ".jpg";
		}
		if (contentType.Equals("image/webp", StringComparison.OrdinalIgnoreCase) && content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
		{
			normalizedContentType = "image/webp";
			maxSize = 50L * 1024 * 1024;
			return ".webp";
		}
		if (contentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase) && (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8)))
		{
			normalizedContentType = "image/gif";
			maxSize = 50L * 1024 * 1024;
			return ".gif";
		}
		if (contentType.Equals("video/mp4", StringComparison.OrdinalIgnoreCase) && content.Length >= 12 && content[4..8].SequenceEqual("ftyp"u8))
		{
			normalizedContentType = "video/mp4";
			maxSize = 500L * 1024 * 1024;
			return ".mp4";
		}
		if (contentType.Equals("video/webm", StringComparison.OrdinalIgnoreCase) && content.Length >= 4 && content[..4].SequenceEqual(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }))
		{
			normalizedContentType = "video/webm";
			maxSize = 500L * 1024 * 1024;
			return ".webm";
		}
		throw new ArgumentException("Upload a PNG, JPEG, WebP, or GIF image, or an MP4 or WebM video.", nameof(contentType));
	}

	private static FeatureMediaDto ToFeatureMediaDto(Guid featureId, TrackedFeatureMedia media)
		=> new(media.Id, media.Description, media.ContentType, media.SortOrder, $"{ApiV1.Activity}/trackers/{featureId:D}/media/{media.Id:D}", media.IsPublic);
}
