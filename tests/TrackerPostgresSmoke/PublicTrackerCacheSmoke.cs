// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Data.Common;
using System.Net;
using System.Reflection;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Npgsql;

using StackExchange.Redis;

internal static class PublicTrackerCacheSmoke
{
	internal static async Task VerifyAsync(TrackerDbContext setup, string connectionString, int redisPort, CancellationToken token)
	{
		using var mediaFixture = new TrackerLifecycleHttpSmoke.MediaFixture();
		const string markdown = "A **bold** update with [docs](https://example.com/hidden-url) and `inline code`. &amp; more.";
		const string plain = "A bold update with docs and inline code. & more.";
		var feature = new TrackedFeature { Key = "public-cache-smoke", Title = "Original public title", Description = markdown, IsActive = true, IsPublic = true };
		var media = new TrackedFeatureMedia
		{
			Feature = feature,
			Description = "Public fixture attachment",
			ContentType = "image/png",
			StorageKey = await mediaFixture.CreateFileAsync(token),
			IsPublic = true
		};
		setup.Add(media);
		setup.Implementations.AddRange(
			new FeatureImplementation
			{
				Feature = feature,
				Library = new TrackedLibrary { Key = "public-count-a", Name = "Public Count A", Language = "C#" },
				Status = ImplementationStatus.InProgress
			},
			new FeatureImplementation
			{
				Feature = feature,
				Library = new TrackedLibrary { Key = "public-count-b", Name = "Public Count B", Language = "c#" },
				Status = ImplementationStatus.InProgress
			},
			new FeatureImplementation
			{
				Feature = feature,
				Library = new TrackedLibrary { Key = "public-count-c", Name = "Public Count C", Language = "Python" },
				Status = ImplementationStatus.Released
			});
		setup.Add(new TrackedFeature { Key = "private-cache-smoke", Title = "Private fixture title", Description = "**Not public**", IsActive = true });
		await setup.SaveChangesAsync(token);

		var reader = new NpgsqlConnectionStringBuilder(connectionString) { Options = "-c role=tracker_public", Pooling = true };
		await using (var probe = new NpgsqlConnection(reader.ConnectionString))
		{
			await probe.OpenAsync(token);
			await using var command = new NpgsqlCommand("""SELECT current_user = 'tracker_public' AND NOT has_table_privilege('public."Features"', 'SELECT')""", probe);
			Expect(await command.ExecuteScalarAsync(token) is true, "the public reader has no direct access to private tracker tables");
		}

		var commands = new QueryCounter();
		var redis = $"127.0.0.1:{redisPort}";
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		using var discord = new DiscordClient(new DiscordConfiguration
		{
			Token = "tracker-smoke",
			Diagnostics = { UpdateChecks = new() { Disabled = true } },
			Telemetry = { EnableSentry = false }
		});
		builder.Services.AddSingleton(discord);
		builder.Services.AddSingleton(mediaFixture.Store);
		builder.Services.AddStackExchangeRedisCache(options =>
		{
			options.Configuration = $"{redis},asyncTimeout=500,syncTimeout=500,abortConnect=false";
			options.InstanceName = $"tracker-smoke:{Guid.NewGuid():N}:";
		});
		builder.Services.AddSingleton<TrackerReadCache>();
		builder.Services.AddSingleton<TrackerUpdates>();
		builder.Services.AddDbContext<PublicTrackerDbContext>(options => options.UseNpgsql(reader.ConnectionString).AddInterceptors(commands));
		builder.Services.AddScoped<PublicTrackerService>();
		await using var app = builder.Build();
		PublicSiteRoutes.MapEndpoints(app);
		await app.StartAsync(token);
		using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

		const string summary = "/api/v1/public/trackers";
		const string details = summary + "/public-cache-smoke";
		var attachment = $"{details}/media/{media.Id:D}";
		var initialSummary = await http.GetStringAsync(summary, token);
		Expect(commands.CatalogueSql is { } overviewSql
			&& !overviewSql.Contains("\"PullRequestLink\"", StringComparison.Ordinal)
			&& !overviewSql.Contains("\"RepositoryUrl\"", StringComparison.Ordinal)
			&& !overviewSql.Contains("\"CommitUrl\"", StringComparison.Ordinal)
			&& !overviewSql.Contains("\"Version\"", StringComparison.Ordinal),
			"the cold public overview reads only summary columns, not library details");
		using var catalogue = JsonDocument.Parse(initialSummary);
		var summaryFeature = catalogue.RootElement.GetProperty("features").EnumerateArray().Single(item => item.GetProperty("key").GetString() == feature.Key);
		Expect(summaryFeature.GetProperty("description").GetString() == plain && !summaryFeature.TryGetProperty("description_markdown", out _), "the public catalogue returns only plain description text");
		var stats = catalogue.RootElement.GetProperty("stats").EnumerateArray().Single(item => item.GetProperty("key").GetString() == feature.Key);
		var statuses = stats.GetProperty("statusCounts").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("count").GetInt32());
		Expect(summaryFeature.GetProperty("libraryCount").GetInt32() is 3 && statuses.Count is 5
			&& statuses["InProgress"] is 2 && statuses["Released"] is 1 && statuses["NotStarted"] is 0,
			"the public overview keeps one count per status, including zeros");
		var languages = stats.GetProperty("languageBreakdown").EnumerateArray().ToArray();
		Expect(languages.Length is 2 && languages[0].GetProperty("language").GetString() == "C#"
			&& languages[0].GetProperty("statusCounts").GetProperty("InProgress").GetInt32() is 2
			&& languages[0].GetProperty("statusCounts").GetProperty("Released").GetInt32() is 0
			&& languages[1].GetProperty("language").GetString() == "Python"
			&& languages[1].GetProperty("statusCounts").GetProperty("Released").GetInt32() is 1,
			"the public overview merges language casing and preserves independent counts and order");
		foreach (var legacy in new[] { "/public/api/summary", "/public/api/stats", "/api/v1/trackers", "/api/v1/public/trackers/stats" })
		{
			using var obsolete = await http.GetAsync(legacy, token);
			Expect(obsolete.StatusCode is HttpStatusCode.NotFound, "retired public API paths no longer resolve");
		}
		Expect(initialSummary.Contains(feature.Key, StringComparison.Ordinal) && !initialSummary.Contains("private-cache-smoke", StringComparison.Ordinal),
			"the public summary excludes private trackers");
		var initialDetails = await http.GetStringAsync(details, token);
		Expect(initialDetails.Contains(media.Description, StringComparison.Ordinal), "public detail includes public attachment");
		using var detail = JsonDocument.Parse(initialDetails);
		Expect(detail.RootElement.GetProperty("description").GetString() == plain, "public detail returns the same plain description text");
		Expect(detail.RootElement.GetProperty("description_markdown").GetString() == markdown, "public detail returns the original Markdown as a separate field");
		using var privateDetail = await http.GetAsync(summary + "/private-cache-smoke", token);
		Expect(privateDetail.StatusCode is HttpStatusCode.NotFound, "private tracker Markdown is not accessible");
		Expect(await setup.Features.AsNoTracking().Where(row => row.Id == feature.Id).Select(row => row.Description).SingleAsync(token) == markdown,
			"public projection never overwrites the stored Markdown");
		Expect((await http.GetByteArrayAsync(attachment, token)).SequenceEqual(new byte[] { 1, 2, 3 }), "public media serves the expected file");

