// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityDocsRoutes
{
	private static readonly DateOnly DocsReworkDate = new(2026, 2, 10);
	private static readonly Regex CommitLink = new(@"/commit/([a-f0-9]{7,40})(?:[/?#]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
	private sealed record ReaderPolicy(string[] Enabled, string[] Disabled);
	private const long MaxBundleSize = 16 * 1024 * 1024;
	private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
	{
		Timeout = TimeSpan.FromMinutes(3)
	};

	internal static void Map(WebApplication app,
		Func<HttpContext, ActivityAuthService, Task<bool>> canReadDocs,
		Func<HttpContext, ActivityAuthService, Task<bool>> canReadAdmin,
		Func<HttpContext, ActivityAuthService, Task<bool>> canManageTrackers)
	{
		if (!TryGetService(out var service, out var secret))
			return;

		var gitDocs = Environment.GetEnvironmentVariable("TRACKER_DOCS_COLLECTIONS_ONLY") != "1";
		app.MapGet(ApiV1.Activity + "/docs/availability", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			var settings = await GetCollectionSettingsAsync(context, auth, database, token);
			var read = settings is not null
				? await CanReadCollectionAsync(context, auth, settings, token)
				: gitDocs && await canReadDocs(context, auth);
			var manage = await canReadAdmin(context, auth);
			return Results.Json(new { read, manage, bundles = manage && gitDocs, collectionId = read ? settings?.DocsCollectionId : null });
		});

		var docs = app.MapGroup(ApiV1.Activity + "/docs");
		docs.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, CancellationToken token) =>
		{
			var settings = await GetCollectionSettingsAsync(context, auth, database, token);
			if (settings?.DocsCollectionId is { } collection)
			{
				if (!await CanReadCollectionAsync(context, auth, settings, token))
					return Results.Json(new { message = "You need this server’s User role to read its Docs collection." }, statusCode: StatusCodes.Status403Forbidden);
				return await ForwardAsync(context, service, secret, HttpMethod.Get, "/collections/" + collection.ToString("N"), token);
			}
			if (!await canReadDocs(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (!gitDocs)
				return Results.NotFound(new { message = "No Docs collection is selected." });
			return await ForwardAsync(context, service, secret, HttpMethod.Post, "/reader/docs", token, await LoadReaderPolicyAsync(database, token));
		});
		docs.MapGet("/change", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, string sha, string? head, CancellationToken token) =>
		{
			if (!await canReadDocs(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (!gitDocs || await GetCollectionSettingsAsync(context, auth, database, token) is not null)
				return Results.NotFound(new { message = "Documentation collections do not include Git diffs." });
			var query = QueryString.Create("sha", sha);
			if (head is not null) query = query.Add("head", head);
			return await ForwardAsync(context, service, secret, HttpMethod.Post, "/reader/change" + query, token, await LoadReaderPolicyAsync(database, token));
		});

		docs.MapGet("/collections/{id:guid}/assets/{name}", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, Guid id, string name, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "private, no-store";
			var settings = await GetCollectionSettingsAsync(context, auth, database, token);
			if (settings?.DocsCollectionId != id
				|| !DocsCollectionArchive.ImageFile().IsMatch(name)
				|| !await CanReadCollectionAsync(context, auth, settings, token))
				return Results.NotFound();

			try
			{
				using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(service, $"/collections/{id:N}/assets/{name}"));
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
				using var response = await Client.SendAsync(request, token);
				if (!response.IsSuccessStatusCode)
					return Results.NotFound();
				var type = response.Content.Headers.ContentType?.MediaType;
				if (type is not ("image/webp" or "image/png" or "image/jpeg" or "image/gif"))
					return Results.NotFound();
				context.Response.Headers.XContentTypeOptions = "nosniff";
				context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
				return Results.File(await response.Content.ReadAsByteArrayAsync(token), type);
			}
			catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
			{
				return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
			}
		});

		var collections = app.MapGroup(ApiV1.Admin + "/docs-collections");
		collections.MapGet("/", async (HttpContext context, ActivityAuthService auth, CancellationToken token) =>
			await canReadAdmin(context, auth)
				? await ForwardAsync(context, service, secret, HttpMethod.Get, "/collections", token)
				: Results.StatusCode(StatusCodes.Status403Forbidden));
		collections.MapPost("/", async (HttpContext context, ActivityAuthService auth, string? name, CancellationToken token) =>
			await canManageTrackers(context, auth)
				? await SaveCollectionAsync(context, service, secret, HttpMethod.Post, "/collections", name, token)
				: Results.StatusCode(StatusCodes.Status403Forbidden));
		collections.MapPut("/{id:guid}", async (HttpContext context, ActivityAuthService auth, Guid id, string? name, CancellationToken token) =>
			await canManageTrackers(context, auth)
				? await SaveCollectionAsync(context, service, secret, HttpMethod.Put, $"/collections/{id:N}", name, token)
				: Results.StatusCode(StatusCodes.Status403Forbidden));
		collections.MapDelete("/{id:guid}", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, Guid id, CancellationToken token) =>
		{
			if (!await canManageTrackers(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Request.Headers["X-Tracker-Docs-Upload"] != "1")
				return Results.BadRequest(new { message = "Confirm which Docs collection to delete." });

			await using var guard = await database.BeginDocsSelectionWriteAsync(token);
			if (await database.Set<GuildRoleSettings>().AnyAsync(row => row.DocsCollectionId == id, token))
				return Results.Conflict(new { message = "This collection is assigned to a server. Remove it under Servers → Activity before deleting it." });

			return await ForwardAsync(context, service, secret, HttpMethod.Delete, $"/collections/{id:N}", token);
		});

		if (!gitDocs)
			return;

		var admin = app.MapGroup(ApiV1.Admin + "/docs-bundles");
		admin.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext database, CancellationToken token) =>
		{
			if (!await canReadAdmin(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			var query = QueryString.Create(context.Request.Query["sha"].Take(101).Select(sha => new KeyValuePair<string, string?>("sha", sha)));
			return await ForwardAsync(context, service, secret, HttpMethod.Post, "/reader/history" + query, token, await LoadReaderPolicyAsync(database, token));
		});
		admin.MapPost("/", async (HttpContext context, ActivityAuthService auth, CancellationToken token) =>
		{
			if (!await canManageTrackers(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Request.Headers["X-Tracker-Docs-Upload"] != "1" || context.Request.ContentType != "application/octet-stream")
				return Results.BadRequest(new { message = "Select a Git bundle to upload." });
			if (context.Request.ContentLength is not (>= 1 and <= MaxBundleSize))
				return Results.Json(new { message = "Choose a bundle up to 16 MiB." }, statusCode: StatusCodes.Status413PayloadTooLarge);
			return await ForwardAsync(context, service, secret, HttpMethod.Post, "/upload", token);
		});
	}

	private static async Task<IResult> SaveCollectionAsync(HttpContext context, Uri service, string secret, HttpMethod method, string path, string? name, CancellationToken token)
	{
		if (context.Request.Headers["X-Tracker-Docs-Upload"] != "1" || context.Request.ContentType != "application/octet-stream"
			|| string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100)
			return Results.BadRequest(new { message = "Enter a collection name and select a ZIP file." });
		if (context.Request.ContentLength is not (>= 1 and <= DocsCollectionArchive.MaxUploadSize))
			return Results.Json(new { message = "Choose a ZIP file up to 16 MiB." }, statusCode: StatusCodes.Status413PayloadTooLarge);
		try
		{
			var content = await DocsCollectionArchive.ReadAsync(context.Request.Body, name.Trim(), token);
			return await ForwardAsync(context, service, secret, method, path, token, content: JsonContent.Create(content));
		}
		catch (InvalidDataException error)
		{
			return Results.BadRequest(new { message = error.Message });
		}
		catch (Exception error) when (error is NotSupportedException or DecoderFallbackException)
		{
			return Results.BadRequest(new { message = "Choose a supported ZIP archive with UTF-8 Markdown pages." });
		}
	}

	private static bool TryGetService(out Uri service, out string secret)
	{
		secret = Environment.GetEnvironmentVariable("TRACKER_DOCS_SECRET") ?? string.Empty;
		if (Uri.TryCreate(Environment.GetEnvironmentVariable("TRACKER_DOCS_SERVICE_URL"), UriKind.Absolute, out var uri)
			&& uri.Scheme is "http" or "https" && secret.Length >= 24)
		{
			service = uri;
			return true;
		}
		service = null!;
		return false;
	}

	private static async Task<GuildRoleSettings?> GetCollectionSettingsAsync(HttpContext context, ActivityAuthService auth, TrackerDbContext db, CancellationToken token)
		=> context.Items[typeof(ActivitySession)] is ActivitySession session
			&& auth.GetDocsSettingsGuild(session, context.Features.Get<DiscordProxyLaunch>()) is { } guild
			&& await GuildRoleSettings.FindAsync(db, guild, token) is { DocsCollectionId: not null } settings
			? settings
			: null;

	private static async Task<bool> CanReadCollectionAsync(HttpContext context, ActivityAuthService auth, GuildRoleSettings settings, CancellationToken token)
		=> context.Items[typeof(ActivitySession)] is ActivitySession session
			&& await auth.CanReadDocsCollectionAsync(session, settings, token);

	internal static async Task<bool> CollectionExistsAsync(Guid id, CancellationToken token)
	{
		if (!TryGetService(out var service, out var secret))
			return false;
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(service, $"/collections/{id:N}/metadata"));
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
			using var response = await Client.SendAsync(request, token);
			return response.IsSuccessStatusCode;
		}
		catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
		{
			return false;
		}
	}

	private static async Task<ReaderPolicy> LoadReaderPolicyAsync(TrackerDbContext database, CancellationToken token)
	{
		var references = await database.FeatureReferences.AsNoTracking()
			.Where(reference => reference.Kind == FeatureReferenceKind.GremlinDocumentationCommit
				&& (reference.Feature.DiscordReleaseDate == null || reference.Feature.DiscordReleaseDate >= DocsReworkDate))
			.Select(reference => new { reference.Feature.IsActive, reference.Url })
			.ToArrayAsync(token);
		var links = references.Select(reference => (reference.IsActive, Match: CommitLink.Match(reference.Url)))
			.Where(reference => reference.Match.Success)
			.Select(reference => (reference.IsActive, Sha: reference.Match.Groups[1].Value.ToLowerInvariant()))
			.ToArray();
		return new(
			[.. links.Where(link => link.IsActive).Select(link => link.Sha).Distinct().Order(StringComparer.Ordinal)],
			[.. links.Where(link => !link.IsActive).Select(link => link.Sha).Distinct().Order(StringComparer.Ordinal)]);
	}

	private static async Task<IResult> ForwardAsync(HttpContext context, Uri service, string secret, HttpMethod method, string path, CancellationToken token, ReaderPolicy? policy = null, HttpContent? content = null)
	{
		context.Response.Headers.CacheControl = "no-store";
		using var request = new HttpRequestMessage(method, new Uri(service, path));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
		if (content is not null)
			request.Content = content;
		else if (policy is not null)
			request.Content = JsonContent.Create(policy);
		else if (method == HttpMethod.Post)
		{
			request.Content = new StreamContent(context.Request.Body);
			request.Content.Headers.ContentLength = context.Request.ContentLength;
			request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
		}

		try
		{
			using var response = await Client.SendAsync(request, token);
			return Results.Content(await response.Content.ReadAsStringAsync(token), "application/json", statusCode: (int)response.StatusCode);
		}
		catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
		{
			return Results.Json(new { message = "The Docs repository is unavailable. Try again shortly." }, statusCode: StatusCodes.Status503ServiceUnavailable);
		}
	}
}
