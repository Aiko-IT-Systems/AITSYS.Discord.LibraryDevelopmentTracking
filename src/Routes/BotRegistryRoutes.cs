// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class BotRegistryRoutes
{
	private sealed record RegistryAppChannel(string Id, string Name, bool Preview = false);
	private sealed record RegistryIntegrationRemoval(string? GuildId, string? BotId, string? IntegrationId);

	private static async Task<Dictionary<string, RegistryAppChannel[]>?> ReadRegistryAppChannelsAsync(DiscordGuild guild, ulong userId, string[] botIds, ActivitySystemHealth health,
		CancellationToken token)
	{
		try
		{
			if (await guild.TryGetMemberAsync(userId, fetch: true, cancellationToken: token) is not { IsBot: false } member)
				return null;
			var visible = new HashSet<string>(botIds, StringComparer.Ordinal);
			return (await health.ReadGuildChannelsAsync(guild, token))
				.Where(channel => channel.GuildId == guild.Id && channel.Type == ChannelType.Application && channel.ApplicationId is { } id
					&& visible.Contains(DiscordSnowflake.Format(id))
					&& (channel.PermissionsFor(member) & (Permissions.AccessChannels | Permissions.Administrator)) != 0)
				.GroupBy(channel => DiscordSnowflake.Format(channel.ApplicationId!.Value), StringComparer.Ordinal)
				.ToDictionary(group => group.Key, group => group.OrderBy(channel => channel.Name, StringComparer.OrdinalIgnoreCase)
					.Select(channel => new RegistryAppChannel(DiscordSnowflake.Format(channel.Id), channel.Name)).ToArray(), StringComparer.Ordinal);
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
		{
			return null;
		}
	}

	internal static DiscordIntegration? MatchRemovableIntegration(IReadOnlyList<DiscordIntegration> listed,
		ulong botId, ulong integrationId, ulong trackerBotId)
	{
		if (botId is 0 || integrationId is 0 || trackerBotId is 0 || botId == trackerBotId)
			return null;
		var matches = listed.Where(item => BotRetirement.MatchesIntegration(item, botId)).ToArray();
		return matches is [var match] && match.Id == integrationId
			&& !BotRetirement.MatchesIntegration(match, trackerBotId) ? match : null;
	}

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
			|| (ex is OperationCanceledException && !token.IsCancellationRequested))
		{
			// The registry remains available if Discord cannot supply a name.
		}

		cache.Set<string?>(cacheKey, null, TimeSpan.FromSeconds(30));
		return fallback;
	}

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		var guildIds = GetRegistryGuilds(config);

		app.MapGet(ApiV1.Admin + "/bots", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			BotRegistryService registry, IMemoryCache cache, GuildAppIntegrations integrations, GuildEmbeddedApps embeddedApps, ActivitySystemHealth health, string? guildId, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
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
			var evidence = db.Set<BotJoinEvidence>().AsNoTracking()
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
			var integration = !designPreview && bots.Count is not 0 && discord.Guilds.TryGetValue(selectedGuildId, out var selectedGuild)
				&& !selectedGuild.IsUnavailable ? await integrations.ReadAsync(selectedGuild, token) : null;
			var joinBotIds = recentInstallerHints.Select(join => join.BotId).ToHashSet(StringComparer.Ordinal);
			var integrationInstallers = new Dictionary<string, string>(StringComparer.Ordinal);
			var integrationPeople = new List<RegistryMember>();
			if (integration is not null)
			{
				foreach (var bot in bots.Where(bot => bot.RetiredAt is null && !joinBotIds.Contains(bot.BotId)))
				{
					if (!ulong.TryParse(bot.BotId, NumberStyles.None, CultureInfo.InvariantCulture, out var botId)
						|| !integration.Installers.TryGetValue(botId, out var installer))
						continue;

					var installerId = DiscordSnowflake.Format(installer.Id);
					integrationInstallers.Add(bot.BotId, installerId);
					integrationPeople.Add(memberCache?.GetValueOrDefault(installer.Id) is { } member
						? ToRegistryMember(member)
						: new(installerId, installer.Username, installer.GlobalName, installer.AvatarHash, false));
				}
			}
			var people = directory.People.Concat(suggestedPeople).Concat(integrationPeople).DistinctBy(person => person.Id).ToArray();
			var integrationRemovalTargets = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var bot in bots)
			{
				if (designPreview && auth.IsDesignModeActive && bot.RegistrationGuildId == guildId && bot.RetiredAt is null)
					integrationRemovalTargets[bot.BotId] = bot.BotId;
				else if (integration is not null && discord.CurrentUser is { Id: not 0 } self
					&& DiscordSnowflake.TryParseCanonical(bot.BotId, out var botId) && botId != self.Id
					&& integration.FindRemovalTarget(botId, self.Id) is ulong integrationId)
					integrationRemovalTargets[bot.BotId] = DiscordSnowflake.Format(integrationId);
			}
			Dictionary<string, string>? appChannelEligibility = null;
			if (designPreview && auth.IsDesignModeActive && bots.FirstOrDefault(bot => bot.RetiredAt is null) is { } previewBot)
				appChannelEligibility = new(StringComparer.Ordinal) { [previewBot.BotId] = "enabled" };
			if (!designPreview && guildId is not null && bots.Count is not 0
				&& discord.Guilds.TryGetValue(selectedGuildId, out var eligibilityGuild) && !eligibilityGuild.IsUnavailable
				&& await embeddedApps.ReadAsync(eligibilityGuild, token) is { } eligibility)
			{
				appChannelEligibility = new(StringComparer.Ordinal);
				foreach (var bot in bots)
					if (DiscordSnowflake.TryParseCanonical(bot.BotId, out var botId) && eligibility.ByBot.TryGetValue(botId, out var status))
						appChannelEligibility[bot.BotId] = status;
			}
			Dictionary<string, RegistryAppChannel[]>? appChannels = null;
			if (guildId is not null)
			{
				if (designPreview)
				{
					appChannels = [with(StringComparer.Ordinal)];
					if (bots.FirstOrDefault(bot => bot.RetiredAt is null) is { } sample)
						appChannels[sample.BotId] = [new("900000000000000121", "preview-app-channel", true)];
				}
				else if (bots.Count is 0)
					appChannels = [with(StringComparer.Ordinal)];
				else if (context.Items[typeof(ActivitySession)] is ActivitySession session
					&& discord.Guilds.TryGetValue(selectedGuildId, out var channelGuild) && !channelGuild.IsUnavailable)
					appChannels = await ReadRegistryAppChannelsAsync(channelGuild, session.UserId, registeredIds, health, token);
			}
			return Results.Json(new
			{
				guilds,
				libraries,
				bots,
				people,
				directory.BotGuilds,
				suggestions,
				recentInstallerHints,
				integrationInstallers,
				integrationRemovalTargets,
				appChannels,
				appChannelEligibility,
				importAvailable = !designPreview && guildId is not null
			});
		});

		app.MapGet(ApiV1.Admin + "/bots/members", async (HttpContext context, ActivityAuthService auth, string? guildId) =>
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

		app.MapGet(ApiV1.Admin + "/bots/import", async (HttpContext context, ActivityAuthService auth,
			BotRegistryService registry, ILogger<BotRegistryService> logger, string? guildId, CancellationToken token) =>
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
				var registered = (await registry.ReadRegisteredBotIdsAsync([.. bots.Select(bot => bot.Id)],
					[.. guildIds.Select(DiscordSnowflake.Format)], token)).ToHashSet(StringComparer.Ordinal);
				var missing = bots.Where(bot => !registered.Contains(bot.Id)).OrderBy(bot => bot.DisplayName, StringComparer.OrdinalIgnoreCase)
					.ThenBy(bot => bot.Username, StringComparer.OrdinalIgnoreCase).ThenBy(bot => bot.Id, StringComparer.Ordinal).ToArray();
				if (missing.Length > ImportLimit)
					return Results.Conflict(new { message = $"This server has more than {ImportLimit} missing bots. No entries were added." });
				return Results.Json(new { guildId, bots = missing });
			}
			catch (BotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Could not read the bot roster in guild {GuildId}.", selectedGuildId);
				return Results.Json(new { message = "Could not load the server’s bot roster. Try again later." }, statusCode: StatusCodes.Status502BadGateway);
			}
		});

		app.MapPost(ApiV1.Admin + "/bots/import", async (HttpContext context, ActivityAuthService auth,
			BotRegistryService registry, RegistryImportRequest request, ILogger<BotRegistryService> logger, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Sign into Discord to import test bots." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!TryGetAllowedGuild(request.GuildId, guildIds, out var selectedGuildId))
				return Results.NotFound(new { message = "That guild is not configured for the test-bot registry." });
			if (request.BotIds is not { Length: > 0 and <= ImportLimit }
				|| request.BotIds.Any(id => !DiscordSnowflake.TryParseCanonical(id, out _)))
				return Results.BadRequest(new { message = "Choose valid bot accounts from the preview." });
			if (designPreview || !discord.Guilds.TryGetValue(selectedGuildId, out var guild) || guild.IsUnavailable)
				return Results.Conflict(new { message = "The selected server’s members are unavailable." });

			try
			{
				var bots = (await FetchImportsAsync(guild, token)).Select(bot => bot.Id).ToHashSet(StringComparer.Ordinal);
				var reviewed = request.BotIds.Distinct(StringComparer.Ordinal).ToArray();
				var eligible = reviewed.Where(bots.Contains).ToArray();
				var added = await registry.ImportMissingAsync(request.GuildId!, [.. guildIds.Select(DiscordSnowflake.Format)],
					eligible, DiscordSnowflake.Format(session.UserId), token);
				return Results.Json(new { added, skipped = reviewed.Length - added });
			}
			catch (BotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Could not import test bots for guild {GuildId}.", selectedGuildId);
				return Results.Json(new { message = "Could not complete the import. Refresh the registry before retrying." }, statusCode: StatusCodes.Status502BadGateway);
			}
		});

		app.MapPost(ApiV1.Admin + "/bots/remove-integration", async (HttpContext context, ActivityAuthService auth,
			TrackerDbContext db, GuildAppIntegrations integrations, RegistryIntegrationRemoval request, ILogger<BotRegistryService> logger, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Sign into Discord to remove a bot." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!TryGetAllowedGuild(request.GuildId, guildIds, out var guildId))
				return Results.NotFound(new { message = "That server is not configured for the bot registry." });
			if (!DiscordSnowflake.TryParseCanonical(request.BotId, out var botId) || !DiscordSnowflake.TryParseCanonical(request.IntegrationId, out var integrationId))
				return Results.BadRequest(new { message = "Choose a valid bot integration." });

			var configured = guildIds.Select(DiscordSnowflake.Format).ToArray();
			var entries = db.Set<BotRegistryEntry>().AsNoTracking()
				.Where(row => row.BotId == request.BotId && configured.Contains(row.GuildId));
			if (!await entries.AnyAsync(token))
				return Results.NotFound(new { message = "This bot is not registered." });

			if (designPreview)
			{
				if (!auth.IsDesignModeActive || integrationId != botId
					|| !await entries.AnyAsync(row => row.GuildId == request.GuildId && row.RetiredAt == null, token))
					return Results.Conflict(new { message = "That integration is not available in design preview." });
				return Results.Json(new { simulated = true, retired = false });
			}
			if (discord.CurrentUser is not { Id: not 0 } self || !discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
				return Results.Conflict(new { message = "The selected server is unavailable." });
			if (botId == self.Id)
				return Results.BadRequest(new { message = "The tracker bot cannot be removed through Admin." });

			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
			timeout.CancelAfter(TimeSpan.FromSeconds(8));
			var actor = DiscordSnowflake.Format(session.UserId);
			var channelCleanupIncomplete = false;
			try
			{
				var listed = await guild.GetIntegrationsAsync(timeout.Token);
				var match = MatchRemovableIntegration(listed, botId, integrationId, self.Id);
				if (match is null)
				{
					integrations.Invalidate(guildId);
					return Results.Conflict(new { message = "Discord no longer reports that exact bot integration. Refresh the registry before trying again." });
				}
				var memberId = GuildAppIntegrations.ReadIntegrationBotId(match) ?? botId;
				if (memberId == self.Id)
					return Results.BadRequest(new { message = "The tracker bot cannot be removed through Admin." });

				DiscordMember member;
				try
				{
					member = await guild.GetMemberAsync(memberId, fetch: true, cancellationToken: timeout.Token);
				}
				catch (NotFoundException ex) when (BotRetirement.IsUnknownMember(ex.WebResponse.Response))
				{
					return Results.Conflict(new { message = "This app is installed without a bot member to kick. Remove it manually in Discord Server Settings." });
				}
				if (!member.IsBot)
					return Results.Conflict(new { message = "Discord did not return a bot member for this installation." });

				var reason = $"Testing registry removal by {actor}";
				var applicationId = match.Application?.Id ?? 0;
				var cleanupPlan = await BotRemoval.DiscoverAppChannelsAsync(discord, guild, applicationId, logger, timeout.Token);
				await member.RemoveAsync(reason, timeout.Token);
				channelCleanupIncomplete = !await BotRemoval.CleanAppChannelsAsync(discord, guild, applicationId, cleanupPlan, reason, logger, timeout.Token);
			}
			catch (UnauthorizedException)
			{
				return Results.Conflict(new { message = "Discord denied the kick. Check the tracker bot’s permissions and role position." });
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException or Newtonsoft.Json.JsonException
				|| (ex is OperationCanceledException && !token.IsCancellationRequested))
			{
				integrations.Invalidate(guildId);
				logger.LogWarning(ex, "Discord could not confirm registry removal of integration {IntegrationId} in guild {GuildId}.", integrationId, guildId);
				return Results.Json(new { message = "Discord couldn’t confirm removal. Refresh the registry to see whether it is still installed." },
					statusCode: StatusCodes.Status503ServiceUnavailable);
			}

			integrations.Invalidate(guildId);
			logger.LogInformation("Admin {ActorId} kicked bot {BotId} linked to integration {IntegrationId} in guild {GuildId}.", actor, botId, integrationId, guildId);
			var retired = false;
			try
			{
				retired = await BotRetirement.ReconcileAsync(discord, db, guildIds, botId, actor, token);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Bot was kicked from guild {GuildId}, but bot {BotId} retirement reconciliation failed.", guildId, botId);
			}

			return Results.Json(new { simulated = false, retired, channelCleanupIncomplete });
		});

		app.MapPost(ApiV1.Admin + "/bots", async (HttpContext context, ActivityAuthService auth,
			BotRegistryService registry, BotRegistryMutation request, ILogger<BotRegistryService> logger, CancellationToken token) =>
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
				RegistryMember? botProfile = null;
				if (!designPreview && (request.Action is "restore" || (request.Action is "save" && request.ExpectedRevision is null))
					&& ulong.TryParse(row.BotId, NumberStyles.None, CultureInfo.InvariantCulture, out var identityId))
				{
					await WarmBotIdentityAsync(discord, guildIds, identityId, logger, token);
					botProfile = ReadRegisteredPeople(discord, guildIds, guildId, [row]).People.SingleOrDefault(person => person.Id == row.BotId && person.IsBot);
				}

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
				return Results.Json(new
				{
					row.BotId,
					row.MaintainerIds,
					row.Purpose,
					row.LibraryId,
					row.UpdatedAt,
					row.RetiredAt,
					row.LastSeenAt,
					row.Revision,
					row.RegistrationGuildId,
					botProfile
				});
			}
			catch (BotRegistryException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: ex.StatusCode);
			}
		});
	}

	internal static async Task WarmBotIdentityAsync(DiscordClient discord, IReadOnlySet<ulong> allowedGuilds, ulong botId,
		ILogger logger, CancellationToken token, Func<ulong, CancellationToken, Task<DiscordUser>>? fetchUser = null)
	{
		if (discord.UserCache.ContainsKey(botId)
			|| allowedGuilds.Any(guildId => GetAvailableMembers(discord, guildId)?.GetValueOrDefault(botId) is { IsBot: true }))
			return;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(2));
		try
		{
			var user = fetchUser is null
				? await discord.GetUserAsync(botId, cancellationToken: timeout.Token)
				: await fetchUser(botId, timeout.Token);
			if (user is { IsBot: true } && user.Id == botId)
				discord.UserCache.TryAdd(botId, user);
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException
			|| (ex is OperationCanceledException && !token.IsCancellationRequested))
		{
			logger.LogDebug(ex, "Could not resolve the test bot's Discord profile.");
		}
	}

	private const int ImportLimit = 2000;
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, byte> s_activeRosterReads = new();

	private static async Task<RegistryMember[]> FetchImportsAsync(DiscordGuild guild, CancellationToken token)
	{
		if (!s_activeRosterReads.TryAdd(guild.Id, 0))
			throw new BotRegistryException(409, "A roster fetch is already running for this server.");
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		try
		{
			var members = await guild.GetAllMembersAsync(timeout.Token);
			return [.. members.Where(member => member.IsBot).DistinctBy(member => member.Id).Select(ToRegistryMember)];
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested)
		{
			throw new BotRegistryException(504, "The server roster took too long to load. Try again later.");
		}
		finally
		{
			s_activeRosterReads.TryRemove(guild.Id, out _);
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
		foreach (var (value, id) in selectedBots)
			locations.Add(id, [selected]);

		foreach (var guildId in allowedGuilds.Where(id => id != selectedGuildId).Order())
		{
			if (GetAvailableMembers(discord, guildId) is not { } members)
				continue;

			var guild = guildId.ToString(CultureInfo.InvariantCulture);
			foreach (var (value, id) in selectedBots)
				if (members.TryGetValue(value, out var member) && member.IsBot)
					locations[id].Add(guild);
		}

		return locations;
	}

	private static RegistryPeople ReadRegisteredPeople(DiscordClient discord, IReadOnlySet<ulong> allowedGuilds,
		ulong selectedGuildId, IReadOnlyList<BotRegistryRow> bots)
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

		// Global profiles identify bots without claiming that they were seen in a guild.
		foreach (var (id, numericId) in relevantIds)
			if (botIds.Contains(id) && !people.ContainsKey(id)
				&& discord.UserCache.TryGetValue(numericId, out var user) && user.IsBot)
				people.Add(id, new(id, user.Username, user.GlobalName, user.AvatarHash, true));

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
			var registry = scope.ServiceProvider.GetRequiredService<BotRegistryService>();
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
