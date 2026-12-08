// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Buffers;
using System.Text.RegularExpressions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class FeatureMediaStore
{
	private const string StoragePathEnvironmentVariable = "FEATURE_MEDIA_STORAGE_PATH";
	private readonly string _root = Path.GetFullPath(Environment.GetEnvironmentVariable(StoragePathEnvironmentVariable)
		?? Path.Combine(AppContext.BaseDirectory, "feature-media"));

	public async Task<string> SaveAsync(Stream content, ReadOnlyMemory<byte> prefix, long expectedLength, long maxSize, string extension, CancellationToken cancellationToken)
	{
		if (expectedLength < 1 || expectedLength > maxSize || prefix.Length > expectedLength)
			throw new ArgumentException("The media file exceeds its upload size limit.", nameof(expectedLength));

		Directory.CreateDirectory(this._root);
		var storageKey = $"{Guid.NewGuid():N}{extension}";
		var path = Path.Combine(this._root, storageKey);
		try
		{
			await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
			await destination.WriteAsync(prefix, cancellationToken);
			long written = prefix.Length;
			var buffer = ArrayPool<byte>.Shared.Rent(81920);
			try
			{
				while (true)
				{
					var read = await content.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
					if (read == 0)
						break;
					written += read;
					if (written > maxSize || written > expectedLength)
						throw new ArgumentException("The media file exceeds its upload size limit.", nameof(content));
					await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
				}
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
			return written != expectedLength
				? throw new InvalidDataException("The uploaded media length did not match its multipart metadata.")
				: storageKey;
		}
		catch
		{
			if (File.Exists(path))
				File.Delete(path);
			throw;
		}
	}

	public string? GetPath(string storageKey)
	{
		if (!StorageKeyRegex.IsMatch(storageKey))
			return null;

		var path = Path.Combine(this._root, storageKey);
		return File.Exists(path) ? path : null;
	}

	public Task DeleteAsync(string storageKey)
	{
		var path = this.GetPath(storageKey);
		if (path is not null)
			File.Delete(path);
		return Task.CompletedTask;
	}

	[GeneratedRegex(@"\A[0-9a-f]{32}\.(?:png|jpe?g|webp|gif|mp4|webm)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex StorageKeyRegex { get; }
}
