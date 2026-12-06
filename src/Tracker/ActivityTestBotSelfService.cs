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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class ActivityTestBotSelfService
{
	private const long RosterAssignmentLock = 6983950242685933741L;
	private const string PreviewClaimBot = "900000000000000101";
	private static readonly TimeSpan s_requestCooldown = TimeSpan.FromMinutes(1);

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorizeAdmin, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		var configured = TestBotRegistryRoutes.GetRegistryGuilds(config);
		var ids = configured.Select(Format).ToArray();
		var members = app.MapGroup(ApiV1.Activity + "/testing/bots");
		members.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			GuildAppIntegrations integrations, CancellationToken token) =>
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
				(guild, member: settings.ContainsKey(Format(guild.Id))
					? await GetMemberAsync(guild, session!.UserId, token)
					: guild.Members.GetValueOrDefault(session!.UserId))));
			var memberServers = memberships.Where(item => item.member is { IsBot: false })
				.OrderBy(item => item.guild.Name, StringComparer.OrdinalIgnoreCase).ToArray();
			var guilds = localPreview
				? configured.Where(id => settings.ContainsKey(Format(id))).Order()
					.Select(id => new TestingServer(Format(id), PreviewServerName(id, config.DiscordGuild),
						GuildAppIntegrations.SlotLimit, id == config.DiscordGuild ? 1 : 0)).ToArray()
				: await Task.WhenAll(memberServers
					.Where(item => settings.TryGetValue(Format(item.guild.Id), out var roles) && roles.AllowsTestBots(item.member!.RoleIds))
					.Select(async item => new TestingServer(Format(item.guild.Id), item.guild.Name,
						GuildAppIntegrations.SlotLimit, (await integrations.ReadAsync(item.guild, token))?.Free)));
			var eligible = guilds.Select(guild => guild.Id).ToArray();
			var primary = Format(config.DiscordGuild);
			var user = userId;
			var bots = db.Set<TestBotRegistryEntry>();
			var claims = localPreview ? [] : await ListClaimableAsync(db, user, primary, eligible, ids, token);
			var requests = await db.Set<TestBotRegistrationRequest>().AsNoTracking()
				.Where(row => row.RequesterId == user && eligible.Contains(row.GuildId))
				.OrderByDescending(row => row.CreatedAt).Take(100)
				.Select(row => new { row.Id, row.GuildId, row.BotId, row.Kind, row.Purpose, row.Decision, row.CreatedAt, row.ReviewedAt }).ToArrayAsync(token);
			var registered = await ListRegisteredAsync(db, user, eligible, token);
			var claimRows = claims.Select(row => new { row.GuildId, row.BotId, botName = MemberName(discord, row.GuildId, row.BotId) }).ToList();
			if (localPreview && eligible.FirstOrDefault(id => id != primary) is { } previewGuild
				&& !await bots.AnyAsync(row => row.GuildId == previewGuild && row.BotId == PreviewClaimBot, token))
				claimRows.Add(new { GuildId = previewGuild, BotId = PreviewClaimBot, botName = (string?)"Preview Bot" });

			return Results.Json(new
			{
				guilds, requests = requests.Select(row => new { row.Id, row.GuildId, row.BotId, row.Kind, row.Purpose, row.Decision, row.CreatedAt, row.ReviewedAt,
					botName = !designPreview ? BotName(discord, row.GuildId, row.BotId) : null }), claims = claimRows,
				registered = registered.Select(row => new
				{
					row.GuildId, row.BotId, row.Purpose, row.Revision,
					botName = localPreview && row.BotId == PreviewClaimBot ? "Preview Bot" : BotName(discord, row.GuildId, row.BotId),
					presentIn = TryId(row.BotId, out var botId)
						? memberServers.Where(item => discord.CurrentUser?.Id == botId
							|| item.guild.Members.TryGetValue(botId, out var bot) && bot.IsBot)
							.Select(item => new { id = Format(item.guild.Id), name = item.guild.Name }).ToArray()
						: []
				})
			});
		});

		members.MapPost("/", async (HttpContext context, ActivityAuthService auth, BotSubmission input, TrackerDbContext db,
			TestBotRegistryService registry, ILogger<TestBotRegistryService> logger, CancellationToken token) =>
		{
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			var localPreview = designPreview && auth.IsDesignModeActive;
			if (session is null)
				return Error(403, "Sign in to Discord in a configured server to use test-bot self-service.");
			if (!TryId(input.GuildId, out var guildId) || !configured.Contains(guildId) || !TryId(input.BotId, out var botId))
				return Error(400, "Choose an available server and enter a valid bot ID.");

			var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
			if (settings is not { TestBotsEnabled: true })
				return Error(403, "Test Bots is not enabled for that server.");

			var guild = discord.Guilds.GetValueOrDefault(guildId);
			if (!localPreview && (guild is null || guild.IsUnavailable || !session.GuildIds.Contains(guildId)
				|| await GetMemberAsync(guild, session.UserId, token) is not { IsBot: false } member || !settings.AllowsTestBots(member.RoleIds)))
				return Error(403, "You must be a member with a Test Bots role in that server.");

			var server = Format(guildId);
			var bot = Format(botId);
			var requester = Format(session.UserId);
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

					var join = await db.Set<TestBotJoinEvidence>().AsNoTracking()
						.SingleOrDefaultAsync(row => row.GuildId == server && row.BotId == bot && row.InstallerId == requester, token);
					if (join is null || await GetMemberAsync(guild!, botId, token) is not { IsBot: true })
						return Error(403, "This bot isn’t eligible for an ownership claim. Send a request instead.");
					await registry.AssignJoinOwnerAsync(server, bot, join.JoinedAt, session!.UserId, session.UserId,
						administrator: false, allowSelfAssignment: true, ids, token);
					return Results.Json(new { claimed = true });
				}

				if (input.Action == "edit")
				{
					var entry = await db.Set<TestBotRegistryEntry>().AsNoTracking()
						.SingleOrDefaultAsync(row => row.GuildId == server && row.BotId == bot, token);
					if (entry is null || entry.RetiredAt is not null || !entry.MaintainerIds.Contains(requester, StringComparer.Ordinal))
						return Error(403, "Only a current maintainer can edit an active bot.");
					if (input.ExpectedRevision != entry.Revision)
						return Error(409, "This bot changed. Refresh your bots before editing again.");

					await registry.MutateAsync(new(server, bot, entry.MaintainerIds, input.Purpose,
						entry.LibraryId, entry.Revision, "save"), requester, token);
					return Results.Json(new { edited = true });
				}

				var removing = input.Action is "request-removal";
				if (input.Action is not ("request" or "request-removal"))
					return Error(400, "Choose whether to claim a bot, request registration, or request removal.");
				if (removing && discord.CurrentUser?.Id == botId)
					return Error(400, "The tracker bot cannot be removed through Testing.");
				var purpose = input.Purpose?.Trim();
				if (purpose is { Length: > 500 } || purpose?.Any(char.IsControl) == true)
					return Error(400, "Keep the note to 500 characters, without control characters.");

				await using var transaction = await db.Database.BeginTransactionAsync(token);
				await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({requester}, 1948352171))", token);
				var now = DateTimeOffset.UtcNow;
				var requests = db.Set<TestBotRegistrationRequest>();
				var maintainers = await db.Set<TestBotRegistryEntry>().AsNoTracking()
					.Where(row => row.GuildId == server && row.BotId == bot && row.RetiredAt == null)
					.Select(row => row.MaintainerIds).SingleOrDefaultAsync(token);
				var maintainsBot = CanRequestRemoval(maintainers, requester);
				if (removing && !maintainsBot)
					return Error(403, "Only a current maintainer can request removal from that server.");
				if (!removing && maintainsBot)
					return Error(409, "You already maintain this bot in that server.");
				if (await requests.AnyAsync(row => row.RequesterId == requester && row.GuildId == server && row.BotId == bot && row.Decision == null, token))
					return Error(409, "You already have a pending request for that bot in this server.");
				if ((!localPreview && await requests.AnyAsync(row => row.RequesterId == requester && row.CreatedAt > now - s_requestCooldown, token))
					|| await requests.CountAsync(row => row.RequesterId == requester && row.Decision == null, token) >= 10)
					return Error(429, "Wait a minute between requests. You can have up to ten pending.");

				requests.Add(new()
				{
					GuildId = server, BotId = bot, RequesterId = requester, Purpose = purpose, CreatedAt = now,
					Kind = removing ? TestBotRegistrationRequest.RemovalKind : TestBotRegistrationRequest.RegistrationKind
				});
				await db.SaveChangesAsync(token);
				await transaction.CommitAsync(token);
				if (!designPreview)
					await TestBotRegistryRoutes.WarmBotIdentityAsync(discord, new HashSet<ulong> { guildId }, botId, logger, token);
				return Results.Json(new { claimed = false });
			}
			catch (TestBotRegistryException ex)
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
			var count = await db.Set<TestBotRegistrationRequest>().AsNoTracking()
				.CountAsync(row => row.Decision == null && ids.Contains(row.GuildId), token);
			return Results.Json(new { count });
		});
		admin.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);

			context.Response.Headers.CacheControl = "no-store";
			var entries = await db.Set<TestBotRegistrationRequest>().AsNoTracking()
				.Where(row => row.Decision == null && ids.Contains(row.GuildId)).OrderBy(row => row.CreatedAt).Take(100)
				.Select(row => new { row.Id, row.GuildId, row.BotId, row.RequesterId, row.Kind, row.Purpose, row.CreatedAt }).ToArrayAsync(token);
			return Results.Json(entries.Select(row => new
			{
				row.Id, row.GuildId, row.BotId, row.RequesterId, row.Kind, row.Purpose, row.CreatedAt,
				botName = !designPreview ? BotName(discord, row.GuildId, row.BotId) : null,
				requesterName = MemberName(discord, row.GuildId, row.RequesterId),
				serverName = TryId(row.GuildId, out var guildId) ? designPreview ? PreviewServerName(guildId, config.DiscordGuild) : discord.Guilds.GetValueOrDefault(guildId)?.Name ?? row.GuildId : row.GuildId
			}));
		});

		admin.MapPost("/{id:guid}", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			TestBotRegistryService registry, GuildAppIntegrations integrations, ILogger<TestBotRegistryService> logger, Guid id, BotReview input, CancellationToken token) =>
		{
			var localPreview = designPreview && auth.IsDesignModeActive;
			var reviewer = context.Items[typeof(ActivitySession)] as ActivitySession;
			var actor = reviewer?.UserId.ToString(CultureInfo.InvariantCulture);
			if (!await authorizeAdmin(context, auth) || actor is null)
				return Results.StatusCode(403);
			if (input.Decision is not ("approved" or "declined"))
				return Error(400, "Approve or decline the request.");

			var requests = db.Set<TestBotRegistrationRequest>();
			var pending = await requests.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && ids.Contains(row.GuildId), token);
			if (pending is null || pending.Decision is not null)
				return Error(409, "That request is no longer pending.");

			if (input.Decision == "approved" && pending.Kind == TestBotRegistrationRequest.RemovalKind)
				return await ApproveRemovalAsync(discord, configured, db, pending.Id, actor, designPreview, localPreview, integrations, logger, token);

			if (input.Decision == "approved" && !localPreview)
			{
				if (!TryId(pending.GuildId, out var guildId) || !TryId(pending.BotId, out var botId)
					|| !TryId(pending.RequesterId, out var requesterId) || !discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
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
			request.ReviewerId = actor;
			request.ReviewedAt = DateTimeOffset.UtcNow;
			try
			{
				if (input.Decision == "approved")
				{
					var entries = db.Set<TestBotRegistryEntry>();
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
					if (!CanApproveAdditionalServer(registered.Where(row => row.GuildId != request.GuildId).ToArray(), request.RequesterId))
						return Error(409, "Only a current maintainer can request another server for an already registered bot.");
					await registry.MutateAsync(new(request.GuildId, request.BotId, [request.RequesterId],
						entry?.Purpose ?? request.Purpose, entry?.LibraryId, entry?.Revision, "save"), actor, token);
				}
				else
					await db.SaveChangesAsync(token);
				await transaction.CommitAsync(token);
				return Results.Json(new { decision = input.Decision });
			}
			catch (TestBotRegistryException ex)
			{
				return Error(ex.StatusCode, ex.Message);
			}
		});
	}

	internal static bool CanRequestRemoval(string[]? maintainers, string requester)
		=> maintainers?.Contains(requester, StringComparer.Ordinal) is true;

	private static async Task<IResult> ApproveRemovalAsync(DiscordClient discord, IReadOnlySet<ulong> configured,
		TrackerDbContext db, Guid id, string actor, bool designPreview, bool localPreview, GuildAppIntegrations integrations,
		ILogger<TestBotRegistryService> logger, CancellationToken token)
	{
		// Serialize review with registration approvals and keep ownership stable while talking to Discord.
		await using (var transaction = await db.Database.BeginTransactionAsync(token))
		{
			await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RosterAssignmentLock})", token);
			var request = await db.Set<TestBotRegistrationRequest>().SingleOrDefaultAsync(row => row.Id == id, token);
			if (request is null || request.Decision is not null || request.Kind != TestBotRegistrationRequest.RemovalKind)
				return Error(409, "That removal request is no longer pending.");
			if (!TryId(request.GuildId, out var guildId) || !configured.Contains(guildId)
				|| !TryId(request.BotId, out var botId) || !TryId(request.RequesterId, out var requesterId)
				|| discord.CurrentUser?.Id == botId)
				return Error(409, "The requested app or server is not eligible for removal.");

			var entries = await db.Set<TestBotRegistryEntry>().FromSql($"""
				SELECT bot.*, bot.xmin FROM "TestBotRegistry" AS bot
				WHERE bot."GuildId" = {request.GuildId} AND bot."BotId" = {request.BotId}
				FOR UPDATE
				""").AsNoTracking().ToArrayAsync(token);
			var entry = entries.SingleOrDefault();
			if (entry is null || !CanRequestRemoval(entry.MaintainerIds, request.RequesterId))
				return Error(409, "The requester is no longer a maintainer in that server.");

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
					var matches = listed.Where(integration => TestBotRetirement.MatchesIntegration(integration, botId)).ToArray();
					if (matches.Length > 1 || matches.Any(integration => TestBotRetirement.MatchesIntegration(integration, self.Id)))
						return Error(409, "Discord did not return a single safe integration match. Review it in Server Settings.");

					var targetMemberId = matches is [var match] ? TestBotRetirement.ReadIntegrationBotId(match) ?? botId : botId;
					DiscordMember? member = null;
					try
					{
						member = await guild.GetMemberAsync(targetMemberId, fetch: true, cancellationToken: deadline.Token);
					}
					catch (NotFoundException ex) when (TestBotRetirement.IsUnknownMember(ex.WebResponse.Response))
					{
					}

					if (member is { IsBot: false } || member?.JoinedAt > request.CreatedAt
						|| (entry.RetiredAt is not null && (member is not null || matches.Length is not 0)))
						return Error(409, "This app’s installation changed after the request. Ask the maintainer to submit a new request.");

					if (matches is [var integration])
						await guild.DeleteIntegrationAsync(integration, deadline.Token);
					else if (member is not null)
						await member.RemoveAsync($"Testing removal approved by {actor} · request {request.Id:D}", deadline.Token);
					else if (listed.Count >= GuildAppIntegrations.SlotLimit)
						return Error(409, "Discord’s integration list is full, so absence can’t be verified. Check Server Settings first.");
					else if (await TestBotRetirement.ReadPresenceAsync(discord, guildId, botId, deadline.Token) is not false)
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
			request.ReviewerId = actor;
			request.ReviewedAt = DateTimeOffset.UtcNow;
			await db.SaveChangesAsync(CancellationToken.None);
			await transaction.CommitAsync(CancellationToken.None);
		}

		// The Discord action and the queue decision are already complete. Retirement is a separate
		// reconciliation so an unavailable second guild cannot undo a successful removal.
		if (!localPreview)
		{
			try
			{
				var request = await db.Set<TestBotRegistrationRequest>().AsNoTracking().SingleAsync(row => row.Id == id, token);
				if (TryId(request.BotId, out var botId))
					await TestBotRetirement.ReconcileAsync(discord, db, configured, botId, actor, token);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Removal was approved for request {RequestId} but retirement reconciliation failed.", id);
			}
		}

		return Results.Json(new { decision = "approved" });
	}

	internal static bool CanApproveAdditionalServer(TestBotRegistryEntry[] otherEntries, string requester)
		=> otherEntries.Length is 0 || otherEntries.Any(row => row.RetiredAt is null && row.MaintainerIds.Contains(requester, StringComparer.Ordinal));

	internal static Task<ManagedBot[]> ListRegisteredAsync(TrackerDbContext db, string user, string[] guilds, CancellationToken token)
		=> db.Set<TestBotRegistryEntry>().FromSql($"""
			SELECT bot.*, bot.xmin
			FROM "TestBotRegistry" AS bot
			WHERE bot."GuildId" = ANY({guilds}) AND bot."RetiredAt" IS NULL AND {user} = ANY(bot."MaintainerIds")
			""").AsNoTracking()
			.OrderBy(row => row.GuildId).ThenBy(row => row.BotId)
			.Select(row => new ManagedBot(row.GuildId, row.BotId, row.Purpose, row.Revision)).ToArrayAsync(token);

	internal static Task<ClaimableBot[]> ListClaimableAsync(TrackerDbContext db, string user, string primary, string[] eligible, string[] ids, CancellationToken token)
		=> db.Set<TestBotJoinEvidence>().FromSql($"""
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

	private static string PreviewServerName(ulong id, ulong primary)
		=> id == primary ? "Primary test server (preview)" : "Playground " + Format(id)[^Math.Min(4, Format(id).Length)..] + " (preview)";

	private static string? BotName(DiscordClient discord, string guildId, string botId)
	{
		if (!TryId(botId, out var id))
			return null;
		if (TryId(guildId, out var guild) && discord.Guilds.TryGetValue(guild, out var server) && !server.IsUnavailable
			&& server.Members.TryGetValue(id, out var member) && member.IsBot)
			return member.DisplayName;
		return discord.UserCache.TryGetValue(id, out var user) && user.IsBot
			? string.IsNullOrWhiteSpace(user.GlobalName) ? user.Username : user.GlobalName
			: null;
	}

	private static string? MemberName(DiscordClient discord, string guildId, string userId)
		=> TryId(guildId, out var guild) && TryId(userId, out var user) && discord.Guilds.TryGetValue(guild, out var server)
			&& server.Members.TryGetValue(user, out var member) ? member.DisplayName : null;

	private static bool TryId(string? value, out ulong id)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id is not 0;

	private static string Format(ulong id) => id.ToString(CultureInfo.InvariantCulture);

	private static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);

	private sealed record TestingServer(string Id, string Name, int AppSlotLimit, int? FreeAppSlots);
	private sealed record BotSubmission(string? Action, string? GuildId, string? BotId, string? Purpose, uint? ExpectedRevision);
	private sealed record BotReview(string? Decision);
}
