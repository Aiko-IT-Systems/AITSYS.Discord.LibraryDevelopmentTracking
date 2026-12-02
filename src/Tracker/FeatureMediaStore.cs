// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.RegularExpressions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class FeatureMediaStore
{
	private const string StoragePathEnvironmentVariable = "FEATURE_MEDIA_STORAGE_PATH";
	private readonly string _root = Path.GetFullPath(Environment.GetEnvironmentVariable(StoragePathEnvironmentVariable)
		?? Path.Combine(AppContext.BaseDirectory, "feature-media"));

	public async Task<string> SaveAsync(ReadOnlyMemory<byte> content, string extension, CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(this._root);
		var storageKey = $"{Guid.NewGuid():N}{extension}";
		var path = Path.Combine(this._root, storageKey);
		try
		{
			await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
			await destination.WriteAsync(content, cancellationToken);
			return storageKey;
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
		if (!Regex.IsMatch(storageKey, @"\A[0-9a-f]{32}\.(?:png|jpe?g|webp|mp4|webm)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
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
}
