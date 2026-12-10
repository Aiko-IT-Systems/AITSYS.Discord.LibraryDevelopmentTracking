// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net.Http;
using System.Net.Http.Headers;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityDocsRoutes
{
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
		if (!Uri.TryCreate(Environment.GetEnvironmentVariable("TRACKER_DOCS_SERVICE_URL"), UriKind.Absolute, out var service)
			|| service.Scheme is not ("http" or "https")
			|| Environment.GetEnvironmentVariable("TRACKER_DOCS_SECRET") is not { Length: >= 24 } secret)
			return;

		app.MapGet(ApiV1.Activity + "/docs/availability", async (HttpContext context, ActivityAuthService auth) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(new { read = await canReadDocs(context, auth), manage = await canReadAdmin(context, auth) });
		});

		var docs = app.MapGroup(ApiV1.Activity + "/docs");
		docs.MapGet("/", async (HttpContext context, ActivityAuthService auth, CancellationToken token) =>
		{
			if (!await canReadDocs(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			return await ForwardAsync(context, service, secret, HttpMethod.Get, "/docs", token);
		});
		docs.MapGet("/change", async (HttpContext context, ActivityAuthService auth, string sha, string? head, CancellationToken token) =>
		{
			if (!await canReadDocs(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			var query = QueryString.Create("sha", sha);
			if (head is not null) query = query.Add("head", head);
			return await ForwardAsync(context, service, secret, HttpMethod.Get, "/change" + query, token);
		});

		var admin = app.MapGroup(ApiV1.Admin + "/docs-bundles");
		admin.MapGet("/", async (HttpContext context, ActivityAuthService auth, CancellationToken token) =>
		{
			if (!await canReadAdmin(context, auth)) return Results.StatusCode(StatusCodes.Status403Forbidden);
			var query = QueryString.Create(context.Request.Query["sha"].Take(101).Select(sha => new KeyValuePair<string, string?>("sha", sha)));
			return await ForwardAsync(context, service, secret, HttpMethod.Get, "/history" + query, token);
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

	private static async Task<IResult> ForwardAsync(HttpContext context, Uri service, string secret, HttpMethod method, string path, CancellationToken token)
	{
		context.Response.Headers.CacheControl = "no-store";
		using var request = new HttpRequestMessage(method, new Uri(service, path));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
		if (method == HttpMethod.Post)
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
