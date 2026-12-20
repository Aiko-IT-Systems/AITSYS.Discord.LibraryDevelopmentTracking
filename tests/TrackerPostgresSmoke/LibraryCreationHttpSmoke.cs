// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking;
using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Npgsql;

using Octokit;

internal static class LibraryCreationHttpSmoke
{
	internal static async Task VerifyAsync(string connectionString, CancellationToken cancellationToken)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders().AddSimpleConsole().AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Error).SetMinimumLevel(LogLevel.Critical);
		var config = new Config
		{
			DiscordConfig = new()
			{
				AllowLocalDev = true, DiscordGuild = 123456789012345678, DiscordGuilds = [123456789012345679],
				GuildNames = new() { [123456789012345678] = "Fixture Test Server" },
				LibraryDeveloperRoleId = 123456789012345682,
				AllowedGuildIds = [123456789012345678, 123456789012345679],
				LibraryRoleMapping = new() { [123456789012345681] = "Library lifecycle fixture" }
			}
		};
		config.DesignMode.IsActive = true;
		using var discord = new DiscordClient(new DiscordConfiguration
		{
			Token = "tracker-smoke",
			Diagnostics = { UpdateChecks = new() { Disabled = true } },
			Telemetry = { EnableSentry = false }
		});
		builder.Services.AddSingleton(discord);
		builder.Services.AddSingleton(config);
		builder.Services.AddSingleton(new GitHubClient(new ProductHeaderValue("tracker-smoke")));
		builder.Services.AddSingleton<GitHubPullRequestClient>();
		builder.Services.AddMemoryCache();
		builder.Services.AddSingleton<GuildAppIntegrations>();
		builder.Services.AddSingleton<GuildEmbeddedApps>();
		builder.Services.AddSingleton(services => new ActivitySystemHealth(services.GetRequiredService<IServiceScopeFactory>(),
			services.GetRequiredService<ILogger<ActivitySystemHealth>>(), discord, true, () => null));
		builder.Services.AddDistributedMemoryCache();
		builder.Services.AddSingleton<TrackerReadCache>();
		builder.Services.AddSingleton<TrackerUpdates>();
		var redisPort = int.TryParse(Environment.GetEnvironmentVariable("TRACKER_SMOKE_REDIS_PORT"), out var configuredRedisPort)
			&& configuredRedisPort is > 0 and <= 65535 ? configuredRedisPort : (int?)null;
		if (redisPort is { } port)
		{
			builder.Services.AddSingleton<ActivitySessionStore>();
			builder.Services.AddSingleton(services => new TrackerEditPresence($"127.0.0.1:{port}", services.GetRequiredService<ILogger<TrackerEditPresence>>()));
		}
		using var mediaFixture = new TrackerLifecycleHttpSmoke.MediaFixture();
		builder.Services.AddSingleton(mediaFixture.Store);
		builder.Services.AddScoped<TrackerService>();
		builder.Services.AddScoped<BotRegistryService>();
		builder.Services.AddDbContext<TrackerDbContext>(options => options.UseNpgsql(connectionString).AddInterceptors(new SaveFailure()));

		var authType = typeof(ActivityAuthService);
		builder.Services.AddSingleton(authType);
		await using var app = builder.Build();
		var middleware = typeof(DiscordBot).GetMethod("HandleTrackerWriteConflictsAsync", BindingFlags.Static | BindingFlags.NonPublic)!
			.CreateDelegate<Func<HttpContext, RequestDelegate, Task>>();
		app.Use(middleware);
		app.Use((context, next) =>
		{
			if (redisPort.HasValue && context.Request.Headers.TryGetValue("X-Smoke-Presence", out var sessionId)
				&& context.RequestServices.GetRequiredService<ActivitySessionStore>().GetSession(sessionId.ToString()) is { } presenceSession)
				context.Items[typeof(ActivitySession)] = presenceSession;

			if (context.Request.Headers.TryGetValue("X-Smoke-User", out var value) && ulong.TryParse(value, out var userId))
			{
				var now = DateTimeOffset.UtcNow;
				context.Items[typeof(ActivitySession)] = new ActivitySession("smoke-session", userId, "Fixture", null, null,
					new AuthorizationSnapshot(true, false, false, true, false), [config.DiscordConfig.DiscordGuild, .. config.DiscordConfig.DiscordGuilds],
					new StoredDiscordAccessToken("fixture", "Bearer", 3600, "fixture", "identify guilds", now.AddHours(1)),
					new ActivityLaunchContext("fixture", null, null, null, config.DiscordConfig.DiscordGuild, null), now, now.AddHours(1), "Bot Developer");
			}
			return next(context);
		});

		var authorize = typeof(LibraryCreationHttpSmoke).GetMethod(nameof(AuthorizeFixture), BindingFlags.Static | BindingFlags.NonPublic)!
			.MakeGenericMethod(authType).Invoke(null, null);
		var routesType = typeof(ActivityAdminCatalogRoutes);
		routesType.GetMethod("Map", BindingFlags.Static | BindingFlags.NonPublic)!
			.Invoke(null, [app, discord, config.DiscordConfig, true, authorize, AuthorizeReadFixture<ActivityAuthService>()]);

		typeof(DiscordBot).GetMethod("MapTrackerLifecycleRoutes", BindingFlags.Static | BindingFlags.NonPublic)!
			.Invoke(null, [app]);

		DiscordBot.MapLibraryMetadataRoutes(app, config.DiscordConfig, (context, _, id, _) =>
			Task.FromResult(context.Items[typeof(ActivitySession)] is ActivitySession { UserId: 123456789012345690 }
				&& Guid.TryParse(context.Request.Headers["X-Smoke-Assigned-Library"], out var assignedId) && id == assignedId));

		ActivityGuildSettingsRoutes.Map(app, discord, config.DiscordConfig, true, AuthorizeFixture<ActivityAuthService>(), AuthorizeReadFixture<ActivityAuthService>());
		ActivityTestBotSelfService.Map(app, discord, config.DiscordConfig, true, AuthorizeFixture<ActivityAuthService>(), AuthorizeReadFixture<ActivityAuthService>());
		TestingAppChannelRoutes.Map(app, discord, config.DiscordConfig, true);
		if (redisPort.HasValue)
			ActivityEditPresenceRoutes.Map(app, (_, _) => Task.FromResult(false));
		await using (var seedScope = app.Services.CreateAsyncScope())
			await GuildRoleSettings.SeedLegacyAsync(seedScope.ServiceProvider.GetRequiredService<TrackerDbContext>(), config.DiscordConfig, cancellationToken);

		await app.StartAsync(cancellationToken);
		using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
		if (redisPort.HasValue)
			await VerifyLibraryPresenceAsync(app.Services, client, cancellationToken);
		await using (var settingsScope = app.Services.CreateAsyncScope())
			await VerifyServerSettingsAsync(client, settingsScope.ServiceProvider.GetRequiredService<TrackerDbContext>(), cancellationToken);
		await VerifyReadOnlyAdminRoutesAsync(client, cancellationToken);
		await VerifyAdminAppChannelInventoryAsync(client, cancellationToken);
		await using (var appChannelScope = app.Services.CreateAsyncScope())
			await VerifyAppChannelsAsync(client, appChannelScope.ServiceProvider.GetRequiredService<TrackerDbContext>(), cancellationToken);
		await using (var botScope = app.Services.CreateAsyncScope())
			await VerifyAdditionalBotServerAsync(client, botScope.ServiceProvider.GetRequiredService<TrackerDbContext>(), cancellationToken);
		await VerifyUnpublishedVisibilityAsync(app.Services.GetRequiredService<ActivityAuthService>());
		config.DesignMode.IsActive = false;
		var registry = await client.GetFromJsonAsync<JsonElement>("/api/v1/admin/bots", cancellationToken);
		var guilds = registry.GetProperty("guilds");
		if (guilds[0].GetProperty("name").GetString() != "Fixture Test Server"
			|| guilds[0].GetProperty("id").GetString() != "123456789012345678"
			|| guilds[1].GetProperty("name").GetString() != "Server 2")
			throw new InvalidOperationException("The design registry must preserve guild IDs but label servers by name.");
		var directory = await client.GetFromJsonAsync<JsonElement>("/api/v1/admin/bots/members?guildId=123456789012345678", cancellationToken);
		if (directory.GetProperty("available").GetBoolean() || directory.GetProperty("members").GetArrayLength() is not 0 || directory.GetProperty("botGuilds").EnumerateObject().Any()
			|| registry.GetProperty("people").GetArrayLength() is not 0 || registry.GetProperty("botGuilds").EnumerateObject().Any())
			throw new InvalidOperationException("The design registry must not expose any members or live bot locations.");
		using var forbidden = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/bots/members?guildId=123456789012345678");
		forbidden.Headers.Host = "tracker-smoke.invalid";
		using var forbiddenReply = await client.SendAsync(forbidden, cancellationToken);
		using var unknownGuild = await client.GetAsync("/api/v1/admin/bots/members?guildId=123456789012345680", cancellationToken);
		if (forbiddenReply.StatusCode is not HttpStatusCode.Forbidden || unknownGuild.StatusCode is not HttpStatusCode.NotFound)
			throw new InvalidOperationException("The directory must require registry admin access and an allowlisted server.");
		Console.WriteLine("Passed: offline guild labels, admin-only member directory, and allowlisted servers.");
		var registryRoutesType = typeof(BotRegistryRoutes);
		await RegistryMemberCacheSmoke.VerifyAsync(discord, registryRoutesType, cancellationToken);
		var replies = await Task.WhenAll(
			AddAsync(client, "Concurrent A", "SmokeConcurrent", cancellationToken),
			AddAsync(client, "Concurrent B", "smokeconcurrent", cancellationToken));
		using var first = replies[0];
		using var second = replies[1];
		if (!replies.Select(reply => reply.StatusCode).Order().SequenceEqual([HttpStatusCode.Created, HttpStatusCode.Conflict]))
			throw new InvalidOperationException("Concurrent adds should return one 201 and one 409.");

		await using var scope = app.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		await RegistryMemberCacheSmoke.VerifyListingsAsync(db, cancellationToken);
		if (await db.Libraries.CountAsync(library => library.RepositoryUrl != null
			&& library.RepositoryUrl.ToLower() == "https://github.com/testorg/smokeconcurrent", cancellationToken) != 1)
			throw new InvalidOperationException("Concurrent adds should persist exactly one library.");

		await ExpectAsync(client, "Inject repository conflict", HttpStatusCode.Conflict, "Another update changed this tracker", cancellationToken);
		await ExpectAsync(client, "Inject row conflict", HttpStatusCode.Conflict, "Another update changed this tracker", cancellationToken);
		await ExpectAsync(client, "Inject unrelated conflict", HttpStatusCode.InternalServerError, "Could not add that library", cancellationToken);
		Console.WriteLine("Passed: library create HTTP conflicts return 409 and unrelated database failures still return 500.");
		await TrackerLifecycleHttpSmoke.VerifyAsync(client, db, mediaFixture, cancellationToken);
		await LibraryLifecycleHttpSmoke.VerifyAsync(client, db, scope.ServiceProvider.GetRequiredService<TrackerService>(), cancellationToken);
	}

	private static async Task VerifyLibraryPresenceAsync(IServiceProvider services, HttpClient client, CancellationToken token)
	{
		await using var scope = services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var library = new TrackedLibrary { Key = "presence-fixture", Name = "Presence fixture", Language = "C#" };
		var other = new TrackedLibrary { Key = "presence-other", Name = "Other presence fixture", Language = "C#" };
		var published = new TrackedFeature { Key = "presence-public", Title = "Presence public", IsPublic = true };
		var unpublished = new TrackedFeature { Key = "presence-private", Title = "Presence private", IsPublic = false };
		var visible = new FeatureImplementation { Feature = published, Library = library };
		var hidden = new FeatureImplementation { Feature = unpublished, Library = library };
		var unrelated = new FeatureImplementation { Feature = published, Library = other };
		db.Implementations.AddRange(visible, hidden, unrelated);
		await db.SaveChangesAsync(token);

		var user = Newtonsoft.Json.JsonConvert.DeserializeObject<DiscordUser>("""{"id":"123456789012345690","username":"fixture"}""")!;
		var sessions = services.GetRequiredService<ActivitySessionStore>();
		var session = sessions.CreateSession(user, new(true, false, false, true, false), [],
			new("fixture", "Bearer", 3600, "fixture", "identify", DateTimeOffset.UtcNow.AddHours(1)),
			TimeSpan.FromMinutes(1), type: "Library Developer", libraries: [library.Id.ToString()]);
		var leaseTab = Guid.NewGuid();
		var leaseId = Guid.NewGuid();
		var reader = Guid.NewGuid();
		var actor = new TrackerEditPresence.Editor(session.UserId.ToString(), "fixture", "Fixture editor", null);
		var presence = services.GetRequiredService<TrackerEditPresence>();
		foreach (var row in new[] { visible, hidden, unrelated })
			if ((await presence.ClaimAsync(row.Id, leaseTab, leaseId, actor, false, token)).State != "acquired")
				throw new InvalidOperationException("The disposable Redis did not acquire the fixture lease.");

		async Task<HttpResponseMessage> ReadAsync(string path)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, path);
			request.Headers.Add("X-Smoke-Presence", session.SessionId);
			return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
		}
		async Task<Dictionary<Guid, TrackerEditPresence.Editor>> SnapshotAsync(string path)
		{
			using var response = await ReadAsync(path);
			if (response.StatusCode is not HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "text/event-stream"
				|| response.Headers.CacheControl?.NoStore != true)
				throw new InvalidOperationException("Expected a no-store presence stream.");
			using var lines = new StreamReader(await response.Content.ReadAsStreamAsync(token));
			while (await lines.ReadLineAsync(token) is { } line)
				if (line.StartsWith("data:", StringComparison.Ordinal))
					return JsonSerializer.Deserialize<Dictionary<Guid, TrackerEditPresence.Editor>>(line[5..], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
			throw new InvalidOperationException("Missing presence event.");
		}

		var libraryPath = $"/api/v1/activity/libraries/{library.Key}/edit-presence";
		using var otherResponse = await ReadAsync($"/api/v1/activity/libraries/{other.Key}/edit-presence?tab={reader}");
		using var anonymous = await client.GetAsync($"{libraryPath}?tab={reader}", token);
		var listed = await SnapshotAsync($"{libraryPath}?tab={reader}");
		var tracked = await SnapshotAsync($"/api/v1/activity/trackers/{published.Id}/edit-presence?tab={reader}");
		var own = await SnapshotAsync($"{libraryPath}?tab={leaseTab}");
		await presence.ReleaseAsync(visible.Id, actor.Id, leaseTab, leaseId, token);
		var released = await SnapshotAsync($"{libraryPath}?tab={reader}");
		if (otherResponse.StatusCode is not HttpStatusCode.NoContent || anonymous.StatusCode is not HttpStatusCode.NoContent
			|| listed.Count != 1 || listed.GetValueOrDefault(visible.Id) != actor
			|| tracked.Count != 1 || tracked.GetValueOrDefault(visible.Id) != actor || own.Count != 0 || released.Count != 0)
			throw new InvalidOperationException("Libraries and Tracker should share only visible, owned, other-tab editor leases.");

		sessions.RemoveSession(session.SessionId);
		db.Features.RemoveRange(published, unpublished);
		db.Libraries.RemoveRange(library, other);
		await db.SaveChangesAsync(token);
		Console.WriteLine("Passed: shared edit presence, scoped library visibility, own-tab exclusion and release.");
	}

	private static async Task VerifyAdditionalBotServerAsync(HttpClient client, TrackerDbContext db, CancellationToken token)
	{
		const string primary = "123456789012345678";
		const string secondary = "123456789012345679";
		const string owner = "987654321098765430";
		const string stranger = "987654321098765431";
		const string bot = "987654321098765432";
		const string memberPath = "/api/v1/activity/testing/bots/";
		const string reviewPath = "/api/v1/admin/bot-registration-requests/";
		var visibility = memberPath + "registration-visibility?guildId=" + primary + "&applicationId=";
		using var signedOutVisibility = await client.GetAsync(visibility + "900000000000000101", token);
		if (signedOutVisibility.StatusCode is not HttpStatusCode.NotFound)
			throw new InvalidOperationException("Registration visibility requires an Activity session.");
		foreach (var (application, expected) in new[] { ("900000000000000101", JsonValueKind.False),
			("900000000000000102", JsonValueKind.True), ("900000000000000199", JsonValueKind.Null) })
		{
			using var lookup = new HttpRequestMessage(HttpMethod.Get, visibility + application);
			lookup.Headers.Add("X-Smoke-User", owner);
			using var reply = await client.SendAsync(lookup, token);
			reply.EnsureSuccessStatusCode();
			if ((await reply.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("botPublic").ValueKind != expected)
				throw new InvalidOperationException("The registration visibility check must distinguish private, public and unknown.");
		}
		Console.WriteLine("Passed: registration visibility is session-scoped and distinguishes private, public and unknown.");
		db.Add(new BotRegistryEntry
		{
			GuildId = primary, BotId = bot, MaintainerIds = [owner], UpdatedAt = DateTimeOffset.UtcNow, Purpose = "Leave this note unchanged."
		});
		await db.SaveChangesAsync(token);

		using var sameServer = await SubmitAsync(owner, primary);
		using var unrelated = await SubmitAsync(stranger, secondary);
		using var extension = await SubmitAsync(owner, secondary);
		using var duplicate = await SubmitAsync(owner, secondary);
		if (sameServer.StatusCode is not HttpStatusCode.Conflict || unrelated.StatusCode is not HttpStatusCode.OK
			|| extension.StatusCode is not HttpStatusCode.OK || duplicate.StatusCode is not HttpStatusCode.Conflict)
			throw new InvalidOperationException("Unexpected Test Bots submission results: " + string.Join("; ",
				await Task.WhenAll(new[] { sameServer, unrelated, extension, duplicate }.Select(async reply
					=> $"{(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync(token)}"))));

		var pending = await client.GetFromJsonAsync<JsonElement>(reviewPath, token);
		var strangerRequest = pending.EnumerateArray().Single(row => row.GetProperty("requesterId").GetString() == stranger).GetProperty("id").GetGuid();
		var ownerRequest = pending.EnumerateArray().Single(row => row.GetProperty("requesterId").GetString() == owner).GetProperty("id").GetGuid();
		using var deniedUpdate = await SendUpdateAsync(ownerRequest, stranger, "Please wait for a slot.");
		using var blankUpdate = await SendUpdateAsync(ownerRequest, "987654321098765400", " ");
		using var previewUpdate = await SendUpdateAsync(ownerRequest, "987654321098765400", "Please wait for a slot.");
		if (deniedUpdate.StatusCode is not HttpStatusCode.Forbidden || blankUpdate.StatusCode is not HttpStatusCode.BadRequest
			|| previewUpdate.StatusCode is not HttpStatusCode.OK
			|| (await previewUpdate.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("notification").GetString() != "preview"
			|| !await db.Set<BotRegistrationRequest>().AsNoTracking().AnyAsync(row => row.Id == ownerRequest
				&& row.Decision == null && row.ReviewedAt == null && row.ReviewReason == null, token))
			throw new InvalidOperationException("Request updates require an authorized actor and leave preview requests pending.");
		using var blocked = await ApproveAsync(strangerRequest);
		using var approved = await ApproveAsync(ownerRequest);
		var entries = await db.Set<BotRegistryEntry>().AsNoTracking().Where(row => row.BotId == bot).ToArrayAsync(token);
		if (blocked.StatusCode is not HttpStatusCode.Conflict || approved.StatusCode is not HttpStatusCode.OK || entries.Length is not 2
			|| entries.Single(row => row.GuildId == primary).Purpose != "Leave this note unchanged."
			|| !entries.All(row => row.MaintainerIds.SequenceEqual([owner]))
			|| entries.Single(row => row.GuildId == secondary).Purpose != "Second server test")
			throw new InvalidOperationException("Approving another server must require an existing maintainer and leave the original registration intact.");

		using var staleUpdate = await SendUpdateAsync(ownerRequest, "987654321098765400", "Please wait for a slot.");
		if (staleUpdate.StatusCode is not HttpStatusCode.Conflict)
			throw new InvalidOperationException("An update cannot be sent once the request is resolved.");
		Console.WriteLine("Passed: real self-service HTTP can add a second server without changing the existing registration.");
		Console.WriteLine("Passed: staff-only preview updates leave the request pending and reject resolved requests.");

		async Task<HttpResponseMessage> SendUpdateAsync(Guid requestId, string viewer, string reason)
		{
			using var update = new HttpRequestMessage(HttpMethod.Post, reviewPath + requestId)
			{
				Content = JsonContent.Create(new { decision = "update", reason, requesterId = stranger })
			};
			update.Headers.Add("X-Smoke-User", viewer);
			if (viewer == stranger)
				update.Headers.Host = "tracker-viewer.invalid";
			return await client.SendAsync(update, token);
		}

		using var signedOutRead = await MarkUpdatesReadAsync(null, [ownerRequest]);
		using var otherRead = await MarkUpdatesReadAsync(stranger, [ownerRequest]);
		using var invalidRead = await MarkUpdatesReadAsync(owner, []);
		if (signedOutRead.StatusCode is not HttpStatusCode.Forbidden || otherRead.StatusCode is not HttpStatusCode.NoContent
			|| invalidRead.StatusCode is not HttpStatusCode.BadRequest
			|| (await ReadOwnerHistoryAsync()).GetProperty("updateReadAt").ValueKind is not JsonValueKind.Null)
			throw new InvalidOperationException("Request updates are read only by their owner and require a valid session and request IDs.");

		using var ownRead = await MarkUpdatesReadAsync(owner, [ownerRequest]);
		var readHistory = await ReadOwnerHistoryAsync();
		if (ownRead.StatusCode is not HttpStatusCode.NoContent || readHistory.GetProperty("decision").GetString() != "approved"
			|| readHistory.GetProperty("updateReadAt").ValueKind is not JsonValueKind.String)
			throw new InvalidOperationException("A fresh history response must show the saved read state without removing the reviewed request.");
		Console.WriteLine("Passed: Inbox HTTP reads persist, are owner-scoped, and preserve request history.");

		async Task<HttpResponseMessage> MarkUpdatesReadAsync(string? viewer, Guid[] ids)
		{
			using var request = new HttpRequestMessage(HttpMethod.Put, memberPath + "request-updates/read")
			{
				Content = JsonContent.Create(new { ids })
			};
			if (viewer is not null)
				request.Headers.Add("X-Smoke-User", viewer);
			return await client.SendAsync(request, token);
		}

		async Task<JsonElement> ReadOwnerHistoryAsync()
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, memberPath);
			request.Headers.Add("X-Smoke-User", owner);
			using var response = await client.SendAsync(request, token);
			response.EnsureSuccessStatusCode();
			var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>(token);
			return snapshot.GetProperty("requests").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == ownerRequest);
		}

		using var removeAsViewer = await RemoveIntegrationAsync(secondary, bot, "tracker-viewer.invalid");
		using var unconfiguredRemoval = await RemoveIntegrationAsync("123456789012345680", bot);
		using var incorrectIntegration = await RemoveIntegrationAsync(secondary, stranger);
		using var previewRemoval = await RemoveIntegrationAsync(secondary, bot);
		if (removeAsViewer.StatusCode is not HttpStatusCode.Forbidden || unconfiguredRemoval.StatusCode is not HttpStatusCode.NotFound
			|| incorrectIntegration.StatusCode is not HttpStatusCode.Conflict || previewRemoval.StatusCode is not HttpStatusCode.OK
			|| !(await previewRemoval.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("simulated").GetBoolean()
			|| await db.Set<BotRegistryEntry>().AnyAsync(row => row.BotId == bot && row.RetiredAt != null, token))
			throw new InvalidOperationException("Registry removal must reject viewers, the wrong server or integration, and simulate only in preview.");
		Console.WriteLine("Passed: registry removal is admin-only and preview leaves Discord and registry data unchanged.");

		async Task<HttpResponseMessage> RemoveIntegrationAsync(string guildId, string integrationId, string? host = null)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/bots/remove-integration")
			{
				Content = JsonContent.Create(new { guildId, botId = bot, integrationId })
			};
			if (host is not null)
				request.Headers.Host = host;
			request.Headers.Add("X-Smoke-User", "987654321098765400");
			return await client.SendAsync(request, token);
		}

		using var forbiddenRemoval = await SubmitAsync(stranger, primary, "request-removal");
		using var malformedRemoval = await SubmitAsync(owner, primary, "request-removal", new string('a', 501));
		using var requestedRemoval = await SubmitAsync(owner, primary, "request-removal", "Done testing");
		using var duplicateRemoval = await SubmitAsync(owner, primary, "request-removal");
		if (forbiddenRemoval.StatusCode is not HttpStatusCode.Forbidden || malformedRemoval.StatusCode is not HttpStatusCode.BadRequest
			|| requestedRemoval.StatusCode is not HttpStatusCode.OK || duplicateRemoval.StatusCode is not HttpStatusCode.Conflict)
			throw new InvalidOperationException("Removal requests must be limited to current maintainers and reject invalid or duplicate requests.");

		var removalQueue = await client.GetFromJsonAsync<JsonElement>(reviewPath, token);
		var removalId = removalQueue.EnumerateArray().Single(row => row.GetProperty("kind").GetString() == "removal"
			&& row.GetProperty("purpose").GetString() == "Done testing").GetProperty("id").GetGuid();
		var removalEntry = entries.Single(row => row.GuildId == primary);
		await db.Set<BotRegistryEntry>().Where(row => row.BotId == bot)
			.ExecuteUpdateAsync(update => update.SetProperty(row => row.MaintainerIds, new[] { stranger }), token);
		using var outdatedApproval = await ApproveAsync(removalId);
		if (outdatedApproval.StatusCode is not HttpStatusCode.Conflict)
			throw new InvalidOperationException("Staff approval must reject removal once maintenance changes.");
		await db.Set<BotRegistryEntry>().Where(row => row.BotId == bot)
			.ExecuteUpdateAsync(update => update.SetProperty(row => row.MaintainerIds, removalEntry.MaintainerIds), token);
		using var previewApproval = await ApproveAsync(removalId);
		using var repeatedApproval = await ApproveAsync(removalId);
		var savedRemoval = await db.Set<BotRegistrationRequest>().AsNoTracking().SingleAsync(row => row.Id == removalId, token);
		if (previewApproval.StatusCode is not HttpStatusCode.OK || repeatedApproval.StatusCode is not HttpStatusCode.Conflict
			|| savedRemoval.Decision != "approved" || savedRemoval.ReviewerId != "987654321098765400"
			|| await db.Set<BotRegistryEntry>().AnyAsync(row => row.BotId == bot && row.RetiredAt != null, token))
			throw new InvalidOperationException("Preview must review removal once without retiring or touching a live bot.");
		Console.WriteLine("Passed: maintainer-only removal requests, duplicate rejection, rechecked ownership, and offline review.");

		const string batchBot = "987654321098765433";
		db.Add(new BotRegistryEntry
		{
			GuildId = primary, BotId = batchBot, MaintainerIds = [owner], UpdatedAt = DateTimeOffset.UtcNow
		});
		await db.SaveChangesAsync(token);
		using var forbiddenBatch = await BatchAsync(stranger, primary, secondary);
		using var invalidBatch = await BatchAsync(owner, primary, "987654321098765439");
		if (forbiddenBatch.StatusCode is not HttpStatusCode.Forbidden || invalidBatch.StatusCode is not HttpStatusCode.BadRequest
			|| await db.Set<BotRegistrationRequest>().AnyAsync(row => row.BotId == batchBot, token))
			throw new InvalidOperationException("A mixed invalid or unauthorized batch must save no requests.");

		using var batched = await BatchAsync(owner, primary, secondary, secondary);
		using var batchedDuplicate = await BatchAsync(owner, primary, secondary);
		var batchRows = await db.Set<BotRegistrationRequest>().AsNoTracking()
			.Where(row => row.BotId == batchBot).ToArrayAsync(token);
		if (batched.StatusCode is not HttpStatusCode.OK || batchedDuplicate.StatusCode is not HttpStatusCode.Conflict
			|| batchRows.Length is not 2 || !batchRows.Select(row => row.GuildId).Order().SequenceEqual([primary, secondary])
			|| batchRows.Any(row => row.Kind != BotRegistrationRequest.RemovalKind))
			throw new InvalidOperationException("Batch removal must queue one independent request per server without a second registration.");

		using var newDetails = await EditAsync(owner, null, "Cross-server purpose");
		var savedDetails = await db.Set<BotRegistryEntry>().AsNoTracking()
			.SingleAsync(row => row.GuildId == secondary && row.BotId == batchBot, token);
		if (newDetails.StatusCode is not HttpStatusCode.OK || savedDetails.MaintainerIds.Length is not 0)
			throw new InvalidOperationException("Cross-server edit can add details without copying ownership.");

		await db.Set<BotRegistryEntry>().Where(row => row.GuildId == secondary && row.BotId == batchBot)
			.ExecuteUpdateAsync(update => update.SetProperty(row => row.MaintainerIds, new[] { stranger }), token);
		savedDetails = await db.Set<BotRegistryEntry>().AsNoTracking()
			.SingleAsync(row => row.GuildId == secondary && row.BotId == batchBot, token);
		using var staleEdit = await EditAsync(owner, null, "Stale edit");
		using var liveEdit = await EditAsync(owner, savedDetails.Revision, "Updated cross-server purpose");
		var edited = await db.Set<BotRegistryEntry>().AsNoTracking()
			.SingleAsync(row => row.GuildId == secondary && row.BotId == batchBot, token);
		if (staleEdit.StatusCode is not HttpStatusCode.Conflict || liveEdit.StatusCode is not HttpStatusCode.OK
			|| edited.Purpose != "Updated cross-server purpose" || !edited.MaintainerIds.SequenceEqual([stranger]))
			throw new InvalidOperationException("Cross-server edit must check revisions without changing existing maintainer assignments.");

		using var firstReview = await ApproveAsync(batchRows.Single(row => row.GuildId == primary).Id);
		if (firstReview.StatusCode is not HttpStatusCode.OK
			|| await db.Set<BotRegistrationRequest>().CountAsync(row => row.BotId == batchBot && row.Decision == "approved", token) is not 1)
			throw new InvalidOperationException("Approving one server must leave the other pending.");
		using var secondReview = await ApproveAsync(batchRows.Single(row => row.GuildId == secondary).Id);
		if (secondReview.StatusCode is not HttpStatusCode.OK)
			throw new InvalidOperationException("An active maintainer can request removal from either server, even if another maintainer is assigned there.");

		Console.WriteLine("Passed: atomic multi-server removal and review, cross-server edits, stale conflicts, and preserved maintainer assignments.");

		async Task<HttpResponseMessage> EditAsync(string user, uint? expectedRevision, string purpose)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, memberPath)
			{
				Content = JsonContent.Create(new { action = "edit", guildId = secondary, botId = batchBot, purpose, expectedRevision })
			};
			request.Headers.Add("X-Smoke-User", user);
			return await client.SendAsync(request, token);
		}

		async Task<HttpResponseMessage> BatchAsync(string user, params string[] guildIds)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, memberPath)
			{
				Content = JsonContent.Create(new { action = "request-removal", guildIds, botId = batchBot, purpose = "Finished testing" })
			};
			request.Headers.Add("X-Smoke-User", user);
			return await client.SendAsync(request, token);
		}

		async Task<HttpResponseMessage> ApproveAsync(Guid id)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, reviewPath + id)
			{
				Content = JsonContent.Create(new { decision = "approved" })
			};
			request.Headers.Add("X-Smoke-User", "987654321098765400");
			return await client.SendAsync(request, token);
		}

		async Task<HttpResponseMessage> SubmitAsync(string user, string guild, string action = "request", string purpose = "Second server test")
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, memberPath)
			{
				Content = JsonContent.Create(new { action, guildId = guild, botId = bot, purpose })
			};
			request.Headers.Add("X-Smoke-User", user);
			return await client.SendAsync(request, token);
		}
	}

	private static async Task VerifyUnpublishedVisibilityAsync(ActivityAuthService auth)
	{
		const ulong guildId = 123456789012345679;
		var now = DateTimeOffset.UtcNow;
		var context = new DefaultHttpContext();
		context.Request.Host = new HostString("tracker-smoke.invalid");
		var session = new ActivitySession("smoke-session", 123456789012345699, "Viewer", null, null,
			new AuthorizationSnapshot(true, false, false, true, false), [guildId],
			new StoredDiscordAccessToken("fixture", "Bearer", 3600, "fixture", "identify guilds", now.AddHours(1)),
			new ActivityLaunchContext("fixture", null, null, null, guildId, null), now, now.AddHours(1), "Bot Developer");
		context.Items[typeof(ActivitySession)] = session;
		if (await DiscordBot.CanViewUnpublishedActivityFeaturesAsync(context, auth))
			throw new InvalidOperationException("The launch server and a Bot Developer session label cannot grant unpublished access.");

		var staffContext = new DefaultHttpContext();
		staffContext.Request.Host = context.Request.Host;
		staffContext.Items[typeof(ActivitySession)] = session with { UserId = 856780995629154305, Type = "Admin" };
		if (!await DiscordBot.CanViewUnpublishedActivityFeaturesAsync(staffContext, auth))
			throw new InvalidOperationException("Admin access should remain independent of developer grants.");
		var admin = (ActivitySession)staffContext.Items[typeof(ActivitySession)]!;
		var launch = await auth.CompleteSessionResponseAsync(admin, admin.ToResponse(), default);
		if (launch.StartingPage is not GuildRoleSettings.ManageAppsStartingPage || !launch.HideTrackerTab
			|| await DiscordBot.CanReadActivityDocsAsync(staffContext, auth))
			throw new InvalidOperationException("The selected launch server must choose Manage Apps and hide Docs, even for an otherwise eligible viewer.");
		foreach (var elsewhere in new[] { admin with { LaunchContext = null }, admin with { LaunchContext = admin.LaunchContext! with { GuildId = 123456789012345678 } } })
		{
			staffContext.Items[typeof(ActivitySession)] = elsewhere;
			var response = await auth.CompleteSessionResponseAsync(elsewhere, elsewhere.ToResponse(), default);
			if (response.StartingPage is not GuildRoleSettings.TrackerStartingPage || response.HideTrackerTab
				|| !await DiscordBot.CanReadActivityDocsAsync(staffContext, auth))
				throw new InvalidOperationException("Other servers and DMs must keep their own landing and Docs behavior.");
		}
		Console.WriteLine("Passed: launch context, unpublished access, per-server starting page, and Docs permissions.");
	}

	private static async Task VerifyAppChannelsAsync(HttpClient client, TrackerDbContext db, CancellationToken token)
	{
		const string server = "123456789012345679";
		const string settings = "/api/v1/admin/servers/" + server + "/settings";
		const string endpoint = "/api/v1/activity/testing/app-channels/" + server;
		var snapshot = await client.GetFromJsonAsync<JsonElement>(settings, token);
		var placement = snapshot.GetProperty("categories").EnumerateArray().Select(category => category.GetProperty("id").GetString()).ToArray();
		var revision = snapshot.GetProperty("revision").GetUInt32();
		using var bad = await client.PutAsJsonAsync(settings, new { expectedRevision = revision,
			allowAppChannelCreation = true, appChannelCategoryId = "1" }, token);
		if (bad.StatusCode != HttpStatusCode.BadRequest)
			throw new InvalidOperationException("App channel placement must be confined to its server.");
		using var set = await client.PutAsJsonAsync(settings, new { expectedRevision = revision,
			userRoleId = snapshot.GetProperty("userRoleId").GetString(),
			allowAppChannelCreation = true, allowAppChannelCategories = true,
			appChannelCategoryId = placement[0], appChannelBeforeCategoryId = placement[1] }, token);
		set.EnsureSuccessStatusCode();
		using var unauthenticated = await client.GetAsync(endpoint, token);
		if (unauthenticated.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("The design fixture must still require a session.");

		async Task<HttpResponseMessage> SendAsync(HttpMethod method, object? body = null, string user = "987654321098765400")
		{
			using var request = new HttpRequestMessage(method, endpoint);
			request.Headers.Add("X-Smoke-User", user);
			if (body is not null)
				request.Content = JsonContent.Create(body);
			return await client.SendAsync(request, token);
		}

		using var created = await SendAsync(HttpMethod.Post, new { name = "Fixture Apps", category = true, @private = true,
			appIds = new[] { "900000000000000101", "900000000000000102" }, guestIds = new[] { "987654321098765401" } });
		created.EnsureSuccessStatusCode();
		using var found = await SendAsync(HttpMethod.Get);
		found.EnsureSuccessStatusCode();
		var channels = (await found.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		var category = channels.Single(channel => channel.GetProperty("isCategory").GetBoolean());
		var categoryId = category.GetProperty("id").GetString();
		if (channels.Length is not 3 || channels.Any(channel => !channel.GetProperty("isPrivate").GetBoolean())
			|| channels.Count(channel => channel.GetProperty("parentId").GetString() == categoryId) is not 2)
			throw new InvalidOperationException("The preview category must contain two private channels.");
		using var other = await SendAsync(HttpMethod.Get, user: "987654321098765402");
		if ((await other.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").GetArrayLength() is not 0)
			throw new InvalidOperationException("One preview user must not see another user's sample channels.");
		var add = new { targetCategoryId = categoryId, categoryRevision = category.GetProperty("revision").GetString(),
			name = "more-testing", appIds = new[] { "900000000000000102" } };
		using var rejectedAdd = await SendAsync(HttpMethod.Post, add, "987654321098765402");
		if (rejectedAdd.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("Another preview user cannot add an app channel to the category.");
		using var added = await SendAsync(HttpMethod.Post, add);
		added.EnsureSuccessStatusCode();
		using var staleAdd = await SendAsync(HttpMethod.Post, add);
		if (staleAdd.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("A stale category add must be rejected.");
		using var withExtra = await SendAsync(HttpMethod.Get);
		var snapshotAfterAdd = await withExtra.Content.ReadFromJsonAsync<JsonElement>(token);
		var expanded = snapshotAfterAdd.GetProperty("channels").EnumerateArray().ToArray();
		var extra = expanded.Single(channel => channel.GetProperty("name").GetString() == "more-testing");
		if (extra.GetProperty("parentId").GetString() != categoryId || !extra.GetProperty("isPrivate").GetBoolean()
			|| extra.GetProperty("guestIds").EnumerateArray().Single().GetString() != "987654321098765401")
			throw new InvalidOperationException("A new channel must inherit the category's privacy and allowlist.");
		var moveSnapshot = snapshotAfterAdd;
		var defaultId = moveSnapshot.GetProperty("defaultCategoryId").GetString();
		var move = new { moveOnly = true, channelId = extra.GetProperty("id").GetString(),
			revision = extra.GetProperty("revision").GetString(), targetCategoryId = defaultId,
			categoryRevision = moveSnapshot.GetProperty("defaultCategoryRevision").GetString() };
		using var rejectedMove = await SendAsync(HttpMethod.Post, move, "987654321098765402");
		if (rejectedMove.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("Another preview user cannot move the app channel.");
		using var noDestination = await SendAsync(HttpMethod.Post, move with { targetCategoryId = (string?)null });
		if (noDestination.StatusCode != HttpStatusCode.BadRequest)
			throw new InvalidOperationException("Moving cannot clear the category.");
		using var staleDestination = await SendAsync(HttpMethod.Post, move with { categoryRevision = "old" });
		if (staleDestination.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("Moving requires a fresh destination revision.");
		using var moved = await SendAsync(HttpMethod.Post, move);
		moved.EnsureSuccessStatusCode();
		using var movedSnapshot = await SendAsync(HttpMethod.Get);
		var movedItems = (await movedSnapshot.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		var movedRow = movedItems.Single(channel => channel.GetProperty("name").GetString() == "more-testing");
		var custom = movedItems.Single(channel => channel.GetProperty("id").GetString() == categoryId);
		if (movedRow.GetProperty("parentId").GetString() != defaultId || !movedRow.GetProperty("isPrivate").GetBoolean()
			|| movedRow.GetProperty("guestIds").EnumerateArray().Single().GetString() != "987654321098765401")
			throw new InvalidOperationException("Moving to the default category must preserve private access.");
		using var movedBack = await SendAsync(HttpMethod.Post, move with { revision = movedRow.GetProperty("revision").GetString(),
			targetCategoryId = categoryId, categoryRevision = custom.GetProperty("revision").GetString() });
		movedBack.EnsureSuccessStatusCode();
		using var afterMove = await SendAsync(HttpMethod.Get);
		var restored = (await afterMove.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		if (restored.Single(channel => channel.GetProperty("name").GetString() == "more-testing").GetProperty("parentId").GetString() != categoryId)
			throw new InvalidOperationException("Moving to the custom category must preserve the channel ID and restore its parent.");
		category = restored.Single(channel => channel.GetProperty("isCategory").GetBoolean());
		using var publicFixture = await SendAsync(HttpMethod.Post, new { name = "public-fixture", appIds = new[] { "900000000000000101" } });
		publicFixture.EnsureSuccessStatusCode();
		using var beforeSync = await SendAsync(HttpMethod.Get);
		var beforeSyncItems = (await beforeSync.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		var publicRow = beforeSyncItems.Single(channel => channel.GetProperty("name").GetString() == "public-fixture");
		var choice = publicRow.GetProperty("moveCategories").EnumerateArray().Single(option => option.GetProperty("id").GetString() == categoryId);
		if (!choice.GetProperty("accessDiffers").GetBoolean() || choice.GetProperty("canKeepAccess").GetBoolean()
			|| !choice.GetProperty("canUseCategoryAccess").GetBoolean())
			throw new InvalidOperationException("Public to private moves must explicitly adopt the private category’s access.");
		var syncMove = move with { channelId = publicRow.GetProperty("id").GetString(), revision = publicRow.GetProperty("revision").GetString(),
			targetCategoryId = categoryId, categoryRevision = category.GetProperty("revision").GetString() };
		using var unsafeMove = await SendAsync(HttpMethod.Post, syncMove);
		if (unsafeMove.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("A public channel cannot keep public access in a private category.");
		using var syncedMove = await SendAsync(HttpMethod.Post, new { syncMove.moveOnly, syncMove.channelId,
			syncMove.revision, syncMove.targetCategoryId, syncMove.categoryRevision, useCategoryAccess = true });
		syncedMove.EnsureSuccessStatusCode();
		using var afterSync = await SendAsync(HttpMethod.Get);
		var syncedRow = (await afterSync.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray()
			.Single(channel => channel.GetProperty("id").GetString() == syncMove.channelId);
		if (syncedRow.GetProperty("parentId").GetString() != categoryId || !syncedRow.GetProperty("isPrivate").GetBoolean()
			|| syncedRow.GetProperty("guestIds").EnumerateArray().Single().GetString() != "987654321098765401")
			throw new InvalidOperationException("An explicit sync must apply the destination’s private access to the same channel.");
		using var deleteFixture = await SendAsync(HttpMethod.Post, new { delete = true, syncMove.channelId, revision = syncedRow.GetProperty("revision").GetString() });
		deleteFixture.EnsureSuccessStatusCode();
		using var afterFixture = await SendAsync(HttpMethod.Get);
		category = (await afterFixture.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray()
			.Single(channel => channel.GetProperty("isCategory").GetBoolean());
		var edit = new { channelId = categoryId, revision = category.GetProperty("revision").GetString(), @private = false };
		using var updated = await SendAsync(HttpMethod.Post, edit);
		updated.EnsureSuccessStatusCode();
		using var stale = await SendAsync(HttpMethod.Post, edit);
		if (stale.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("A stale app channel access edit must be rejected.");
		using var synced = await client.PostAsync("/api/v1/admin/servers/" + server + "/app-channels/sync", null, token);
		synced.EnsureSuccessStatusCode();
		using var staleDelete = await SendAsync(HttpMethod.Post, new { delete = true, channelId = categoryId, revision = category.GetProperty("revision").GetString() });
		if (staleDelete.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("Stale category deletion must be rejected.");
		using var current = await SendAsync(HttpMethod.Get);
		var currentItems = (await current.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		var currentCategory = currentItems.Single(channel => channel.GetProperty("isCategory").GetBoolean());
		var editDelete = new { delete = true, channelId = categoryId, revision = currentCategory.GetProperty("revision").GetString() };
		using var rejectedDelete = await SendAsync(HttpMethod.Post, editDelete, "987654321098765402");
		if (rejectedDelete.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("A different preview user cannot delete another user's category.");
		using var deleted = await SendAsync(HttpMethod.Post, editDelete);
		deleted.EnsureSuccessStatusCode();
		if ((await deleted.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("deleted").GetInt32() is not 4)
			throw new InvalidOperationException("A confirmed category delete must include its three app channels.");
		using var afterDelete = await SendAsync(HttpMethod.Get);
		if ((await afterDelete.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").GetArrayLength() is not 0)
			throw new InvalidOperationException("Deleted app channels must not remain in the preview.");
		var newApp = new { name = "rename-fixture", appIds = new[] { "900000000000000101" }, @private = true, guestIds = new[] { "987654321098765401" } };
		using var renameFixture = await SendAsync(HttpMethod.Post, newApp);
		renameFixture.EnsureSuccessStatusCode();
		using var renameSnapshot = await SendAsync(HttpMethod.Get);
		var renameRow = (await renameSnapshot.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().Single();
		var rename = new { channelId = renameRow.GetProperty("id").GetString(), revision = renameRow.GetProperty("revision").GetString(),
			name = "renamed-fixture", renameOnly = true };
		using var invalidRename = await SendAsync(HttpMethod.Post, rename with { name = "Bad Name" });
		using var foreignRename = await SendAsync(HttpMethod.Post, rename, "987654321098765402");
		if (invalidRename.StatusCode != HttpStatusCode.BadRequest || foreignRename.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("App channel renaming must validate the name and session scope.");
		using var renamed = await SendAsync(HttpMethod.Post, rename);
		renamed.EnsureSuccessStatusCode();
		using var staleRename = await SendAsync(HttpMethod.Post, rename);
		if (staleRename.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("App channel renaming must invalidate the previous revision.");
		using var foundRenamed = await SendAsync(HttpMethod.Get);
		var updatedRename = (await foundRenamed.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().Single();
		if (updatedRename.GetProperty("name").GetString() != rename.name
			|| updatedRename.GetProperty("appId").GetString() != newApp.appIds[0]
			|| updatedRename.GetProperty("parentId").GetString() != placement[0]
			|| !updatedRename.GetProperty("isPrivate").GetBoolean()
			|| updatedRename.GetProperty("guestIds").EnumerateArray().Single().GetString() != newApp.guestIds[0])
			throw new InvalidOperationException("Rename-only must preserve the bot, category, privacy and allowed members.");
		using var duplicateSibling = await SendAsync(HttpMethod.Post, newApp);
		duplicateSibling.EnsureSuccessStatusCode();
		using var duplicateRename = await SendAsync(HttpMethod.Post, rename with { name = newApp.name, revision = updatedRename.GetProperty("revision").GetString() });
		if (duplicateRename.StatusCode != HttpStatusCode.Conflict)
			throw new InvalidOperationException("The new name must not collide with another channel in the same category.");
		using var renameCleanupSnapshot = await SendAsync(HttpMethod.Get);
		foreach (var item in (await renameCleanupSnapshot.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray())
		{
			using var cleanup = await SendAsync(HttpMethod.Post, new { channelId = item.GetProperty("id").GetString(),
				revision = item.GetProperty("revision").GetString(), delete = true });
			cleanup.EnsureSuccessStatusCode();
		}
		Console.WriteLine("Passed: rename preserves app channel access, rejects invalid/duplicate names and stale revisions.");

		using var emptyCategory = await SendAsync(HttpMethod.Post, new { name = "Empty Apps", category = true, @private = true });
		emptyCategory.EnsureSuccessStatusCode();
		using var foundEmpty = await SendAsync(HttpMethod.Get);
		var empty = (await foundEmpty.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().Single();
		if (!empty.GetProperty("isCategory").GetBoolean() || !empty.GetProperty("canAddChannel").GetBoolean() || !empty.GetProperty("editable").GetBoolean())
			throw new InvalidOperationException("An empty category has its own add and access actions.");
		using var optionRequest = new HttpRequestMessage(HttpMethod.Get, endpoint + "/member-options");
		optionRequest.Headers.Add("X-Smoke-User", "987654321098765400");
		using var memberOptions = await client.SendAsync(optionRequest, token);
		memberOptions.EnsureSuccessStatusCode();
		var options = (await memberOptions.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("members");
		if (memberOptions.Headers.CacheControl?.NoStore is not true || options.GetArrayLength() is not 3
			|| !options.EnumerateArray().Any(option => option.GetProperty("username").GetString() == "mika"))
			throw new InvalidOperationException("The private member-options route returns only preview fixtures and forbids HTTP caching.");
		using var otherOptions = new HttpRequestMessage(HttpMethod.Get, "/api/v1/activity/testing/app-channels/999999999999999999/member-options");
		otherOptions.Headers.Add("X-Smoke-User", "987654321098765400");
		using var outOfScope = await client.SendAsync(otherOptions, token);
		if (outOfScope.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("Preload must not expose any unconfigured server roster.");
		using var lookup = new HttpRequestMessage(HttpMethod.Get, endpoint + "/members?q=mi");
		lookup.Headers.Add("X-Smoke-User", "987654321098765400");
		using var matching = await client.SendAsync(lookup, token);
		matching.EnsureSuccessStatusCode();
		if ((await matching.Content.ReadFromJsonAsync<JsonElement>(token)).GetArrayLength() is not 2)
			throw new InvalidOperationException("Member autocomplete has bounded server-member matches.");
		using var viewOnlyChannel = await SendAsync(HttpMethod.Post, new { targetCategoryId = empty.GetProperty("id").GetString(),
			categoryRevision = empty.GetProperty("revision").GetString(), name = "view-only-app", appIds = new[] { "900000000000000101" } });
		viewOnlyChannel.EnsureSuccessStatusCode();
		// In a separate preview session, own a sample tracker channel and a category containing one.
		const string protectionUser = "987654321098765403";
		var trackerId = DiscordSnowflake.Format(TrackerAppChannelProtection.PreviewTrackerId);
		using var protectedStandalone = await SendAsync(HttpMethod.Post, new { name = "protected-tracker", @private = true,
			appIds = new[] { trackerId } }, protectionUser);
		protectedStandalone.EnsureSuccessStatusCode();
		using var protectedCategory = await SendAsync(HttpMethod.Post, new { name = "Protected Category", category = true, @private = true,
			appIds = new[] { trackerId, "900000000000000101" } }, protectionUser);
		protectedCategory.EnsureSuccessStatusCode();
		using var protectedList = await SendAsync(HttpMethod.Get, user: protectionUser);
		var protectedRows = (await protectedList.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		var protectionTargets = protectedRows.Where(row => row.GetProperty("protected").GetBoolean()).ToArray();
		if (protectedRows.Length != 4 || protectionTargets.Length != 3 || protectionTargets.Count(row => row.GetProperty("isCategory").GetBoolean()) != 1
			|| protectionTargets.Any(row => row.GetProperty("editable").GetBoolean() || row.GetProperty("deletable").GetBoolean()
				|| row.GetProperty("canAddChannel").GetBoolean()))
			throw new InvalidOperationException("Protected tracker channels and their parent category stay visible without mutation capabilities.");
		foreach (var target in protectionTargets)
		{
			var protectedId = target.GetProperty("id").GetString();
			using var blockedEdit = await SendAsync(HttpMethod.Post, new { channelId = protectedId, @private = false }, protectionUser);
			using var blockedDelete = await SendAsync(HttpMethod.Post, new { channelId = protectedId, delete = true }, protectionUser);
			if (blockedEdit.StatusCode != HttpStatusCode.Forbidden || blockedDelete.StatusCode != HttpStatusCode.Forbidden)
				throw new InvalidOperationException("Tracker channel protections must block direct edits/deletes and category cascades before revisions are checked.");
		}
		using var unchanged = await SendAsync(HttpMethod.Get, user: protectionUser);
		var unchangedRows = (await unchanged.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("channels").EnumerateArray().ToArray();
		if (unchangedRows.Length != 4 || unchangedRows.Any(row => !row.GetProperty("isPrivate").GetBoolean()))
			throw new InvalidOperationException("A rejected category cascade must leave all channels and permissions untouched.");
		Console.WriteLine("Passed: Testing protects tracker channels and categories containing protected children.");

		// Simulate configured placements being deleted in Discord while their IDs remain in the database.
		const string removedAnchor = "987654321098765490";
		const string removedDefault = "987654321098765491";
		var savedSettings = await db.Set<GuildRoleSettings>().SingleAsync(row => row.GuildId == server, token);
		savedSettings.AppChannelBeforeCategoryId = removedAnchor;
		await db.SaveChangesAsync(token);
		using var disableCategories = await client.PutAsJsonAsync(settings, new { expectedRevision = savedSettings.Revision,
			userRoleId = savedSettings.UserRoleId, allowAppChannelCreation = true, allowAppChannelCategories = false,
			appChannelCategoryId = placement[0], appChannelBeforeCategoryId = removedAnchor }, token);
		disableCategories.EnsureSuccessStatusCode();
		await db.Entry(savedSettings).ReloadAsync(token);
		if (!savedSettings.AllowAppChannelCreation || savedSettings.AllowAppChannelCategories)
			throw new InvalidOperationException("A missing anchor must not prevent turning categories off.");

		savedSettings.AppChannelCategoryId = removedDefault;
		await db.SaveChangesAsync(token);
		using var disable = await client.PutAsJsonAsync(settings, new { expectedRevision = savedSettings.Revision,
			userRoleId = savedSettings.UserRoleId, allowAppChannelCreation = false, allowAppChannelCategories = false,
			appChannelCategoryId = removedDefault, appChannelBeforeCategoryId = removedAnchor }, token);
		disable.EnsureSuccessStatusCode();
		await db.Entry(savedSettings).ReloadAsync(token);
		if (savedSettings.AllowAppChannelCreation || savedSettings.AllowAppChannelCategories
			|| savedSettings.AppChannelCategoryId != removedDefault || savedSettings.AppChannelBeforeCategoryId != removedAnchor)
			throw new InvalidOperationException("Disabling must not require valid placement or discard saved choices.");
		using var reenable = await client.PutAsJsonAsync(settings, new { expectedRevision = savedSettings.Revision,
			userRoleId = savedSettings.UserRoleId, allowAppChannelCreation = true, allowAppChannelCategories = false,
			appChannelCategoryId = removedDefault, appChannelBeforeCategoryId = removedAnchor }, token);
		if (reenable.StatusCode != HttpStatusCode.BadRequest)
			throw new InvalidOperationException("Re-enabling app channel creation still requires a valid default category.");
		using var viewOnly = await SendAsync(HttpMethod.Get);
		var viewOnlySnapshot = await viewOnly.Content.ReadFromJsonAsync<JsonElement>(token);
		var stillVisible = viewOnlySnapshot.GetProperty("channels").EnumerateArray().Single(channel => channel.GetProperty("name").GetString() == "view-only-app");
		if (viewOnlySnapshot.GetProperty("managementEnabled").GetBoolean() || stillVisible.GetProperty("editable").GetBoolean()
			|| stillVisible.GetProperty("deletable").GetBoolean())
			throw new InvalidOperationException("Disabling creation keeps existing channels viewable but disables mutations.");
		using var denyWrite = await SendAsync(HttpMethod.Post, new { delete = true, channelId = stillVisible.GetProperty("id").GetString(),
			revision = stillVisible.GetProperty("revision").GetString() });
		if (denyWrite.StatusCode != HttpStatusCode.Forbidden)
			throw new InvalidOperationException("Read-only channel views must not authorize deletion.");
		Console.WriteLine("Passed: app channel settings, empty category, member autocomplete, inherited access, deletion, mapping and read-only routes.");
	}


	private static async Task VerifyServerSettingsAsync(HttpClient client, TrackerDbContext db, CancellationToken token)
	{
		const string root = "/api/v1/admin/servers/";
		const string primary = root + "123456789012345678/settings";
		const string other = root + "123456789012345679/settings";
		using var forbidden = new HttpRequestMessage(HttpMethod.Get, other);
		forbidden.Headers.Host = "tracker-smoke.invalid";
		using var privateReply = await client.SendAsync(forbidden, token);
		using var unknown = await client.GetAsync(root + "999/settings", token);
		if (privateReply.StatusCode != HttpStatusCode.Forbidden || unknown.StatusCode != HttpStatusCode.NotFound)
			throw new InvalidOperationException("Server Settings must require admin access and an allowlisted server.");

		var initial = await client.GetFromJsonAsync<JsonElement>(other, token);
		var first = await client.GetFromJsonAsync<JsonElement>(primary, token);
		var revision = initial.GetProperty("revision").GetUInt32();
		var role = initial.GetProperty("roles").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Preview User").GetProperty("id").GetString();
		var unrelatedRole = first.GetProperty("roles").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Preview User").GetProperty("id").GetString();
		if (initial.GetProperty("userRoleId").ValueKind != JsonValueKind.Null || initial.GetProperty("botDeveloperRoleId").ValueKind != JsonValueKind.Null
			|| first.GetProperty("libraryDeveloperRoleId").GetString() != "123456789012345682")
			throw new InvalidOperationException("Legacy settings should seed only the primary developer role and leave the other server off.");

		using var crossServer = await client.PutAsJsonAsync(other, new { expectedRevision = revision, userRoleId = unrelatedRole }, token);
		using var missingRole = await client.PutAsJsonAsync(other, new { expectedRevision = revision, botDevelopersCanViewUnpublished = true }, token);
		if (missingRole.StatusCode != HttpStatusCode.BadRequest)
			throw new InvalidOperationException("Unpublished visibility cannot be granted without a selected developer role.");
		using var invalidPage = await client.PutAsJsonAsync(other, new { expectedRevision = revision, userRoleId = role, startingPage = "admin" }, token);
		if (invalidPage.StatusCode != HttpStatusCode.BadRequest)
			throw new InvalidOperationException("Only Tracker and Manage Apps can be configured as starting pages.");
		using var saved = await client.PutAsJsonAsync(other, new { expectedRevision = revision, userRoleId = role, allowTestingShowcases = true,
			startingPage = GuildRoleSettings.ManageAppsStartingPage, hideDocsTab = true, hideTrackerTab = true }, token);
		using var stale = await client.PutAsJsonAsync(other, new { expectedRevision = revision, userRoleId = role }, token);
		var updated = await client.GetFromJsonAsync<JsonElement>(other, token);
		if (crossServer.StatusCode != HttpStatusCode.BadRequest || saved.StatusCode != HttpStatusCode.OK
			|| stale.StatusCode != HttpStatusCode.Conflict || updated.GetProperty("userRoleId").GetString() != role)
			throw new InvalidOperationException("Role changes must validate server scope, persist, and reject stale edits.");
		if (initial.GetProperty("allowTestingShowcases").GetBoolean() || !updated.GetProperty("allowTestingShowcases").GetBoolean()
			|| !await ShowcaseCatalog.ReadTestingGrantAsync(db, 123456789012345679, token)
			|| await ShowcaseCatalog.ReadTestingGrantAsync(db, 123456789012345678, token))
			throw new InvalidOperationException("The testing showcase grant must default off and apply only to the server selected in Admin.");
		var catalogId = updated.GetProperty("libraries").EnumerateArray().First(item => item.GetProperty("isActive").GetBoolean())
			.GetProperty("id").GetString();
		var developer = updated.GetProperty("roles").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Preview Library Developer").GetProperty("id").GetString();
		var mappingRole = updated.GetProperty("roles").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Preview Library").GetProperty("id").GetString()!;
		using var duplicateMapping = await client.PutAsJsonAsync(other, new
		{
			expectedRevision = updated.GetProperty("revision").GetUInt32(), libraryDeveloperRoleId = developer, userRoleId = role,
			libraryRoleMappingsEnabled = true, libraryMappings = new Dictionary<string, string?> { [role!] = catalogId, [mappingRole] = catalogId }
		}, token);
		using var singleMapping = await client.PutAsJsonAsync(other, new
		{
			expectedRevision = updated.GetProperty("revision").GetUInt32(), libraryDeveloperRoleId = developer, userRoleId = role,
			libraryRoleMappingsEnabled = true, libraryMappings = new Dictionary<string, string?> { [mappingRole] = catalogId }
		}, token);
		var withMapping = await client.GetFromJsonAsync<JsonElement>(other, token);
		if (duplicateMapping.StatusCode != HttpStatusCode.BadRequest || singleMapping.StatusCode != HttpStatusCode.OK
			|| withMapping.GetProperty("libraryMappings").GetProperty(mappingRole).GetString() != catalogId)
			throw new InvalidOperationException("Each library can receive only one new mapping per server.");
		if (!withMapping.GetProperty("allowTestingShowcases").GetBoolean()
			|| withMapping.GetProperty("startingPage").GetString() != GuildRoleSettings.ManageAppsStartingPage
			|| !withMapping.GetProperty("hideDocsTab").GetBoolean()
			|| !withMapping.GetProperty("hideTrackerTab").GetBoolean()
			|| first.GetProperty("startingPage").GetString() != GuildRoleSettings.TrackerStartingPage
			|| first.GetProperty("hideDocsTab").GetBoolean()
			|| first.GetProperty("hideTrackerTab").GetBoolean())
			throw new InvalidOperationException("Saving unrelated settings must preserve Activity settings on the selected server only.");
		using var revoke = await client.PutAsJsonAsync(other, new
		{
			expectedRevision = withMapping.GetProperty("revision").GetUInt32(), libraryDeveloperRoleId = developer, userRoleId = role, allowTestingShowcases = false
		}, token);
		revoke.EnsureSuccessStatusCode();
		if (await ShowcaseCatalog.ReadTestingGrantAsync(db, 123456789012345679, token))
			throw new InvalidOperationException("Revoking the grant must affect the next showcase lookup.");
		Console.WriteLine("Passed: Server Settings scope, revisions, library mappings, and live showcase grants.");
	}

	private static async Task VerifyAdminAppChannelInventoryAsync(HttpClient client, CancellationToken token)
	{
		const string root = "/api/v1/admin/servers/";
		const string path = root + "123456789012345678/app-channels";
		const string other = root + "123456789012345679/app-channels";
		const string linked = "900000000000000211";
		var before = await client.GetFromJsonAsync<JsonElement>(path, token);
		var channels = before.GetProperty("channels").EnumerateArray().ToArray();
		var matched = channels.Single(channel => channel.GetProperty("id").GetString() == linked);
		if (channels.Length != 3 || !matched.GetProperty("registered").GetBoolean()
			|| matched.GetProperty("explicitUsers").GetArrayLength() != 1
			|| channels.Count(channel => !channel.GetProperty("registered").GetBoolean()) != 2
			|| before.GetProperty("botsWithoutVisibleChannels").GetArrayLength() != 1
			|| matched.TryGetProperty("appChannelEligibility", out _)
			|| before.GetProperty("unsupportedBots").EnumerateArray().Single().GetProperty("appChannelEligibility").GetString() != "surface-not-supported")
			throw new InvalidOperationException("The app channel inventory must distinguish direct grants, unmatched channels and bots without visible channels.");

		var protectedId = DiscordSnowflake.Format(TrackerAppChannelProtection.CapTrackingChannelId);
		var protectedChannel = channels.Single(channel => channel.GetProperty("id").GetString() == protectedId);
		using var protectedDelete = await client.DeleteAsync(path + "/" + protectedId, token);
		if (!protectedChannel.GetProperty("protected").GetBoolean() || protectedChannel.GetProperty("applicationId").ValueKind != JsonValueKind.Null
			|| protectedDelete.StatusCode != HttpStatusCode.Forbidden
			|| !TrackerAppChannelProtection.IsProtected(TrackerAppChannelProtection.AppAlphaTrackingChannelId, null, null)
			|| !TrackerAppChannelProtection.IsProtected(1, 2, 2) || TrackerAppChannelProtection.IsProtected(1, 2, 3))
			throw new InvalidOperationException("Admin deletion must protect both known tracker channels without metadata as well as channels associated with the current tracker app.");

		using var outside = await client.GetAsync(root + "999999999999999999/app-channels", token);
		using var unknown = await client.DeleteAsync(path + "/900000000000000299", token);
		if (outside.StatusCode is not HttpStatusCode.NotFound || unknown.StatusCode is not HttpStatusCode.NotFound)
			throw new InvalidOperationException("Unconfigured guilds and unknown deletion targets must be rejected.");

		using var deleted = await client.DeleteAsync(path + "/" + linked, token);
		deleted.EnsureSuccessStatusCode();
		using var duplicate = await client.DeleteAsync(path + "/" + linked, token);
		if (duplicate.StatusCode is not HttpStatusCode.NotFound)
			throw new InvalidOperationException("A repeated app channel deletion must be harmless.");
		var after = await client.GetFromJsonAsync<JsonElement>(path, token);
		var otherGuild = await client.GetFromJsonAsync<JsonElement>(other, token);
		if (after.GetProperty("channels").GetArrayLength() != 2 || after.GetProperty("botsWithoutVisibleChannels").GetArrayLength() != 2
			|| otherGuild.GetProperty("channels").GetArrayLength() != 3)
			throw new InvalidOperationException("App channel removal must refresh the missing-bot summary only in the selected guild.");
		Console.WriteLine("Passed: Admin app channel inventory, direct grants, unmatched statuses, read-only and server-scoped preview deletion.");
	}

	private static async Task VerifyReadOnlyAdminRoutesAsync(HttpClient client, CancellationToken token)
	{
		async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path)
		{
			using var request = new HttpRequestMessage(method, path);
			request.Headers.Host = "tracker-viewer.invalid";
			if (method != HttpMethod.Get)
				request.Content = JsonContent.Create(new { });
			using var reply = await client.SendAsync(request, token);
			return reply.StatusCode;
		}

		const string root = "/api/v1/admin/";
		foreach (var path in new[] { "libraries", "servers/", "servers/123456789012345678/settings", "servers/123456789012345678/app-channels", "bots", "bot-registration-requests/" })
			if (await StatusAsync(HttpMethod.Get, root + path) is not HttpStatusCode.OK)
				throw new InvalidOperationException($"Admin viewers must have read access to {path}.");

		foreach (var (method, path) in new (HttpMethod, string)[]
		{
			(HttpMethod.Post, "libraries"), (HttpMethod.Put, "servers/123456789012345678/settings"),
			(HttpMethod.Post, "bots"), (HttpMethod.Post, "bot-registration-requests/00000000-0000-0000-0000-000000000001"),
			(HttpMethod.Get, "bots/members"), (HttpMethod.Get, "bots/import"), (HttpMethod.Delete, "servers/123456789012345678/app-channels/900000000000000211")
		})
			if (await StatusAsync(method, root + path) is not HttpStatusCode.Forbidden)
				throw new InvalidOperationException($"Admin viewers must not be able to edit or use write-only tools at {path}.");

		Console.WriteLine("Passed: read-only Admin access cannot change libraries, server settings, bots or requests.");
	}

	private static Func<HttpContext, T, Task<bool>> AuthorizeReadFixture<T>()
		=> (context, _) => Task.FromResult(context.Request.Host.Host is "127.0.0.1" or "tracker-viewer.invalid");

	private static Func<HttpContext, T, Task<bool>> AuthorizeFixture<T>() => (context, _) => Task.FromResult(context.Request.Host.Host == "127.0.0.1");

	private static Task<HttpResponseMessage> AddAsync(HttpClient client, string name, string repo, CancellationToken cancellationToken)
		=> client.PostAsJsonAsync("/api/v1/admin/libraries", new { name, repositoryUrl = $"https://github.com/TestOrg/{repo}" }, cancellationToken);

	private static async Task ExpectAsync(HttpClient client, string name, HttpStatusCode expected, string messagePrefix, CancellationToken cancellationToken)
	{
		using var response = await AddAsync(client, name, name.Replace(" ", ""), cancellationToken);
		using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
		var field = expected is HttpStatusCode.Conflict ? "message" : "detail";
		if (response.StatusCode != expected || body.RootElement.GetProperty(field).GetString()?.StartsWith(messagePrefix, StringComparison.Ordinal) != true)
			throw new InvalidOperationException($"{name}: expected HTTP {(int)expected} from the correct handler.");
	}

	// The catalog lock serializes ordinary creates. Inject a save failure to
	// deterministically cover constraint and stale-row exceptions at the route.
	private sealed class SaveFailure : SaveChangesInterceptor
	{
		public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
			CancellationToken cancellationToken = default)
		{
			var name = eventData.Context?.ChangeTracker.Entries<TrackedLibrary>().SingleOrDefault(entry => entry.State is EntityState.Added
				&& entry.Entity.Name.StartsWith("Inject ", StringComparison.Ordinal))?.Entity.Name;
			return name switch
			{
				"Inject repository conflict" => throw UniqueViolation("IX_Libraries_NormalizedRepositoryUrl"),
				"Inject row conflict" => throw new DbUpdateConcurrencyException("Fixture stale row"),
				"Inject unrelated conflict" => throw UniqueViolation("unrelated_unique_constraint"),
				_ => ValueTask.FromResult(result)
			};
		}

		private static DbUpdateException UniqueViolation(string constraint)
			=> new("Fixture save conflict", new PostgresException("Fixture unique violation", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: constraint));
	}
}
