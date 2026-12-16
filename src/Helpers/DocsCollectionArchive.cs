// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static partial class DocsCollectionArchive
{
	internal const long MaxUploadSize = 16 * 1024 * 1024;
	private const long MaxExpandedSize = 20 * 1024 * 1024;
	private const long MaxImageSize = 5 * 1024 * 1024;
	private const long MaxPageSize = 256 * 1024;
	private const int MaxEntries = 64;
	private const int MaxPages = 24;
	private static readonly UTF8Encoding Utf8 = new(false, true);

	internal sealed record Page(string Slug, string Source);
	internal sealed record Image(string Name, byte[] Bytes);
	internal sealed record Collection(string Name, Page[] Pages, Image[] Images);

	[GeneratedRegex(@"^(?<order>[0-9]{1,6})-(?<slug>[a-z0-9]+(?:-[a-z0-9]+)*)\.mdx?$", RegexOptions.CultureInvariant)]
	private static partial Regex NumberedPage();

	[GeneratedRegex(@"^[a-z0-9][a-z0-9_.-]{0,117}\.(?:webp|png|jpe?g|gif)$", RegexOptions.CultureInvariant)]
	internal static partial Regex ImageFile();

	internal static async Task<Collection> ReadAsync(Stream source, string name, CancellationToken token)
	{
		using var buffer = new MemoryStream();
		await CopyBoundedAsync(source, buffer, MaxUploadSize, token);
		buffer.Position = 0;
		using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
		if (archive.Entries.Count is < 1 or > MaxEntries)
			throw new InvalidDataException("A collection must have between 1 and 64 files.");
		var pages = new SortedDictionary<int, Page>();
		var slugs = new HashSet<string>(StringComparer.Ordinal);
		var files = new HashSet<string>(StringComparer.Ordinal);
		var images = new List<Image>();
		var expanded = 0L;
		foreach (var entry in archive.Entries)
		{
			token.ThrowIfCancellationRequested();
			var filename = entry.FullName.ToLowerInvariant();
			if (filename.Length > 125 || !files.Add(filename) || filename.Contains('/') || filename.Contains('\\'))
				throw new InvalidDataException("Use unique filenames at the root of the ZIP, with no folders.");
			var page = NumberedPage().Match(filename);
			var isImage = ImageFile().IsMatch(filename);
			if (!page.Success && !isImage)
				throw new InvalidDataException("Use numbered Markdown or MDX pages and WebP, PNG, JPEG, or GIF images.");
			var limit = Math.Min(MaxExpandedSize - expanded, isImage ? MaxImageSize : MaxPageSize);
			// Do not extract entries to disk or trust their advertised length.
			if (entry.Length < 1 || entry.Length > limit)
				throw new InvalidDataException("An entry is empty or the expanded collection is too large.");
			using var content = new MemoryStream();
			using var entryStream = entry.Open();
			await CopyBoundedAsync(entryStream, content, limit, token);
			var bytes = content.ToArray();
			expanded += bytes.Length;
			if (isImage)
			{
				if (!MatchesImageType(filename, bytes))
					throw new InvalidDataException("An image does not match its filename extension.");
				images.Add(new(filename, bytes));
				continue;
			}
			var slug = page.Groups["slug"].Value;
			var order = int.Parse(page.Groups["order"].Value, System.Globalization.CultureInfo.InvariantCulture);
			if (!slugs.Add(slug) || pages.ContainsKey(order) || pages.Count >= MaxPages)
				throw new InvalidDataException("Use unique page numbers and page names, with up to 24 pages.");
			var markdown = Utf8.GetString(bytes);
			if (string.IsNullOrWhiteSpace(markdown))
				throw new InvalidDataException("Documentation pages must not be empty.");
			pages.Add(order, new(slug, markdown));
		}

		if (pages.Count is 0)
			throw new InvalidDataException("Include at least one numbered Markdown page.");
		return new(name, [.. pages.Values], [.. images]);
	}

	private static async Task CopyBoundedAsync(Stream from, Stream to, long limit, CancellationToken token)
	{
		var bytes = new byte[64 * 1024];
		int read;
		long total = 0;
		while ((read = await from.ReadAsync(bytes, token)) is not 0)
		{
			total += read;
			if (total > limit)
				throw new InvalidDataException("The ZIP or an expanded entry is too large.");
			await to.WriteAsync(bytes.AsMemory(0, read), token);
		}
	}

	private static bool MatchesImageType(string filename, ReadOnlySpan<byte> bytes)
		=> Path.GetExtension(filename) switch
		{
			".webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
			".png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
			".jpg" or ".jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
			".gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
			_ => false
		};
}
