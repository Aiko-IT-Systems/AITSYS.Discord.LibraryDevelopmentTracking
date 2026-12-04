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

			ulong selectedGuildId = 0;
			if (guildId is not null && !TryGetAllowedGuild(guildId, guildIds, out selectedGuildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });

			context.Response.Headers.CacheControl = "no-store";
			var guilds = await Task.WhenAll(guildIds.Order().Select(async (id, index) => new
			{
				id = id.ToString(CultureInfo.InvariantCulture),
				name = await ResolveRegistryGuildNameAsync(discord, config, cache, id, index + 1, designPreview, token)
			}));
			var libraries = await db.Libraries.AsNoTracking().Where(item => item.IsActive).OrderBy(item => item.Name)
				.Select(item => new { item.Id, item.Name }).ToArrayAsync(token);
			var memberCache = designPreview || guildId is null ? null : GetAvailableMembers(discord, selectedGuildId);
			var visibleBotIds = memberCache?.Values.Where(member => member.IsBot)
				.Select(member => member.Id.ToString(CultureInfo.InvariantCulture)).ToArray();
			var bots = guildId is not null ? await registry.ListAsync(guildId, token, visibleBotIds,
				[.. guildIds.Select(id => id.ToString(CultureInfo.InvariantCulture))]) : [];
			var directory = designPreview || guildId is null
				? new RegistryPeople([], [])
				: ReadRegisteredPeople(discord, guildIds, selectedGuildId, bots);
			var registeredIds = bots.Select(bot => bot.BotId).ToArray();
			var currentIds = visibleBotIds ?? [];
			IQueryable<TestBotJoinEvidence> evidence = db.Set<TestBotJoinEvidence>().AsNoTracking()
				.Where(join => join.GuildId == guildId);
			var recentInstallerHints = designPreview || guildId is null ? [] : await evidence
				.Where(join => registeredIds.Contains(join.BotId)).ToArrayAsync(token);
			var suggestions = designPreview || guildId is null || currentIds.Length is 0 ? [] : await evidence
				.Where(join => currentIds.Contains(join.BotId) && !registeredIds.Contains(join.BotId))
				.OrderByDescending(join => join.JoinedAt).ThenBy(join => join.BotId).Take(100).ToArrayAsync(token);
			var suggestedPeople = memberCache is null ? [] : suggestions.Concat(recentInstallerHints)
				.SelectMany(join => new[] { join.BotId, join.InstallerId }).Distinct(StringComparer.Ordinal)
				.Select(id => memberCache.GetValueOrDefault(ulong.Parse(id, CultureInfo.InvariantCulture)))
				.OfType<DiscordMember>().Select(ToRegistryMember).ToArray();
			var people = directory.People.Concat(suggestedPeople).DistinctBy(person => person.Id).ToArray();
			return Results.Json(new { guilds, libraries, bots, people, directory.BotGuilds, suggestions, recentInstallerHints,
				importAvailable = !designPreview && guildId is not null });
		});

		app.MapGet("/api/admin/tracker/test-bots/members", async (HttpContext context, ActivityAuthService auth, string? guildId) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			if (!TryGetAllowedGuild(guildId, guildIds, out var selectedGuildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });

			var cache = designPreview ? null : GetAvailableMembers(discord, selectedGuildId);
			var cachedMembers = cache?.Values.ToArray() ?? [];
			var members = cachedMembers.Select(ToRegistryMember)
				.OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase)
				.ThenBy(member => member.Username, StringComparer.OrdinalIgnoreCase)
				.ThenBy(member => member.Id, StringComparer.Ordinal).ToArray();
			var botGuilds = ReadSuggestedBotLocations(discord, guildIds, selectedGuildId, cachedMembers);
			return Results.Json(new { members, available = cachedMembers.Length is not 0, botGuilds });
		});

		app.MapGet("/api/admin/tracker/test-bots/import", async (HttpContext context, ActivityAuthService auth,
			TestBotRegistryService registry, ILogger<TestBotRegistryService> logger, string? guildId, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Items[typeof(ActivitySession)] is not ActivitySession)
				return Results.Json(new { message = "Sign into Discord to import test bots." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!TryGetAllowedGuild(guildId, guildIds, out var selectedGuildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });
			if (designPreview || !discord.Guilds.TryGetValue(selectedGuildId, out var guild) || guild.IsUnavailable)
				return Results.Conflict(new { message = "The selected server’s members are unavailable." });

			try
			{
				var bots = await FetchImportsAsync(guild, token);
				var registered = (await registry.ReadRegisteredBotIdsAsync(bots.Select(bot => bot.Id).ToArray(),
					guildIds.Select(TestBotJoinDiscovery.FormatId).ToArray(), token)).ToHashSet(StringComparer.Ordinal);
				var missing = bots.Where(bot => !registered.Contains(bot.Id)).OrderBy(bot => bot.DisplayName, StringComparer.OrdinalIgnoreCase)
					.ThenBy(bot => bot.Username, StringComparer.OrdinalIgnoreCase).ThenBy(bot => bot.Id, StringComparer.Ordinal).ToArray();
				if (missing.Length > ImportLimit)
					return Results.Conflict(new { message = $"This server has more than {ImportLimit} missing bots. No entries were added." });
				return Results.Json(new { guildId, bots = missing });
			}
			catch (TestBotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Could not read the bot roster in guild {GuildId}.", selectedGuildId);
				return Results.Json(new { message = "Could not load the server’s bot roster. Try again later." }, statusCode: StatusCodes.Status502BadGateway);
			}
		});

		app.MapPost("/api/admin/tracker/test-bots/import", async (HttpContext context, ActivityAuthService auth,
			TestBotRegistryService registry, RegistryImportRequest request, ILogger<TestBotRegistryService> logger, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Sign into Discord to import test bots." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!TryGetAllowedGuild(request.GuildId, guildIds, out var selectedGuildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });
			if (request.BotIds is not { Length: > 0 and <= ImportLimit }
				|| request.BotIds.Any(id => !ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
					|| number is 0 || TestBotJoinDiscovery.FormatId(number) != id))
				return Results.BadRequest(new { message = "Choose valid bot accounts from the preview." });
			if (designPreview || !discord.Guilds.TryGetValue(selectedGuildId, out var guild) || guild.IsUnavailable)
				return Results.Conflict(new { message = "The selected server’s members are unavailable." });

			try
			{
				var bots = (await FetchImportsAsync(guild, token)).Select(bot => bot.Id).ToHashSet(StringComparer.Ordinal);
				var reviewed = request.BotIds.Distinct(StringComparer.Ordinal).ToArray();
				var eligible = reviewed.Where(bots.Contains).ToArray();
				var added = await registry.ImportMissingAsync(request.GuildId!, guildIds.Select(TestBotJoinDiscovery.FormatId).ToArray(),
					eligible, TestBotJoinDiscovery.FormatId(session.UserId), token);
				return Results.Json(new { added, skipped = reviewed.Length - added });
			}
			catch (TestBotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Could not import test bots for guild {GuildId}.", selectedGuildId);
				return Results.Json(new { message = "Could not complete the import. Refresh the registry before retrying." }, statusCode: StatusCodes.Status502BadGateway);
			}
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

	private const int ImportLimit = 2000;
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, byte> ActiveRosterReads = new();

	private static async Task<RegistryMember[]> FetchImportsAsync(DiscordGuild guild, CancellationToken token)
	{
		if (!ActiveRosterReads.TryAdd(guild.Id, 0))
			throw new TestBotRegistryException(409, "A roster fetch is already running for this server.");
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		try
		{
			var members = await guild.GetAllMembersAsync(timeout.Token);
			return members.Where(member => member.IsBot).DistinctBy(member => member.Id).Select(ToRegistryMember).ToArray();
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested)
		{
			throw new TestBotRegistryException(504, "The server roster took too long to load. Try again later.");
		}
		finally
		{
			ActiveRosterReads.TryRemove(guild.Id, out _);
		}
	}

	private sealed record RegistryImportRequest(string? GuildId, string[]? BotIds);

	private static IReadOnlyDictionary<ulong, DiscordMember>? GetAvailableMembers(DiscordClient discord, ulong guildId)
		=> discord.Guilds.TryGetValue(guildId, out var guild) && !guild.IsUnavailable ? guild.Members : null;

	private static RegistryMember ToRegistryMember(DiscordMember member)
		=> new(member.Id.ToString(CultureInfo.InvariantCulture), member.Username, member.DisplayName, member.AvatarHash, member.IsBot);

	private static Dictionary<string, List<string>> ReadSuggestedBotLocations(DiscordClient discord, IReadOnlySet<ulong> allowedGuilds,
		ulong selectedGuildId, IReadOnlyList<DiscordMember> selectedMembers)
	{
		var selectedBots = selectedMembers.Where(member => member.IsBot)
			.Select(member => (Value: member.Id, Id: member.Id.ToString(CultureInfo.InvariantCulture))).ToArray();
		var locations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		if (selectedBots.Length is 0)
			return locations;

		var selected = selectedGuildId.ToString(CultureInfo.InvariantCulture);
		foreach (var bot in selectedBots)
			locations.Add(bot.Id, [selected]);

		foreach (var guildId in allowedGuilds.Where(id => id != selectedGuildId).Order())
		{
			if (GetAvailableMembers(discord, guildId) is not { } members)
				continue;

			var guild = guildId.ToString(CultureInfo.InvariantCulture);
			foreach (var bot in selectedBots)
				if (members.TryGetValue(bot.Value, out var member) && member.IsBot)
					locations[bot.Id].Add(guild);
		}

		return locations;
	}

	private static RegistryPeople ReadRegisteredPeople(DiscordClient discord, IReadOnlySet<ulong> allowedGuilds,
		ulong selectedGuildId, IReadOnlyList<TestBotRegistryRow> bots)
	{
		var people = new Dictionary<string, RegistryMember>(StringComparer.Ordinal);
		var botGuilds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		if (bots.Count is 0)
			return new([], botGuilds);

		var botIds = bots.Select(bot => bot.BotId).ToHashSet(StringComparer.Ordinal);
		var relevantIds = botIds.Concat(bots.SelectMany(bot => bot.MaintainerIds)).Distinct(StringComparer.Ordinal)
			.Select(id => (Id: id, NumericId: ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0))
			.Where(account => account.NumericId is not 0).ToArray();

		// Prefer the nickname in the selected guild. A positive hit elsewhere is useful;
		// a miss is not proof of absence because guild caches can be incomplete.
		foreach (var guildId in allowedGuilds.OrderByDescending(id => id == selectedGuildId).ThenBy(id => id))
		{
			if (GetAvailableMembers(discord, guildId) is not { } members)
				continue;

			var guild = guildId.ToString(CultureInfo.InvariantCulture);
			foreach (var (id, numericId) in relevantIds)
			{
				if (!members.TryGetValue(numericId, out var member))
					continue;

				if (!people.ContainsKey(id))
					people.Add(id, ToRegistryMember(member));

				if (!member.IsBot || !botIds.Contains(id))
					continue;

				if (!botGuilds.TryGetValue(id, out var locations))
					botGuilds.Add(id, locations = []);
				locations.Add(guild);
			}
		}

		return new([.. people.Values], botGuilds);
	}

	private sealed record RegistryMember(string Id, string Username, string? DisplayName, string? AvatarHash, bool IsBot);
	private sealed record RegistryPeople(RegistryMember[] People, Dictionary<string, List<string>> BotGuilds);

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

	internal static async Task RecordBotJoinAsync(DiscordGuild? guild, DiscordMessage message, IReadOnlySet<ulong> allowedGuilds,
		IServiceScopeFactory? scopeFactory, ILogger logger, CancellationToken token)
	{
		if (scopeFactory is null || guild is null || !allowedGuilds.Contains(guild.Id)
			|| TestBotJoinDiscovery.Read(guild.Id, message) is not { } join)
			return;

		try
		{
			await using var scope = scopeFactory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			await TestBotJoinDiscovery.StoreAsync(db, join.GuildId, [join], token);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not record a test-bot join in guild {GuildId}.", guild.Id);
		}
	}

	private static bool TryGetAllowedGuild(string? value, IReadOnlySet<ulong> allowed, out ulong guildId)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out guildId)
			&& value == guildId.ToString(CultureInfo.InvariantCulture) && allowed.Contains(guildId);
}
