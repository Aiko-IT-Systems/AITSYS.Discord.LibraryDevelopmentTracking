// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Net.Http;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using static AITSYS.Discord.LibraryDevelopmentTracking.Helpers.TrackerHttpResults;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityTestBotSelfService
{
	private const int MaxReadUpdateIds = 100;
	private const long RosterAssignmentLock = 6983950242685933741L;
	private const string PreviewClaimBot = "900000000000000101";
	private const string PreviewRemovalBot = "900000000000000102";
	private static readonly SemaphoreSlim s_visibilityLookups = new(4, 4);
	private static readonly TimeSpan s_requestCooldown = TimeSpan.FromMinutes(1);
	private static readonly HttpClient s_publicApplicationRpc = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
	{
		BaseAddress = new Uri("https://discord.com/api/v10/"),
		MaxResponseContentBufferSize = 64 * 1024
	};

	internal sealed record RegistrationVisibility(bool? BotPublic, string? AppChannelStatus);
	private static readonly RegistrationVisibility s_unknownVisibility = new(null, null);

	private static async Task<RegistrationVisibility> ReadPublicRegistrationVisibilityAsync(ulong application, CancellationToken token)
	{
		try
		{
			using var response = await s_publicApplicationRpc.GetAsync($"applications/{DiscordSnowflake.Format(application)}/rpc", token);
			if (!response.IsSuccessStatusCode)
				return s_unknownVisibility;
			using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
			return ParseRegistrationVisibility(json.RootElement, application);
		}
		catch (Exception ex) when (ex is HttpRequestException or JsonException)
		{
			return s_unknownVisibility;
		}
	}

	internal static RegistrationVisibility ParseRegistrationVisibility(JsonElement payload, ulong application)
	{
		if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("id", out var id)
			|| id.ValueKind != JsonValueKind.String || id.GetString() != DiscordSnowflake.Format(application))
			return s_unknownVisibility;
		bool? botPublic = payload.TryGetProperty("bot_public", out var visibility) && visibility.ValueKind is JsonValueKind.True or JsonValueKind.False
			? visibility.GetBoolean() : null;
		if (!payload.TryGetProperty("embedded_surfaces", out var surfaces) || surfaces.ValueKind != JsonValueKind.Array)
			return new(botPublic, null);
		// RPC currently reports 0 for Activities and 1 for App Channels. Unknown values do not imply lack of support.
		var values = new HashSet<int>();
		foreach (var value in surfaces.EnumerateArray())
		{
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var surface))
				return new(botPublic, null);
			values.Add(surface);
		}
		return new(botPublic, values.Contains(1) ? "enabled" : values.SetEquals([0]) ? "activity-only" : values.Count is 0 ? "not-embedded" : null);
	}

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorizeAdmin, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		var notifications = BotRequestNotifications.Create(config, designPreview, discord);
		var configured = BotRegistryRoutes.GetRegistryGuilds(config);
		var ids = configured.Select(DiscordSnowflake.Format).ToArray();
		var members = app.MapGroup(ApiV1.Activity + "/testing/bots");
		members.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			GuildAppIntegrations integrations, GuildEmbeddedApps embeddedApps, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			var localPreview = designPreview && auth.IsDesignModeActive;
			var userId = session?.UserId.ToString(CultureInfo.InvariantCulture);
			if (userId is null)
				return Results.Json(new { guilds = Array.Empty<object>(), claims = Array.Empty<object>(), requests = Array.Empty<object>() });

			var settings = (await GuildRoleSettings.ListAsync(db, config, token)).Where(row => row.TestBotsEnabled)
				.ToDictionary(row => row.GuildId, StringComparer.Ordinal);
			var available = (session?.GuildIds ?? []).Where(configured.Contains).Distinct()
				.Select(id => discord.Guilds.GetValueOrDefault(id)).OfType<DiscordGuild>()
				.Where(guild => !guild.IsUnavailable);
			var memberships = localPreview ? [] : await Task.WhenAll(available.Select(async guild =>
				(guild, member: settings.ContainsKey(DiscordSnowflake.Format(guild.Id))
					? await GetMemberAsync(guild, session!.UserId, token)
					: guild.Members.GetValueOrDefault(session!.UserId))));
			var memberServers = memberships.Where(item => item.member is { IsBot: false })
				.OrderBy(item => item.guild.Name, StringComparer.OrdinalIgnoreCase).ToArray();
			var integrationSnapshots = localPreview ? [] : await Task.WhenAll(memberServers
				.Where(item => settings.TryGetValue(DiscordSnowflake.Format(item.guild.Id), out var roles) && roles.AllowsTestBots(item.member!.RoleIds))
				.Select(async item => (item.guild.Id, Snapshot: await integrations.ReadAsync(item.guild, token))));
			var byGuild = integrationSnapshots.ToDictionary(item => item.Id, item => item.Snapshot);
			var guilds = localPreview
				? configured.Where(id => settings.ContainsKey(DiscordSnowflake.Format(id))).Order()
					.Select(id => new TestingServer(DiscordSnowflake.Format(id), PreviewServerName(id, config.DiscordGuild),
						GuildAppIntegrations.SlotLimit, id == config.DiscordGuild ? 1 : 0, settings[DiscordSnowflake.Format(id)].AllowAppChannelCreation)).ToArray()
				: [.. memberServers.Where(item => byGuild.ContainsKey(item.guild.Id))
					.Select(item => new TestingServer(DiscordSnowflake.Format(item.guild.Id), item.guild.Name,
						GuildAppIntegrations.SlotLimit, byGuild[item.guild.Id]?.Free, settings[DiscordSnowflake.Format(item.guild.Id)].AllowAppChannelCreation))];
			var eligible = guilds.Select(guild => guild.Id).ToArray();
			var primary = DiscordSnowflake.Format(config.DiscordGuild);
			var user = userId;
			var bots = db.Set<BotRegistryEntry>();
			var claims = localPreview ? [] : await ListClaimableAsync(db, user, primary, eligible, ids, token);
			var requests = await db.Set<BotRegistrationRequest>().AsNoTracking()
				.Where(row => row.RequesterId == user && eligible.Contains(row.GuildId))
				.OrderByDescending(row => row.CreatedAt).Take(100)
				.Select(row => new { row.Id, row.GuildId, row.BotId, row.Kind, row.Purpose, row.Decision, row.ReviewReason, row.CreatedAt, row.ReviewedAt, row.UpdateReadAt }).ToArrayAsync(token);
			var registered = await ListRegisteredAsync(db, user, eligible, token);
			var registeredIds = registered.Select(row => row.BotId).Distinct().ToArray();
			var registryEntries = await bots.AsNoTracking().Where(row => registeredIds.Contains(row.BotId) && eligible.Contains(row.GuildId))
				.ToListAsync(token);
			var byBot = registryEntries.ToLookup(row => row.BotId, StringComparer.Ordinal);
			var claimRows = claims.Select(row => new { row.GuildId, row.BotId, botName = MemberName(discord, row.GuildId, row.BotId) }).ToList();
			if (localPreview && eligible.FirstOrDefault(id => id != primary) is { } previewGuild
				&& !await bots.AnyAsync(row => row.GuildId == previewGuild && row.BotId == PreviewClaimBot, token))
				claimRows.Add(new { GuildId = previewGuild, BotId = PreviewClaimBot, botName = (string?)"Preview Bot" });

			var presentByBot = registeredIds.ToDictionary(id => id, PresentIn, StringComparer.Ordinal);
			var enabledGuilds = guilds.Where(guild => guild.AllowAppChannelCreation).Select(guild => guild.Id).ToHashSet(StringComparer.Ordinal);
			var relevantGuilds = presentByBot.Values.SelectMany(servers => servers).Select(server => server.id)
				.Where(enabledGuilds.Contains).ToHashSet(StringComparer.Ordinal);
			var embeddedByGuild = localPreview ? [] : await Task.WhenAll(memberServers
				.Where(item => relevantGuilds.Contains(DiscordSnowflake.Format(item.guild.Id)))
				.Select(async item => (Id: DiscordSnowflake.Format(item.guild.Id), Snapshot: await embeddedApps.ReadAsync(item.guild, token))));
			var eligibilityByGuild = embeddedByGuild.ToDictionary(item => item.Id, item => item.Snapshot, StringComparer.Ordinal);

			(string id, string name)[] PresentIn(string discordBotId)
			{
				if (localPreview)
					return [.. guilds.Where(guild => byBot[discordBotId].Any(entry => entry.GuildId == guild.Id && entry.RetiredAt is null)
						|| discordBotId is PreviewRemovalBot).Select(guild => (guild.Id, guild.Name))];
				return DiscordSnowflake.TryParseCanonical(discordBotId, out var botId)
					? [.. memberServers.Where(item => discord.CurrentUser?.Id == botId
						|| (item.guild.Members.TryGetValue(botId, out var bot) && bot.IsBot)
						|| byGuild.GetValueOrDefault(item.guild.Id)?.BotIdsByIntegrationId.Values.Contains(botId) is true)
						.Select(item => (DiscordSnowflake.Format(item.guild.Id), item.guild.Name))]
					: [];
			}

			return Results.Json(new
			{
				guilds,
				requests = requests.Select(row => new
				{
					row.Id,
					row.GuildId,
					row.BotId,
					row.Kind,
					row.Purpose,
					row.Decision,
					row.ReviewReason,
					row.CreatedAt,
					row.ReviewedAt,
					row.UpdateReadAt,
					botAvatarHash = designPreview ? null : BotAvatarHash(discord, row.GuildId, row.BotId),
					botName = designPreview ? PreviewBotName(row.BotId) : BotName(discord, row.GuildId, row.BotId)
				}),
				claims = claimRows,
				registered = registered.Select(row =>
				{
					var parsed = DiscordSnowflake.TryParse(row.BotId, out var botId);
					var entries = byBot[row.BotId].ToArray();
					var presentIn = presentByBot[row.BotId];
					var statuses = presentIn.Where(server => enabledGuilds.Contains(server.id)).Select(server =>
						localPreview ? (row.BotId is PreviewRemovalBot ? "enabled" : "surface-not-supported")
						: eligibilityByGuild.GetValueOrDefault(server.id)?.ByBot.GetValueOrDefault(botId)).ToArray();
					var appChannelStatus = statuses.Contains("enabled", StringComparer.Ordinal) ? "enabled"
						: statuses.Contains("surface-not-supported", StringComparer.Ordinal) ? "surface-not-supported" : null;
					var installed = eligible.Where(id => presentIn.Any(server => server.id == id)).ToArray();
					return new
					{
						row.GuildId,
						row.BotId,
						row.Purpose,
						row.Revision,
						presentIn = presentIn.Select(server => new { server.id, server.name }).ToArray(),
						appChannelStatus,
						botAvatarHash = localPreview ? null : BotAvatarHash(discord, row.GuildId, row.BotId),
						botName = localPreview ? PreviewBotName(row.BotId) : BotName(discord, row.GuildId, row.BotId),
						removalGuildIds = !parsed || discord.CurrentUser?.Id == botId ? [] : installed
							.Where(id => CanManageInstallation(entries, id, user)).ToArray(),
						editableInstallations = installed.Where(id => CanManageInstallation(entries, id, user)).Select(id =>
						{
							var entry = entries.SingleOrDefault(candidate => candidate.GuildId == id);
							return new { guildId = id, purpose = entry?.Purpose, revision = entry?.Revision };
						}).ToArray()
					};
				})
			});
		});

		members.MapPut("/request-updates/read", async (HttpContext context, ReadRequestUpdates input,
			TrackerDbContext db, CancellationToken token) =>
		{
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.StatusCode(403);

			if (input.Ids is not { Length: > 0 and <= MaxReadUpdateIds } || input.Ids.Contains(Guid.Empty))
				return Error(400, $"Send between 1 and {MaxReadUpdateIds} valid request IDs.");

			await MarkRequestUpdatesReadAsync(db, DiscordSnowflake.Format(session.UserId), ids, input.Ids, token);
			return Results.NoContent();
		});

		members.MapGet("/registration-visibility", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			IMemoryCache cache, string? guildId, string? applicationId, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!DiscordSnowflake.TryParse(guildId, out var server) || !configured.Contains(server) || !DiscordSnowflake.TryParse(applicationId, out var application))
				return Error(400, "Choose an available server and enter a valid application ID.");
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session || !session.GuildIds.Contains(server)
				|| await GuildRoleSettings.FindAsync(db, server, token) is not { TestBotsEnabled: true } settings)
				return Results.NotFound();
			if (designPreview)
				return auth.IsDesignModeActive
					? Results.Json(applicationId switch
					{
						PreviewClaimBot => new RegistrationVisibility(false, settings.AllowAppChannelCreation ? "not-embedded" : null),
						PreviewRemovalBot => new RegistrationVisibility(true, settings.AllowAppChannelCreation ? "enabled" : null),
						_ => s_unknownVisibility
					})
					: Results.NotFound();

			if (!discord.Guilds.TryGetValue(server, out var guild) || guild.IsUnavailable
				|| !guild.Members.TryGetValue(session.UserId, out var member) || member.IsBot || !settings.AllowsTestBots(member.RoleIds))
				return Results.NotFound();

			var key = ("testing-registration-visibility", application, settings.AllowAppChannelCreation);
			if (cache.TryGetValue<RegistrationVisibility>(key, out var cached))
				return Results.Json(cached);
			if (!await s_visibilityLookups.WaitAsync(0, token))
				return Results.Json(s_unknownVisibility);
			try
			{
				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
				deadline.CancelAfter(TimeSpan.FromSeconds(3));
				var visibility = await ReadPublicRegistrationVisibilityAsync(application, deadline.Token);
				if (!settings.AllowAppChannelCreation)
					visibility = visibility with { AppChannelStatus = null };
				if (visibility.BotPublic is null)
				{
					var rpc = await discord.GetRpcApplicationAsync(application, deadline.Token);
					if (rpc is not null && rpc.Id == application)
						visibility = visibility with { BotPublic = rpc.IsPublic };
				}
				if (visibility != s_unknownVisibility)
					cache.Set(key, visibility, TimeSpan.FromSeconds(15));
				return Results.Json(visibility);
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or Newtonsoft.Json.JsonException
				|| (ex is OperationCanceledException && !token.IsCancellationRequested))
			{
				return Results.Json(s_unknownVisibility);
			}
			finally
			{
				s_visibilityLookups.Release();
			}
		});

		members.MapPost("/", async (HttpContext context, ActivityAuthService auth, BotSubmission input, TrackerDbContext db,
			BotRegistryService registry, ILogger<BotRegistryService> logger, CancellationToken token) =>
		{
			var localPreview = designPreview && auth.IsDesignModeActive;
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Error(403, "Sign in to Discord in a configured server to use test-bot self-service.");
			if (input.Action is "request-removal")
				return await RequestRemovalsAsync(discord, configured, ids, session, input, db, localPreview, notifications, logger, token);
			if (!DiscordSnowflake.TryParse(input.GuildId, out var guildId) || !configured.Contains(guildId) || !DiscordSnowflake.TryParse(input.BotId, out var botId))
				return Error(400, "Choose an available server and enter a valid bot ID.");

			var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
			if (settings is not { TestBotsEnabled: true })
				return Error(403, "Test Bots is not enabled for that server.");

			var guild = discord.Guilds.GetValueOrDefault(guildId);
			if (!localPreview && (guild is null || guild.IsUnavailable || !session.GuildIds.Contains(guildId)
				|| await GetMemberAsync(guild, session.UserId, token) is not { IsBot: false } member || !settings.AllowsTestBots(member.RoleIds)))
				return Error(403, "You must be a member with a Test Bots role in that server.");

			var server = DiscordSnowflake.Format(guildId);
			var bot = DiscordSnowflake.Format(botId);
			var requester = DiscordSnowflake.Format(session.UserId);
			try
			{
				if (input.Action == "claim")
				{
					if (guildId == config.DiscordGuild)
						return Error(403, "Staff review test-bot registrations for this server.");
					if (localPreview)
					{
						if (bot != PreviewClaimBot)
							return Error(403, "Only the example bot can be claimed in design preview.");
						await registry.MutateAsync(new(server, bot, [requester], "Design preview example", null, null, "save"), requester, token);
						return Results.Json(new { claimed = true });
					}

					var join = await db.Set<BotJoinEvidence>().AsNoTracking()
						.SingleOrDefaultAsync(row => row.GuildId == server && row.BotId == bot && row.InstallerId == requester, token);
					if (join is null || await GetMemberAsync(guild!, botId, token) is not { IsBot: true })
						return Error(403, "This bot isn’t eligible for an ownership claim. Send a request instead.");
					await registry.AssignJoinOwnerAsync(server, bot, join.JoinedAt, session!.UserId, session.UserId,
						administrator: false, allowSelfAssignment: true, ids, token);
					return Results.Json(new { claimed = true });
				}

				if (input.Action == "edit")
				{
					var candidates = await db.Set<BotRegistryEntry>().AsNoTracking()
						.Where(row => row.BotId == bot && ids.Contains(row.GuildId)).ToArrayAsync(token);
					if (!CanManageInstallation(candidates, server, requester))
						return Error(403, "Only a current maintainer can edit an active bot.");
					var verifiedInstall = !localPreview && !candidates.Any(row => row.GuildId == server && CanRequestRemoval(row.MaintainerIds, requester)) && await BotRetirement.ReadPresenceAsync(discord, guildId, botId, token) is true;
					await using var editTransaction = await db.Database.BeginTransactionAsync(token);
					await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
					var entries = await LockBotRegistrationsAsync(db, bot, ids, token);
					var entry = entries.SingleOrDefault(row => row.GuildId == server);
					if (!CanManageInstallation(entries, server, requester))
						return Error(403, "Only a current maintainer can edit an active bot.");
					if (!localPreview && !CanRequestRemoval(entry?.MaintainerIds, requester) && !verifiedInstall)
						return Error(409, "Discord couldn’t verify the app is installed in that server.");
					if (input.ExpectedRevision != entry?.Revision)
						return Error(409, "This bot changed. Refresh your bots before editing again.");

					// Cross-server edits never copy or replace maintainer assignments.
					await registry.MutateAsync(new(server, bot, entry?.MaintainerIds ?? [], input.Purpose,
						entry?.LibraryId, entry?.Revision, "save"), requester, token);
					await editTransaction.CommitAsync(token);
					return Results.Json(new { edited = true });
				}

				if (input.Action is not "request")
					return Error(400, "Choose whether to claim a bot, request registration, or request removal.");
				var purpose = input.Purpose?.Trim();
				if (purpose is { Length: > 500 } || purpose?.Any(char.IsControl) == true)
					return Error(400, "Keep the note to 500 characters, without control characters.");

				await using var transaction = await db.Database.BeginTransactionAsync(token);
				await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({requester}, 1948352171))", token);
				var now = DateTimeOffset.UtcNow;
				var requests = db.Set<BotRegistrationRequest>();
				var maintainers = await db.Set<BotRegistryEntry>().AsNoTracking()
					.Where(row => row.GuildId == server && row.BotId == bot && row.RetiredAt == null)
					.Select(row => row.MaintainerIds).SingleOrDefaultAsync(token);
				if (CanRequestRemoval(maintainers, requester))
					return Error(409, "You already maintain this bot in that server.");
				if (await requests.AnyAsync(row => row.RequesterId == requester && row.GuildId == server && row.BotId == bot && row.Decision == null, token))
					return Error(409, "You already have a pending request for that bot in this server.");
				if ((!localPreview && await requests.AnyAsync(row => row.RequesterId == requester && row.CreatedAt > now - s_requestCooldown, token))
					|| await requests.CountAsync(row => row.RequesterId == requester && row.Decision == null, token) >= 10)
					return Error(429, "Wait a minute between requests. You can have up to ten pending.");

				requests.Add(new()
				{
					GuildId = server,
					BotId = bot,
					RequesterId = requester,
					Purpose = purpose,
					CreatedAt = now,
					Kind = BotRegistrationRequest.RegistrationKind
				});
				await db.SaveChangesAsync(token);
				await transaction.CommitAsync(token);
				await notifications.NewRequestAsync(removal: false, count: 1, logger);
				if (!designPreview)
					await BotRegistryRoutes.WarmBotIdentityAsync(discord, new HashSet<ulong> { guildId }, botId, logger, token);
				return Results.Json(new { claimed = false });
			}
			catch (BotRegistryException ex)
			{
				return Error(ex.StatusCode, ex.Message);
			}
		});

		var admin = app.MapGroup(ApiV1.Admin + "/bot-registration-requests");
		admin.MapGet("/pending-count", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);

			context.Response.Headers.CacheControl = "no-store";
			var count = await db.Set<BotRegistrationRequest>().AsNoTracking()
				.CountAsync(row => row.Decision == null && ids.Contains(row.GuildId), token);
			return Results.Json(new { count });
		});
		admin.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);

			context.Response.Headers.CacheControl = "no-store";
			var entries = await db.Set<BotRegistrationRequest>().AsNoTracking()
				.Where(row => row.Decision == null && ids.Contains(row.GuildId)).OrderBy(row => row.CreatedAt).Take(100)
				.Select(row => new { row.Id, row.GuildId, row.BotId, row.RequesterId, row.Kind, row.Purpose, row.CreatedAt }).ToArrayAsync(token);
			return Results.Json(entries.Select(row => new
			{
				row.Id,
				row.GuildId,
				row.BotId,
				row.RequesterId,
				row.Kind,
				row.Purpose,
				row.CreatedAt,
				canSendUpdate = notifications.RequesterUpdatesEnabled,
				botAvatarHash = designPreview ? null : BotAvatarHash(discord, row.GuildId, row.BotId),
				botName = designPreview ? PreviewBotName(row.BotId) : BotName(discord, row.GuildId, row.BotId),
				requesterName = MemberName(discord, row.GuildId, row.RequesterId) ?? CachedUser(discord, row.RequesterId)?.Username,
				requesterAvatarHash = CachedMember(discord, row.GuildId, row.RequesterId)?.AvatarHash ?? CachedUser(discord, row.RequesterId)?.AvatarHash,
				serverName = DiscordSnowflake.TryParse(row.GuildId, out var guildId) ? designPreview ? PreviewServerName(guildId, config.DiscordGuild) : discord.Guilds.GetValueOrDefault(guildId)?.Name ?? row.GuildId : row.GuildId
			}));
		});

		admin.MapPost("/{id:guid}", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			BotRegistryService registry, GuildAppIntegrations integrations, ILogger<BotRegistryService> logger, Guid id, BotReview input, CancellationToken token) =>
		{
			var localPreview = designPreview && auth.IsDesignModeActive;
			var reviewer = context.Items[typeof(ActivitySession)] as ActivitySession;
			var actor = reviewer?.UserId.ToString(CultureInfo.InvariantCulture);
			if (!await authorizeAdmin(context, auth) || reviewer is null || actor is null)
				return Results.StatusCode(403);
			if (input.Decision is not ("approved" or "declined" or "update"))
				return Error(400, "Approve, decline, or send an update.");
			var reviewReason = input.Reason?.Trim();
			if (reviewReason is { Length: > 500 } || reviewReason?.Any(char.IsControl) == true)
				return Error(400, "Keep the review reason to 500 characters, without control characters.");
			if (string.IsNullOrEmpty(reviewReason))
				reviewReason = null;

			var requests = db.Set<BotRegistrationRequest>();
			var pending = await requests.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && ids.Contains(row.GuildId), token);
			if (pending is null || pending.Decision is not null)
				return Error(409, "That request is no longer pending.");

			if (input.Decision == "update")
			{
				if (!localPreview && (designPreview || !await auth.CanManageTrackersAsync(reviewer, token)))
					return Results.StatusCode(403);
				if (!notifications.RequesterUpdatesEnabled)
					return Error(409, "Requester DMs are disabled.");
				if (reviewReason is null)
					return Error(400, "Enter a message for the requester.");

				await using var updateTransaction = await db.Database.BeginTransactionAsync(token);
				// Order the update against decisions; the bounded DM attempt does not change the row.
				await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
				var current = await requests.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && ids.Contains(row.GuildId), token);
				if (current is null || current.Decision is not null)
					return Error(409, "That request is no longer pending.");

				var notification = await notifications.UpdateAsync(current, reviewReason, actor, logger);
				return notification is "sent" or "preview"
					? Results.Json(new { notification })
					: Error(502, "The DM could not be confirmed. The request is still pending. Check Discord before retrying.");
			}

			if (input.Decision == "approved" && pending.Kind == BotRegistrationRequest.RemovalKind)
				return await ApproveRemovalAsync(discord, configured, db, pending.Id, actor, reviewReason, designPreview, localPreview, integrations, notifications, logger, token);

			if (input.Decision == "approved" && !localPreview)
			{
				if (!DiscordSnowflake.TryParse(pending.GuildId, out var guildId) || !DiscordSnowflake.TryParse(pending.BotId, out var botId)
					|| !DiscordSnowflake.TryParse(pending.RequesterId, out var requesterId) || !discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
					return Error(409, "That server is unavailable for approval.");
				var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
				if (settings is null || await GetMemberAsync(guild, requesterId, token) is not { IsBot: false } requester
					|| !settings.AllowsTestBots(requester.RoleIds))
					return Error(409, "The requester no longer has Test Bots access in that server.");
				if (await GetMemberAsync(guild!, botId, token) is not { IsBot: true })
					return Error(409, "The bot must be added to the server before its registration can be approved.");
			}

			await using var transaction = await db.Database.BeginTransactionAsync(token);
			await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
			var request = await requests.SingleAsync(row => row.Id == id, token);
			if (request.Decision is not null)
				return Error(409, "That request has already been reviewed.");

			request.Decision = input.Decision;
			request.ReviewReason = reviewReason;
			request.ReviewerId = actor;
			request.ReviewedAt = DateTimeOffset.UtcNow;
			try
			{
				if (input.Decision == "approved")
				{
					var entries = db.Set<BotRegistryEntry>();
					// Keep source ownership stable through approval, without modifying any other registration.
					var registered = await entries.FromSql($"""
						SELECT bot.*, bot.xmin FROM "TestBotRegistry" AS bot
						WHERE bot."BotId" = {request.BotId} AND bot."GuildId" = ANY({ids})
						ORDER BY bot."GuildId"
						FOR UPDATE
						""").AsNoTracking().ToArrayAsync(token);
					var entry = registered.SingleOrDefault(row => row.GuildId == request.GuildId);
					if (entry is { RetiredAt: not null } || entry?.MaintainerIds.Length > 0)
						return Error(409, "This bot already has a maintainer or is retired in the requested server. Review it in the registry.");
					if (!CanApproveAdditionalServer([.. registered.Where(row => row.GuildId != request.GuildId)], request.RequesterId))
						return Error(409, "Only a current maintainer can request another server for an already registered bot.");
					await registry.MutateAsync(new(request.GuildId, request.BotId, [request.RequesterId],
						entry?.Purpose ?? request.Purpose, entry?.LibraryId, entry?.Revision, "save"), actor, token);
				}
				else
					await db.SaveChangesAsync(token);
				await transaction.CommitAsync(token);
				var notification = await notifications.DecisionAsync(request, logger);
				return Results.Json(new { decision = input.Decision, notification });
			}
			catch (BotRegistryException ex)
			{
				return Error(ex.StatusCode, ex.Message);
			}
		});
	}

	internal static bool CanRequestRemoval(string[]? maintainers, string requester)
		=> maintainers?.Contains(requester, StringComparer.Ordinal) is true;

	private static bool CanManageInstallation(BotRegistryEntry[] entries, string guild, string requester, bool reviewing = false)
	{
		var target = entries.SingleOrDefault(row => row.GuildId == guild);
		return target is { RetiredAt: not null }
			? reviewing && CanRequestRemoval(target.MaintainerIds, requester)
			: entries.Any(row => row.RetiredAt is null && CanRequestRemoval(row.MaintainerIds, requester));
	}

	private static async Task<IResult> RequestRemovalsAsync(DiscordClient discord, IReadOnlySet<ulong> configured,
		string[] managedGuilds, ActivitySession session, BotSubmission input, TrackerDbContext db, bool localPreview,
		BotRequestNotifications notifications, ILogger<BotRegistryService> logger, CancellationToken token)
	{
		var requested = input.GuildIds ?? (input.GuildId is { } single ? [single] : []);
		if (!DiscordSnowflake.TryParse(input.BotId, out var botId) || requested.Length is 0 or > 10)
			return Error(400, "Choose one to ten servers and a valid bot.");
		if (discord.CurrentUser?.Id == botId)
			return Error(400, "The tracker bot cannot be removed through Testing.");
		var selected = new HashSet<ulong>();
		foreach (var target in requested)
		{
			if (!DiscordSnowflake.TryParse(target, out var guildId) || !configured.Contains(guildId))
				return Error(400, "Choose only available servers.");
			selected.Add(guildId);
		}

		var purpose = input.Purpose?.Trim();
		if (purpose is { Length: > 500 } || purpose?.Any(char.IsControl) == true)
			return Error(400, "Keep the note to 500 characters, without control characters.");

		var requester = DiscordSnowflake.Format(session.UserId);
		var bot = DiscordSnowflake.Format(botId);
		var servers = selected.Select(DiscordSnowflake.Format).ToArray();
		var entries = db.Set<BotRegistryEntry>();
		var current = await entries.AsNoTracking().Where(row => row.BotId == bot && managedGuilds.Contains(row.GuildId)).ToArrayAsync(token);
		foreach (var guildId in selected)
		{
			var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
			if (settings is not { TestBotsEnabled: true }
				|| !CanManageInstallation(current, DiscordSnowflake.Format(guildId), requester))
				return Error(403, "You don’t have permission to request removal from every selected server.");
			if (!localPreview && (!discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable || !session.GuildIds.Contains(guildId)
				|| await GetMemberAsync(guild, session.UserId, token) is not { IsBot: false } member || !settings.AllowsTestBots(member.RoleIds)))
				return Error(403, "You must have Testing access in each selected server.");
		}
		if (!localPreview)
		{
			var present = await Task.WhenAll(selected.Select(guildId => BotRetirement.ReadPresenceAsync(discord, guildId, botId, token)));
			if (present.Any(result => result is not true))
				return Error(409, "Discord couldn’t verify the app is installed in every selected server. Refresh and try again.");
		}

		await using var transaction = await db.Database.BeginTransactionAsync(token);
		await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({requester}, 1948352171))", token);
		await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
		current = await LockBotRegistrationsAsync(db, bot, managedGuilds, token);
		if (servers.Any(server => !CanManageInstallation(current, server, requester)))
			return Error(403, "The bot’s maintainers changed. Refresh and try again.");

		var requests = db.Set<BotRegistrationRequest>();
		var now = DateTimeOffset.UtcNow;
		var pending = requests.Where(row => row.RequesterId == requester && row.Decision == null);
		if (await pending.AnyAsync(row => row.BotId == bot && servers.Contains(row.GuildId), token))
			return Error(409, "You already have a pending request for this bot in a selected server.");
		if ((!localPreview && await requests.AnyAsync(row => row.RequesterId == requester && row.CreatedAt > now - s_requestCooldown, token))
			|| await pending.CountAsync(token) + servers.Length > 10)
			return Error(429, "Wait a minute between submissions. You can have up to ten pending requests.");

		requests.AddRange(servers.Select(server => new BotRegistrationRequest
		{
			GuildId = server,
			BotId = bot,
			RequesterId = requester,
			Purpose = purpose,
			CreatedAt = now,
			Kind = BotRegistrationRequest.RemovalKind
		}));
		await db.SaveChangesAsync(token);
		await transaction.CommitAsync(token);
		await notifications.NewRequestAsync(removal: true, count: servers.Length, logger);
		return Results.Json(new { claimed = false, requested = servers.Length });
	}

	private static Task<BotRegistryEntry[]> LockBotRegistrationsAsync(TrackerDbContext db, string bot, string[] guilds, CancellationToken token)
		=> db.Set<BotRegistryEntry>().FromSql($"""
			SELECT bot.*, bot.xmin FROM "TestBotRegistry" AS bot
			WHERE bot."BotId" = {bot} AND bot."GuildId" = ANY({guilds})
			ORDER BY bot."GuildId"
			FOR UPDATE
			""").AsNoTracking().ToArrayAsync(token);

	private static async Task<IResult> ApproveRemovalAsync(DiscordClient discord, IReadOnlySet<ulong> configured,
		TrackerDbContext db, Guid id, string actor, string? reviewReason, bool designPreview, bool localPreview, GuildAppIntegrations integrations,
		BotRequestNotifications notifications, ILogger<BotRegistryService> logger, CancellationToken token)
	{
		var channelCleanupIncomplete = false;
		BotRegistrationRequest approved;
		// Serialize review with registration approvals and keep ownership stable while talking to Discord.
		await using (var transaction = await db.Database.BeginTransactionAsync(token))
		{
			await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
			var request = await db.Set<BotRegistrationRequest>().SingleOrDefaultAsync(row => row.Id == id, token);
			if (request is null || request.Decision is not null || request.Kind != BotRegistrationRequest.RemovalKind)
				return Error(409, "That removal request is no longer pending.");
			if (!DiscordSnowflake.TryParse(request.GuildId, out var guildId) || !configured.Contains(guildId)
				|| !DiscordSnowflake.TryParse(request.BotId, out var botId) || !DiscordSnowflake.TryParse(request.RequesterId, out var requesterId)
				|| discord.CurrentUser?.Id == botId)
				return Error(409, "The requested app or server is not eligible for removal.");

			var entries = await LockBotRegistrationsAsync(db, request.BotId, [.. configured.Select(DiscordSnowflake.Format)], token);
			var entry = entries.SingleOrDefault(row => row.GuildId == request.GuildId);
			if (!CanManageInstallation(entries, request.GuildId, request.RequesterId, reviewing: true))
				return Error(409, "The requester no longer has maintainer access to this installation.");

			// Preview approvals exercise the queue without mutating Discord.
			if (designPreview && !localPreview)
				return Error(403, "Discord removals are disabled in design preview.");

			if (!localPreview)
			{
				if (!discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable || discord.CurrentUser is not { Id: not 0 } self)
					return Error(409, "That server is unavailable for removal.");
				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
				deadline.CancelAfter(TimeSpan.FromSeconds(8));
				try
				{
					var settings = await GuildRoleSettings.FindAsync(db, guildId, deadline.Token);
					if (settings is null || await GetMemberAsync(guild, requesterId, deadline.Token) is not { IsBot: false } requester
						|| !settings.AllowsTestBots(requester.RoleIds))
						return Error(409, "The requester no longer has Testing access in that server.");

					var listed = await guild.GetIntegrationsAsync(deadline.Token);
					var matches = listed.Where(integration => BotRetirement.MatchesIntegration(integration, botId)).ToArray();
					if (matches.Length > 1 || matches.Any(integration => BotRetirement.MatchesIntegration(integration, self.Id)))
						return Error(409, "Discord did not return a single safe integration match. Review it in Server Settings.");

					var targetMemberId = matches is [var match] ? GuildAppIntegrations.ReadIntegrationBotId(match) ?? botId : botId;
					DiscordMember? member = null;
					try
					{
						member = await guild.GetMemberAsync(targetMemberId, fetch: true, cancellationToken: deadline.Token);
					}
					catch (NotFoundException ex) when (BotRetirement.IsUnknownMember(ex.WebResponse.Response))
					{
					}

					if (targetMemberId == self.Id || member is { IsBot: false } || member?.JoinedAt > request.CreatedAt
						|| (entry?.RetiredAt is not null && (member is not null || matches.Length is not 0)))
						return Error(409, "This app’s installation changed after the request. Ask the maintainer to submit a new request.");

					if (member is not null)
					{
						var reason = $"Testing removal approved by {actor} · request {request.Id:D}";
						var applicationId = matches is [var integration] ? integration.Application?.Id ?? 0 : 0;
						var cleanupPlan = await BotRemoval.DiscoverAppChannelsAsync(discord, guild, applicationId, logger, deadline.Token);
						await member.RemoveAsync(reason, deadline.Token);
						channelCleanupIncomplete = !await BotRemoval.CleanAppChannelsAsync(discord, guild, applicationId, cleanupPlan, reason, logger, deadline.Token);
					}
					else if (matches.Length is not 0)
						return Error(409, "This app is installed without a bot member to kick. Remove it manually in Discord Server Settings.");
					else if (listed.Count >= GuildAppIntegrations.SlotLimit)
						return Error(409, "Discord’s integration list is full, so absence can’t be verified. Check Server Settings first.");
					else if (await BotRetirement.ReadPresenceAsync(discord, guildId, botId, deadline.Token) is not false)
						return Error(409, "Discord could not confirm the app is gone from that server.");

					integrations.Invalidate(guildId);
				}
				catch (UnauthorizedException)
				{
					return Error(409, "Discord denied removal. Check the tracker bot’s permissions and role position.");
				}
				catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or Newtonsoft.Json.JsonException
					|| (ex is OperationCanceledException && !token.IsCancellationRequested))
				{
					logger.LogWarning(ex, "Discord removal could not be confirmed for request {RequestId}.", request.Id);
					return Error(503, "Discord could not confirm removal. The request is still pending.");
				}
			}

			request.Decision = "approved";
			request.ReviewReason = reviewReason;
			request.ReviewerId = actor;
			request.ReviewedAt = DateTimeOffset.UtcNow;
			await db.SaveChangesAsync(CancellationToken.None);
			await transaction.CommitAsync(CancellationToken.None);
			approved = request;
		}
		var notification = await notifications.DecisionAsync(approved, logger);

		// The Discord action and the queue decision are already complete. Retirement is a separate
		// reconciliation so an unavailable second guild cannot undo a successful removal.
		if (!localPreview)
		{
			try
			{
				var request = await db.Set<BotRegistrationRequest>().AsNoTracking().SingleAsync(row => row.Id == id, token);
				if (DiscordSnowflake.TryParse(request.BotId, out var botId))
					await BotRetirement.ReconcileAsync(discord, db, configured, botId, actor, token);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Removal was approved for request {RequestId} but retirement reconciliation failed.", id);
			}
		}

		return Results.Json(new { decision = "approved", channelCleanupIncomplete, notification });
	}

	internal static bool CanApproveAdditionalServer(BotRegistryEntry[] otherEntries, string requester)
		=> otherEntries.Length is 0 || otherEntries.Any(row => row.RetiredAt is null && row.MaintainerIds.Contains(requester, StringComparer.Ordinal));

	internal static Task<ManagedBot[]> ListRegisteredAsync(TrackerDbContext db, string user, string[] guilds, CancellationToken token)
		=> db.Set<BotRegistryEntry>().FromSql($"""
			SELECT bot.*, bot.xmin
			FROM "TestBotRegistry" AS bot
			WHERE bot."GuildId" = ANY({guilds}) AND bot."RetiredAt" IS NULL AND {user} = ANY(bot."MaintainerIds")
			""").AsNoTracking()
			.OrderBy(row => row.GuildId).ThenBy(row => row.BotId)
			.Select(row => new ManagedBot(row.GuildId, row.BotId, row.Purpose, row.Revision)).ToArrayAsync(token);

	internal static Task<ClaimableBot[]> ListClaimableAsync(TrackerDbContext db, string user, string primary, string[] eligible, string[] ids, CancellationToken token)
		=> db.Set<BotJoinEvidence>().FromSql($"""
		SELECT evidence.*
		FROM "TestBotJoinEvidence" AS evidence
		WHERE evidence."InstallerId" = {user}
			AND evidence."GuildId" <> {primary}
			AND evidence."GuildId" = ANY({eligible})
			AND NOT EXISTS (
				SELECT 1 FROM "TestBotRegistry" AS bot
				WHERE bot."BotId" = evidence."BotId" AND bot."GuildId" = ANY({ids})
					AND (bot."GuildId" <> evidence."GuildId" OR bot."RetiredAt" IS NOT NULL OR cardinality(bot."MaintainerIds") > 0)
			)
			AND NOT EXISTS (
				SELECT 1 FROM "TestBotRegistryAudit" AS audit
				WHERE audit."GuildId" = evidence."GuildId" AND audit."BotId" = evidence."BotId"
					AND audit."Action" = 'unassign' AND audit."OccurredAt" >= evidence."JoinedAt"
			)
		""").AsNoTracking()
			.OrderByDescending(row => row.JoinedAt).Take(100)
			.Select(row => new ClaimableBot(row.GuildId, row.BotId)).ToArrayAsync(token);

	internal sealed record ManagedBot(string GuildId, string BotId, string? Purpose, uint Revision);
	internal sealed record ClaimableBot(string GuildId, string BotId);

	private static async Task<DiscordMember?> GetMemberAsync(DiscordGuild guild, ulong id, CancellationToken token)
	{
		try
		{
			return await guild.TryGetMemberAsync(id, fetch: true, cancellationToken: token);
		}
		catch (UnauthorizedException)
		{
			return null;
		}
	}

	private static string? PreviewBotName(string botId) => botId switch
	{
		PreviewClaimBot => "Preview Bot",
		PreviewRemovalBot => "Preview Cleanup Bot",
		_ => null
	};

	private static string PreviewServerName(ulong id, ulong primary)
		=> id == primary ? "Primary test server (preview)" : "Playground " + DiscordSnowflake.Format(id)[^Math.Min(4, DiscordSnowflake.Format(id).Length)..] + " (preview)";

	private static string? BotAvatarHash(DiscordClient discord, string guildId, string botId)
		=> CachedMember(discord, guildId, botId) is { IsBot: true, AvatarHash: { } memberHash } ? memberHash
			: CachedUser(discord, botId) is { IsBot: true } user ? user.AvatarHash : null;

	private static string? BotName(DiscordClient discord, string guildId, string botId)
	{
		return !DiscordSnowflake.TryParse(botId, out var id)
			? null
			: DiscordSnowflake.TryParse(guildId, out var guild) && discord.Guilds.TryGetValue(guild, out var server) && !server.IsUnavailable
			&& server.Members.TryGetValue(id, out var member) && member.IsBot
			? member.DisplayName
			: discord.UserCache.TryGetValue(id, out var user) && user.IsBot
			? string.IsNullOrWhiteSpace(user.GlobalName) ? user.Username : user.GlobalName
			: null;
	}

	private static string? MemberName(DiscordClient discord, string guildId, string userId)
		=> CachedMember(discord, guildId, userId)?.DisplayName;

	private static DiscordMember? CachedMember(DiscordClient discord, string guildId, string userId)
		=> DiscordSnowflake.TryParse(guildId, out var guild) && DiscordSnowflake.TryParse(userId, out var user) && discord.Guilds.TryGetValue(guild, out var server)
			? server.Members.GetValueOrDefault(user) : null;

	private static DiscordUser? CachedUser(DiscordClient discord, string userId)
		=> DiscordSnowflake.TryParse(userId, out var user) ? discord.UserCache.GetValueOrDefault(user) : null;

	private sealed record TestingServer(string Id, string Name, int AppSlotLimit, int? FreeAppSlots, bool AllowAppChannelCreation);
	internal static Task<int> MarkRequestUpdatesReadAsync(TrackerDbContext db, string requester, string[] guildIds,
		Guid[] requestIds, CancellationToken token)
	{
		var now = DateTimeOffset.UtcNow;
		return db.Set<BotRegistrationRequest>()
			.Where(row => row.RequesterId == requester && guildIds.Contains(row.GuildId)
				&& row.Decision != null && row.UpdateReadAt == null && requestIds.Contains(row.Id))
			.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.UpdateReadAt, now), token);
	}

	private sealed record ReadRequestUpdates(Guid[]? Ids);

	private sealed record BotSubmission(string? Action, string? GuildId, string? BotId, string? Purpose, uint? ExpectedRevision, string[]? GuildIds = null);
	private sealed record BotReview(string? Decision, string? Reason);
}
