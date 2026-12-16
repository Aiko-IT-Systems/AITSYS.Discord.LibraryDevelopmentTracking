using System.IO.Compression;
using System.Text;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using var sample = CreateZip(
	("10-details.mdx", "# Details"),
	("2-intro.md", "# Intro"),
	("illustration.gif", "GIF89a"));
var parsed = await DocsCollectionArchive.ReadAsync(sample, "Sample", default);
if (parsed.Images.Single().Name != "illustration.gif" || !parsed.Pages.Select(page => page.Slug).SequenceEqual(["intro", "details"]))
	throw new InvalidOperationException("Numbered pages did not load in numeric order.");

foreach (var files in new (string Name, string Content)[][]
{
	[("nested/1-intro.md", "Text")],
	[("1-intro.md", "Text"), ("01-next.mdx", "Text")],
	[("1-intro.md", "Text"), ("2-intro.mdx", "Text")],
	[("1-intro.md", "Text"), ("fake.webp", "not a WebP")],
	[("1-intro.md", new string('a', 256 * 1024 + 1))],
	[("1-intro.md", " ")]
})
{
	using var invalid = CreateZip(files);
	try
	{
		await DocsCollectionArchive.ReadAsync(invalid, "Invalid", default);
		throw new InvalidOperationException("An invalid collection passed validation.");
	}
	catch (InvalidDataException) {}
}

Console.WriteLine("ZIP validation and ordering passed.");
if (args is [var input, var output])
{
	using var actual = File.OpenRead(input);
	var collection = await DocsCollectionArchive.ReadAsync(actual, "App Channels Docs", default);
	using var renderedInput = File.Create(output);
	await JsonSerializer.SerializeAsync(renderedInput, collection, JsonSerializerOptions.Web);
	Console.WriteLine($"Validated {collection.Pages.Length} pages and {collection.Images.Length} images.");
}

static MemoryStream CreateZip(params (string Name, string Content)[] files)
{
	var buffer = new MemoryStream();
	using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
	{
		foreach (var (name, content) in files)
		{
			using var stream = zip.CreateEntry(name).Open();
			stream.Write(Encoding.UTF8.GetBytes(content));
		}
	}
	buffer.Position = 0;
	return buffer;
}