		var projected = commands.ProjectionReads;
		var checks = commands.TotalReads;
		var warmed = await Task.WhenAll(new[] { summary, summary, details, attachment }
			.Select(path => http.GetAsync(path, token)));
		foreach (var response in warmed)
		{
			using var warm = response;
			Expect(warm.IsSuccessStatusCode, "warm catalogue, details, and media remain available");
			if (warm.RequestMessage!.RequestUri!.AbsolutePath == details)
			{
				using var warmDetail = JsonDocument.Parse(await warm.Content.ReadAsStringAsync(token));
				Expect(warmDetail.RootElement.GetProperty("description_markdown").GetString() == markdown, "Redis hits preserve the original Markdown");
			}
		}
		Expect(commands.ProjectionReads == projected && commands.TotalReads == checks + 4, "warm endpoints use only one publication check and no data queries per request");

		feature.Title = "Updated public title";
		feature.Description = "Updated with **bold**.";
		await setup.SaveChangesAsync(token);
		var publish = typeof(TrackerUpdates).GetMethod("PublishAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
		await (Task)publish.Invoke(app.Services.GetRequiredService<TrackerUpdates>(), null)!;
		using var updated = JsonDocument.Parse(await http.GetStringAsync(details, token));
		Expect(updated.RootElement.GetProperty("title").GetString() == feature.Title
			&& updated.RootElement.GetProperty("description").GetString() == "Updated with bold."
			&& updated.RootElement.GetProperty("description_markdown").GetString() == feature.Description, "an application update invalidates Redis and refreshes both description formats");
		_ = await http.GetByteArrayAsync(attachment, token);
		media.IsPublic = false;
		await setup.SaveChangesAsync(token); // Deliberately do not publish a Redis invalidation.
		Expect(!(await http.GetStringAsync(details, token)).Contains(media.Description, StringComparison.Ordinal)
			&& (await http.GetAsync(attachment, token)).StatusCode is HttpStatusCode.NotFound, "revoked attachments disappear even without Redis invalidation");
		_ = await http.GetStringAsync(summary, token);
		feature.IsPublic = false;
		await setup.SaveChangesAsync(token);
		Expect(!(await http.GetStringAsync(summary, token)).Contains(feature.Key, StringComparison.Ordinal)
			&& (await http.GetAsync(details, token)).StatusCode is HttpStatusCode.NotFound, "unpublished trackers disappear even without Redis invalidation");

		checks = commands.TotalReads;
		using var redisAdmin = await ConnectionMultiplexer.ConnectAsync($"{redis},allowAdmin=true");
		await redisAdmin.GetDatabase().ExecuteAsync("CLIENT", "PAUSE", "2500", "ALL");
		var unavailable = await Task.WhenAll(new[] { summary, details, attachment }.Select(path => http.GetAsync(path, token)));
		foreach (var response in unavailable)
		{
			using var failure = response;
			Expect(failure.StatusCode is HttpStatusCode.ServiceUnavailable
				&& (await failure.Content.ReadAsByteArrayAsync(token)).Length is 0, $"Redis outage returns an empty 503 (got {failure.StatusCode})");
		}
		Expect(commands.TotalReads == checks, "outage does not fall back to PostgreSQL");
		await redisAdmin.GetDatabase().ExecuteAsync("CLIENT", "UNPAUSE");
		Expect((await http.GetAsync(summary, token)).IsSuccessStatusCode, "public API recovers when Redis returns");
		Console.WriteLine("Passed: public Redis hits, refresh, revocation, and outage without database fallback.");
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException($"Failed: {message}.");
	}

	private sealed class QueryCounter : DbCommandInterceptor
	{
		private int _totalReads;
		private int _projectionReads;

		internal int TotalReads => Volatile.Read(ref this._totalReads);
		internal int ProjectionReads => Volatile.Read(ref this._projectionReads);
		internal string? CatalogueSql { get; private set; }

		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			Interlocked.Increment(ref this._totalReads);
			if (command.CommandText.Contains("public_feature_catalog", StringComparison.Ordinal))
				this.CatalogueSql = command.CommandText;
			if (!command.CommandText.Contains("public_tracker_cache_revision", StringComparison.Ordinal))
				Interlocked.Increment(ref this._projectionReads);

			return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
		}
	}
}

