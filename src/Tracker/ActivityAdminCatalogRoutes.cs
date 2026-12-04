// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class ActivityAdminCatalogRoutes
{
	internal static IReadOnlySet<ulong> GetRegistryGuilds(DiscordConfig config)
		=> (config.DiscordGuilds ?? []).Prepend(config.DiscordGuild).Where(id => id is not 0).ToHashSet();

	private static async Task<string> ResolveRegistryGuildNameAsync(DiscordClient discord, DiscordConfig config, IMemoryCache cache,
		ulong id, int position, bool designPreview, CancellationToken token)
	{
		if (!designPreview && discord.Guilds.TryGetValue(id, out var guild) && !string.IsNullOrWhiteSpace(guild.Name))
			return guild.Name;

		var configured = config.GuildNames?.GetValueOrDefault(id)?.Trim();
		var fallback = string.IsNullOrEmpty(configured) ? $"Server {position}" : configured;
		if (designPreview)
			return fallback;

		var cacheKey = ("registry-guild-name", id);
		if (cache.TryGetValue(cacheKey, out string? cached))
			return cached ?? fallback;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(3));
		try
		{
			var name = (await discord.GetGuildAsync(id, cancellationToken: timeout.Token)).Name;
			if (!string.IsNullOrWhiteSpace(name))
				return cache.Set(cacheKey, name, TimeSpan.FromMinutes(5));
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException
			|| ex is OperationCanceledException && !token.IsCancellationRequested)
		{
			// The registry remains available if Discord cannot supply a name.
		}

		cache.Set<string?>(cacheKey, null, TimeSpan.FromSeconds(30));
		return fallback;
	}

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize)
	{
		var guildIds = GetRegistryGuilds(config);

		app.MapGet("/api/admin/tracker/libraries", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			string? search, bool? active, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await ActivityLibraryManagement.ReadAsync(db, search, active, token));
		});

		app.MapGet("/api/admin/tracker/libraries/{id:guid}/usage", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, Guid id, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			try
			{
				return Results.Json(await ActivityLibraryManagement.ReadUsageAsync(db, id, token));
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});

		app.MapPost("/api/admin/tracker/libraries", async (HttpContext context, ActivityAuthService auth, TrackerService tracker,
			ActivityLibraryManagement.CreateRequest request, ILogger<TrackerService> logger, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.CreateAsync(tracker, request, checked((long)(session?.UserId ?? 0)),
					session?.Username ?? "Local development", designPreview, token), statusCode: StatusCodes.Status201Created);
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not OperationCanceledException
				&& (ex is not DbUpdateException dbException || !DiscordBot.IsTrackerWriteConflict(dbException)))
			{
				logger.LogError(ex, "Activity library creation failed.");
				return Results.Problem("Could not add that library. Verify the GitHub repository is accessible and try again.");
			}
		});

		app.MapPut("/api/admin/tracker/libraries/{id:guid}", async (HttpContext context, ActivityAuthService auth, TrackerService tracker,
			Guid id, ActivityLibraryManagement.EditRequest request, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.EditAsync(tracker, id, request, config.LibraryRoleMapping ?? [],
					checked((long)(session?.UserId ?? 0)), session?.Username ?? "Local development", token));
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException)
			{
				return Results.Conflict(new { message = "Library settings changed. Reload the library and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		});

		app.MapPost("/api/admin/tracker/libraries/{id:guid}/archive", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			TrackerService tracker, Guid id, ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.ArchiveAsync(db, tracker, id, request, checked((long)(session?.UserId ?? 0)),
					session?.Username ?? "Local development", token));
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException)
			{
				return Results.Conflict(new { message = "Library settings or tracker usage changed. Open a fresh archive preview and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		});

		app.MapPost("/api/admin/tracker/libraries/{id:guid}/restore", (HttpContext context, ActivityAuthService auth,
			TrackerService tracker, Guid id, ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
			ChangeArchivedLibraryAsync(context, auth, tracker, id, request, delete: false, token));

		app.MapDelete("/api/admin/tracker/libraries/{id:guid}", (HttpContext context, ActivityAuthService auth,
			TrackerService tracker, Guid id, [FromBody] ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
			ChangeArchivedLibraryAsync(context, auth, tracker, id, request, delete: true, token));

		async Task<IResult> ChangeArchivedLibraryAsync(HttpContext context, ActivityAuthService auth, TrackerService tracker,
			Guid id, ActivityLibraryManagement.ArchiveRequest request, bool delete, CancellationToken token)
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.ChangeArchivedAsync(tracker, id, request, delete,
					checked((long)(session?.UserId ?? 0)), session?.Username ?? "Local development", token));
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException)
			{
				return Results.Conflict(new { message = "Library settings or tracker usage changed. Open a fresh confirmation and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		}

		app.MapGet("/api/admin/tracker/test-bots", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			TestBotRegistryService registry, IMemoryCache cache, string? guildId, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			if (guildId is not null && !TryGetAllowedGuild(guildId, guildIds, out _))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });

			context.Response.Headers.CacheControl = "no-store";
			var guilds = await Task.WhenAll(guildIds.Order().Select(async (id, index) => new
			{
				id = id.ToString(CultureInfo.InvariantCulture),
				name = await ResolveRegistryGuildNameAsync(discord, config, cache, id, index + 1, designPreview, token)
			}));
			var libraries = await db.Libraries.AsNoTracking().Where(item => item.IsActive).OrderBy(item => item.Name)
				.Select(item => new { item.Id, item.Name }).ToArrayAsync(token);
			var bots = guildId is not null ? await registry.ListAsync(guildId, token) : [];
			return Results.Json(new { guilds, libraries, bots });
		});

		app.MapPost("/api/admin/tracker/test-bots", async (HttpContext context, ActivityAuthService auth,
			TestBotRegistryService registry, TestBotRegistryMutation request, ILogger<TestBotRegistryService> logger, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Sign into Discord to change the bot registry." }, statusCode: StatusCodes.Status401Unauthorized);

			if (!TryGetAllowedGuild(request.GuildId, guildIds, out var guildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });

			try
			{
				var row = await registry.MutateAsync(request, session.UserId.ToString(CultureInfo.InvariantCulture), token);
				if (!designPreview && row.RetiredAt is null && discord.Guilds.TryGetValue(guildId, out var guild)
					&& ulong.TryParse(row.BotId, NumberStyles.None, CultureInfo.InvariantCulture, out var botId)
					&& guild.Members.TryGetValue(botId, out var member) && member.IsBot)
				{
					try
					{
						_ = await registry.RecordObservedAsync(request.GuildId!, [row.BotId], token);
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						logger.LogWarning(ex, "Could not record a cached test-bot observation after a registry update.");
					}
				}
				return Results.Json(row);
			}
			catch (TestBotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
		});
	}

	internal static async Task RecordCachedBotsAsync(DiscordGuild guild, IServiceScopeFactory? scopeFactory, DiscordConfig config, ILogger logger, CancellationToken token)
	{
		if (scopeFactory is null || !GetRegistryGuilds(config).Contains(guild.Id))
			return;

		var botIds = guild.Members.Values.Where(member => member.IsBot).Select(member => member.Id.ToString(CultureInfo.InvariantCulture)).ToArray();
		if (botIds.Length is 0)
			return;

		try
		{
			await using var scope = scopeFactory.CreateAsyncScope();
			var registry = scope.ServiceProvider.GetRequiredService<TestBotRegistryService>();
			await registry.RecordObservedAsync(guild.Id.ToString(CultureInfo.InvariantCulture), botIds, token);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not record cached test-bot observations.");
		}
	}

	private static bool TryGetAllowedGuild(string? value, IReadOnlySet<ulong> allowed, out ulong guildId)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out guildId)
			&& value == guildId.ToString(CultureInfo.InvariantCulture) && allowed.Contains(guildId);
}
