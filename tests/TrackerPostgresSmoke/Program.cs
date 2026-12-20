// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Reflection;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Net.Serialization;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json.Linq;

using Npgsql;

using StackExchange.Redis;

if (args is ["--bot-request-notifications"])
{
	var config = new DiscordConfig();
	var sent = new List<(ulong Id, DiscordContainerComponent Card)>();
	var fail = false;
	Task Send(ulong id, DiscordContainerComponent card, CancellationToken token)
	{
		Expect(token.CanBeCanceled, "each DM attempt has a deadline");
		if (fail)
			throw new HttpRequestException("Fixture: DMs are closed.");
		sent.Add((id, card));
		return Task.CompletedTask;
	}

	var request = new BotRegistrationRequest
	{
		GuildId = "111", BotId = "222", RequesterId = "333", ReviewerId = "555", Purpose = "request purpose",
		ReviewReason = "decision reason", Decision = "approved", CreatedAt = DateTimeOffset.FromUnixTimeSeconds(1760000000)
	};
	var logger = NullLogger.Instance;
	BotRequestNotifications.CardProfiles Profiles(BotRegistrationRequest _, string? reviewer)
		=> new(new("Test **server**", "https://cdn.discordapp.com/icons/111/abc.png"),
			new("Test bot", "https://cdn.discordapp.com/avatars/222/abc.png"),
			new(reviewer is "666" ? "Notice reviewer" : "Decision reviewer", "https://cdn.discordapp.com/avatars/555/abc.png"));
	var notifications = new BotRequestNotifications(config, false, Send, Profiles);
	Expect(await notifications.NewRequestAsync(false, 1, logger) == "disabled"
		&& await notifications.DecisionAsync(request, logger) == "disabled" && sent.Count is 0, "opt-in defaults to off");
	config.BotRequestAdminDmUserId = 444;
	config.BotRequestRequesterDms = true;
	var preview = new BotRequestNotifications(config, true, Send);
	Expect(await preview.NewRequestAsync(true, 2, logger) == "preview"
		&& await preview.UpdateAsync(request, "Preview only", "666", logger) == "preview" && sent.Count is 0, "preview never touches the transport");
	await notifications.NewRequestAsync(true, 2, logger);
	await notifications.DecisionAsync(request, logger);
	request.Kind = BotRegistrationRequest.RemovalKind;
	request.Decision = "declined";
	request.ReviewReason = null;
	await notifications.DecisionAsync(request, logger);
	request.Decision = null;
	await notifications.UpdateAsync(request, "Please wait for a slot. ```note```", "666", logger);
	await new BotRequestNotifications(config, false, Send).UpdateAsync(request, "No cached avatars.", "666", logger);
	Expect(sent.Select(item => item.Id).SequenceEqual([444UL, 333UL, 333UL, 333UL, 333UL]),
		"only the configured owner and stored requester receive messages");
	foreach (var (_, card) in sent)
		_ = BotRequestNotifications.BuildMessage(card);
	var owner = JObject.FromObject(sent[0].Card).ToString();
	Expect(owner.Contains("2 new bot requests", StringComparison.Ordinal)
		&& !owner.Contains("request purpose", StringComparison.Ordinal) && !owner.Contains("decision reason", StringComparison.Ordinal),
		"the owner alert summarizes the queue without request or reviewer details");

	JToken Items(int index) => JObject.FromObject(sent[index].Card)["components"]![1]!["items"]!;
	var approved = Items(1);
	var denied = Items(2);
	var notice = Items(3);
	Expect((string?)approved[0]!["description"] == "Bot addition request"
		&& (string?)denied[0]!["description"] == "Bot removal request"
		&& (string?)approved[1]!["description"] == "Approved"
		&& (string?)denied[1]!["description"] == "Denied"
		&& (string?)notice[1]!["description"] == "Notice",
		"request kind and response status are serialized as collapsible descriptions");
	Expect((bool?)notice[0]!["expanded"] is not true && (bool?)notice[1]!["expanded"] is true,
		"request details start closed and the response starts open");
	var header = JObject.FromObject(sent[3].Card)["components"]![0]!;
	Expect((int?)header["accessory"]!["size"] == (int)ThumbnailSize.MediumResponsive
		&& header["components"]!.Count() == 2, "server and outcome have separate text displays and a medium-responsive icon");
	var detailText = (string)approved[0]!["components"]![1]!["content"]!;
	Expect(detailText.Contains("```\nrequest purpose\n```", StringComparison.Ordinal) && detailText.Contains("222", StringComparison.Ordinal)
		&& detailText.Contains("<t:1760000000:f>", StringComparison.Ordinal)
		&& (string?)approved[0]!["components"]![0]!["accessory"]!["media"]!["url"] == "https://cdn.discordapp.com/avatars/222/abc.png",
		"the request carries its bot, purpose and Discord timestamp");
	string Response(JToken items) => (string)items[1]!["components"]![0]!["components"]![0]!["content"]!;
	Expect(Response(approved).Contains("```\ndecision reason\n```", StringComparison.Ordinal)
		&& Response(denied).EndsWith("Your request was denied.", StringComparison.Ordinal)
		&& !Response(denied).Contains("```", StringComparison.Ordinal)
		&& Response(notice).Contains("Notice reviewer", StringComparison.Ordinal)
		&& Response(notice).Contains("```\nPlease wait for a slot. ", StringComparison.Ordinal)
		&& Response(notice).Split("```", StringSplitOptions.None).Length == 3,
		"typed responses use one code block, including pasted backticks; automatic status stays plain");
	Expect(new[] { header["accessory"], approved[0]!["components"]![0]!["accessory"], approved[1]!["components"]![0]!["accessory"] }
		.All(thumbnail => thumbnail is not null && thumbnail["description"]?.Type is (null or JTokenType.Null)),
		"server, bot, and reviewer thumbnails omit the redundant descriptions");
	var fallback = JObject.FromObject(sent[4].Card)["components"]!;
	Expect((int?)fallback[0]!["type"] == 10 && (int?)fallback[1]!["type"] == 10,
		"missing icons degrade to text instead of invalid accessory-less sections");

	fail = true;
	Expect(await notifications.UpdateAsync(request, "Please enable Activities.", "666", logger) == "unconfirmed"
		&& request.Decision is null && sent.Count is 5, "a blocked DM does not mutate or retry the request");
	Console.WriteLine("Passed: offline bot request notification layout and delivery.");
	return;
}

if (args is ["--app-channel-diagnostics"])
{
	const string sample = """{"permission_overwrites":{"2":{"id":{"_errors":[{"code":"NUMBER_TYPE_COERCE","message":"private-value"}]}}},"private-key":{"_errors":[{"code":"private-code","message":"secret"}]}}""";
	Expect(TestingAppChannelRoutes.DescribeCreateValidation(sample) == "body.other, body.permission_overwrites.2.id:NUMBER_TYPE_COERCE",
		"diagnostics report validation fields and codes without raw response data");
	Expect(TestingAppChannelRoutes.DescribeCreateValidation("not JSON") == "unavailable"
		&& TestingAppChannelRoutes.DescribeCreateValidation(null) == "unavailable"
		&& TestingAppChannelRoutes.DescribeCreateValidation("{}") == "none",
		"missing and malformed Discord diagnostics are safe");
	Console.WriteLine("Passed: App Channel rejection diagnostics.");
	foreach (var (surfaces, expected) in new (string, string?)[]
	{
		("[]", "not-embedded"), ("[0]", "activity-only"), ("[0,1]", "enabled"), ("[1]", "enabled"),
		("[0,99]", null), ("null", null), ("[\"1\"]", null)
	})
	{
		using var rpc = System.Text.Json.JsonDocument.Parse($$"""{"id":"123","bot_public":false,"embedded_surfaces":{{surfaces}}}""");
		var result = ActivityTestBotSelfService.ParseRegistrationVisibility(rpc.RootElement, 123);
		Expect(result is { BotPublic: false } && result.AppChannelStatus == expected, $"RPC surfaces {surfaces} are classified safely");
		Expect(ActivityTestBotSelfService.ParseRegistrationVisibility(rpc.RootElement, 124) is { BotPublic: null, AppChannelStatus: null },
			"an RPC response for a different application is ignored");
	}
	Console.WriteLine("Passed: App Channel RPC readiness classification.");
	VerifyEmbeddedAppEligibility();
	Console.WriteLine("Passed: Guild App Channel eligibility classification.");
	return;
}

if (args is ["--activity-access"])
{
	ActivityProxyLaunchSmoke.Verify();
	var config = new DiscordConfig { DiscordGuild = 10, DiscordGuilds = [0, 10, 20] };
	var checkedServers = new List<ulong>();
	var memberships = new HashSet<ulong> { 30 };
	Task<bool> VerifyMembership(ulong guild, CancellationToken _)
	{
		checkedServers.Add(guild);
		return Task.FromResult(memberships.Contains(guild));
	}

	Expect(!await ActivityAuthService.HasManagedServerMembershipAsync(config, VerifyMembership, default)
		&& checkedServers.Count is 2 && checkedServers.ToHashSet().SetEquals([10UL, 20UL]),
		"staff in an unrelated server do not get write access");
	memberships.Add(20);
	Expect(await ActivityAuthService.HasManagedServerMembershipAsync(config, VerifyMembership, default),
		"staff in a secondary managed server get write access without a launch context");
	memberships.Remove(20);
	Expect(!await ActivityAuthService.HasManagedServerMembershipAsync(config, VerifyMembership, default),
		"leaving a managed server revokes write access on the next check");
	memberships.Add(10);
	Expect(await ActivityAuthService.HasManagedServerMembershipAsync(config, VerifyMembership, default),
		"staff in the primary managed server get write access");
	Console.WriteLine("Passed: Activity staff membership uses managed servers and rechecks on each write.");

	var whitelist = new DiscordConfig { EnableWhitelist = true, AllowedUserIds = [100], AllowedGuildIds = [200] };
	var lookups = 0;
	var inApplicationTeam = true;
	Task<bool> CheckApplicationTeam()
	{
		lookups++;
		return Task.FromResult(inApplicationTeam);
	}
	var invitedUser = await ActivityAuthService.ReauthorizeAsync(whitelist, 100, [], CheckApplicationTeam);
	var invitedGuild = await ActivityAuthService.ReauthorizeAsync(whitelist, 101, [200], CheckApplicationTeam);
	var openAccess = await ActivityAuthService.ReauthorizeAsync(new DiscordConfig { EnableWhitelist = false }, 101, [], CheckApplicationTeam);
	whitelist.UserAllowlistOnly = true;
	var onlyUser = await ActivityAuthService.ReauthorizeAsync(whitelist, 100, [], CheckApplicationTeam);
	var rejectsGuild = await ActivityAuthService.ReauthorizeAsync(whitelist, 101, [200], CheckApplicationTeam);
	Expect(invitedUser is { IsAuthorized: true, ViaUserAllowlist: true }
		&& invitedGuild is { IsAuthorized: true, ViaGuildAllowlist: true }
		&& openAccess is { IsAuthorized: true, ViaWhitelistDisabled: true }
		&& onlyUser.IsAuthorized && !rejectsGuild.IsAuthorized && lookups is 0,
		"explicit local authorization decisions never fetch application data");
	whitelist.UserAllowlistOnly = false;
	Expect(await ActivityAuthService.ReauthorizeAsync(whitelist, 101, [], CheckApplicationTeam) is { IsAuthorized: true, ViaTeam: true },
		"app-team access is available when no local grant applies");
	inApplicationTeam = false;
	Expect(!(await ActivityAuthService.ReauthorizeAsync(whitelist, 101, [], CheckApplicationTeam)).IsAuthorized && lookups is 2,
		"team-only access rechecks and does not retain a revoked grant");
	Console.WriteLine("Passed: Activity skips redundant application lookups without retaining team access.");
	using var authTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
	await ActivityTokenHttpSmoke.VerifyAsync(authTimeout.Token);
	return;
}

var teamLibrary = Guid.NewGuid();
var anotherLibrary = Guid.NewGuid();
var teamMappings = new Dictionary<ulong, string>
{
	[1001] = teamLibrary.ToString(),
	[1002] = "Legacy name",
	[1003] = "current name",
	[1004] = anotherLibrary.ToString()
};
var boundTeamRoles = new HashSet<string> { "1002" };
Expect(ActivityLibraryTeamRoutes.MatchLibraryRoles(teamMappings, boundTeamRoles, teamLibrary, "Current name", "1002")
	.SetEquals([1001UL, 1002UL]), "team mapping accepts explicit and bound legacy roles after rename");
Expect(ActivityLibraryTeamRoutes.MatchLibraryRoles(teamMappings, boundTeamRoles, anotherLibrary, "Current name", null)
	.SetEquals([1003UL, 1004UL]), "team mapping only falls back to an unbound legacy name");
var testTeamRoles = new HashSet<ulong> { 1001 };
Expect(ActivityLibraryTeamRoutes.IsLibraryDeveloper(false, [1000, 1001], 1000, testTeamRoles)
	&& !ActivityLibraryTeamRoutes.IsLibraryDeveloper(false, [1000], 1000, testTeamRoles)
	&& !ActivityLibraryTeamRoutes.IsLibraryDeveloper(false, [1001], 1000, testTeamRoles)
	&& !ActivityLibraryTeamRoutes.IsLibraryDeveloper(true, [1000, 1001], 1000, testTeamRoles)
	&& !ActivityLibraryTeamRoutes.IsLibraryDeveloper(false, [1000], 1000, new HashSet<ulong> { 1000 }),
	"team listing requires a human with both distinct role assignments");
Console.WriteLine("Passed: library team mappings and role intersection.");
if (args is ["--library-team"])
	return;

ShowcaseSmoke.Verify();
if (args is ["--showcases"])
	return;

const string discordMarkdown = """
	# Heading

	-# **Small** text
	-# Another note

	__Underline__

	```cs
	// A fenced example
	    var value = 42;
	-# this marker is literal code
	```
	""";
var plainMarkdown = PublicDescriptionText.FromMarkdown(discordMarkdown)!;
Expect(plainMarkdown.Contains("Small text", StringComparison.Ordinal)
	&& plainMarkdown.Contains("Another note", StringComparison.Ordinal)
	&& plainMarkdown.Contains("Underline", StringComparison.Ordinal)
	&& !plainMarkdown.Contains("-# **Small**", StringComparison.Ordinal)
	&& !plainMarkdown.Contains("-# Small", StringComparison.Ordinal)
	&& !plainMarkdown.Contains("-# Another note", StringComparison.Ordinal)
	&& plainMarkdown.Contains("    var value = 42;\n-# this marker is literal code", StringComparison.Ordinal),
	"Discord Markdown projects subtext and underline to plain text without modifying code");
Console.WriteLine("Passed: Discord Markdown plain text and fenced code preservation.");

Expect(DiscordSnowflake.TryParse("00123", out var legacyId) && legacyId == 123
	&& !DiscordSnowflake.TryParseCanonical("00123", out _)
	&& DiscordSnowflake.TryParseCanonical("18446744073709551615", out var maxId) && maxId == ulong.MaxValue
	&& !DiscordSnowflake.TryParse("18446744073709551616", out _)
	&& !DiscordSnowflake.TryParse("0", out _)
	&& !DiscordSnowflake.TryParse(" 123", out _)
	&& !DiscordSnowflake.TryParse(null, out _),
	"snowflake parsing preserves legacy leading zeros without letting canonical routes accept aliases");
Console.WriteLine("Passed: shared Discord snowflake parsing.");

Expect(GitHubPullRequestClient.TryParsePullRequestUrl("https://GitHub.com/cats/library/pull/42?tab=files", out var pr)
	&& pr?.Url == "https://github.com/cats/library/pull/42"
	&& TrackerService.TryParseGitHubCommitUrl("https://github.com/cats/library.git/commit/a123456#files", out var commit)
	&& commit == "https://github.com/cats/library/commit/a123456"
	&& GitHubPullRequestClient.TryParseRepositoryUrl("https://github.com/cats/library.git", out var repo)
	&& repo?.Url == "https://github.com/cats/library"
	&& !GitHubPullRequestClient.TryParseRepositoryUrl("https://github.com/cats/library?tab=files", out _)
	&& !GitHubPullRequestClient.TryParsePullRequestUrl("https://github.com.example.com/cats/library/pull/42", out _)
	&& !TrackerService.TryParseGitHubCommitUrl("http://github.com/cats/library/commit/a123456", out _),
	"shared GitHub origin validation preserves per-link normalization and query handling");
Console.WriteLine("Passed: shared GitHub link validation.");

using var integrationTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
await GuildAppIntegrationsSmoke.VerifyAsync(integrationTimeout.Token);
TestBotRetirementSmoke.VerifyPresence();
TestingAppChannelSmoke.VerifyPermissions();
await RegistryMemberCacheSmoke.VerifyTestingGuestSearchAsync();
if (args is ["--guild-integrations"])
	return;

if (args is not [var portArgument] || !int.TryParse(portArgument, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
	throw new ArgumentException("Pass the loopback port of a disposable PostgreSQL instance; see README.md.");

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var cancellationToken = timeout.Token;
var databaseName = $"tracker_smoke_{Guid.NewGuid():N}";
var connection = new NpgsqlConnectionStringBuilder
{
	Host = "127.0.0.1",
	Port = port,
	Database = databaseName,
	Username = "postgres",
	Password = "tracker-smoke",
	Pooling = false,
	Timeout = 5,
	CommandTimeout = 5
};
var options = new DbContextOptionsBuilder<TrackerDbContext>().UseNpgsql(connection.ConnectionString).Options;

await using var setup = new TrackerDbContext(options);
try
{
	const string previousMigration = "20261204001857_AddTestBotRegistry";
	await setup.Database.MigrateAsync(previousMigration, cancellationToken);
	await setup.Database.ExecuteSqlAsync($"""
		INSERT INTO "TestBotRegistry" ("GuildId", "BotId", "BotName", "MaintainerIds", "Purpose", "UpdatedAt", "RetiredAt")
		VALUES ('401', '402', 'Legacy label', ARRAY['403']::text[], 'Keep registry metadata', now(), now())
		""", cancellationToken);
	await setup.Database.MigrateAsync("20261204104810_AddGuildRoleSettings", cancellationToken);
	await setup.Database.ExecuteSqlRawAsync("""
		INSERT INTO "GuildRoleSettings" ("GuildId", "ApplicationRoleId", "LibraryDeveloperRoleId", "LibraryRolesJson")
		VALUES ('995010', '995011', '995012', jsonb_build_object('995013', 'Legacy library')), ('995020', NULL, NULL, jsonb_build_object())
		""", cancellationToken);
	await setup.Database.MigrateAsync(cancellationToken);
	Expect(await GuildRoleSettings.FindAsync(setup, 995010, cancellationToken) is { AutoAssignApplicationRole: true, LibraryRoleMappingsEnabled: true }
		&& await GuildRoleSettings.FindAsync(setup, 995020, cancellationToken) is { AutoAssignApplicationRole: false, LibraryRoleMappingsEnabled: false },
		"the role settings upgrades preserve existing automatic application assignments and library mappings");
	Expect(await GuildRoleSettings.FindAsync(setup, 995010, cancellationToken) is
		{ AllowAppChannelCreation: false, AllowAppChannelCategories: false, AppChannelCategoryId: null, AppChannelBeforeCategoryId: null,
			StartingPage: GuildRoleSettings.TrackerStartingPage, HideDocsTab: false, HideTrackerTab: false },
		"App-channel creation and categories stay off, and legacy servers keep Tracker and Docs after migration.");
	var migratedBot = await setup.Set<BotRegistryEntry>().AsNoTracking()
		.SingleAsync(row => row.GuildId == "401" && row.BotId == "402", cancellationToken);
	Expect(migratedBot.MaintainerIds.SequenceEqual(["403"]) && migratedBot.Purpose == "Keep registry metadata" && migratedBot.RetiredAt is not null,
		"removing the legacy label preserves existing bot registrations and metadata");
	Expect(!await setup.Database.SqlQuery<bool>($"""
		SELECT EXISTS (SELECT 1 FROM information_schema.columns
			WHERE table_schema = 'public' AND table_name = 'TestBotRegistry' AND column_name = 'BotName') AS "Value"
		""").SingleAsync(cancellationToken), "the legacy bot label column is removed");
	Console.WriteLine("Passed: legacy registration upgrades without losing its retained metadata.");
	await BotJoinDiscoverySmoke.VerifyAsync(setup, options, cancellationToken);
	await TestBotRetirementSmoke.VerifyAsync(setup, cancellationToken);
	await VerifyTestBotSelfServiceQueriesAsync(setup, cancellationToken);
	await VerifyRequestUpdateReadsAsync(setup, options, cancellationToken);
	await VerifyGuildRoleSettingsAsync(setup, options, cancellationToken);
	await TestingAppChannelSmoke.VerifySyncStorageAsync(setup, cancellationToken);
	await TestingAppChannelSmoke.VerifyCrossServerMaintainersAsync(setup, cancellationToken);
	var applied = await setup.Database.GetAppliedMigrationsAsync(cancellationToken);
	Expect(applied.SequenceEqual(setup.Database.GetMigrations()), "the empty database migrates through the current model");
	var storage = await ActivitySystemHealth.ReadPostgresMetricsAsync(setup, cancellationToken);
	Expect(storage is { Tables: > 0, DatabaseBytes: > 0, UptimeSeconds: >= 0 }, "PostgreSQL health reads catalog size and uptime after migrations");
	if (int.TryParse(Environment.GetEnvironmentVariable("TRACKER_SMOKE_REDIS_PORT"), out var redisPort))
	{
		using var redis = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{redisPort}");
		var redisStorage = await ActivitySystemHealth.ReadRedisMetricsAsync(redis, cancellationToken);
		Expect(redisStorage is { DatabaseKeys: >= 0, UsedMemoryBytes: > 0, UptimeSeconds: >= 0 },
			"Redis health reads database keys, instance memory and uptime");
		await PublicTrackerCacheSmoke.VerifyAsync(setup, connection.ConnectionString, redisPort, cancellationToken);
	}
	Console.WriteLine("Passed: storage health metrics from real dependency catalogs.");

	var feature = new TrackedFeature { Key = "one-feature", Title = "One feature" };
	var library = new TrackedLibrary { Key = "one-library", Name = "One library", Language = "C#", RepositoryUrl = "https://github.com/TestOrg/TrackerLib" };
	var otherLibrary = new TrackedLibrary { Key = "other-library", Name = "Other library", Language = "C#" };
	var implementation = new FeatureImplementation { Feature = feature, Library = library };
	var otherImplementation = new FeatureImplementation { Feature = feature, Library = otherLibrary };
	setup.Implementations.AddRange(implementation, otherImplementation);
	await setup.SaveChangesAsync(cancellationToken);

	await VerifyImplementationConflictAsync(options, implementation.Id, otherImplementation.Id, cancellationToken);
	await VerifyCatalogueLockAsync(options, connection.ConnectionString, cancellationToken);
	await VerifyRepositoryConstraintAsync(options, cancellationToken);
	await VerifyGitHubSyncOverviewAsync(options, implementation.Id, otherImplementation.Id, cancellationToken);
	await TrackerImplementationWritesSmoke.VerifyAsync(options, cancellationToken);
	await LibraryCreationHttpSmoke.VerifyAsync(connection.ConnectionString, cancellationToken);
	Console.WriteLine("Passed: clean migrations, competing writes, atomic audit rollback, catalogue advisory lock, and case-insensitive repository uniqueness.");
}
finally
{
	await setup.Database.EnsureDeletedAsync(CancellationToken.None);
}

static async Task VerifyGuildRoleSettingsAsync(TrackerDbContext db, DbContextOptions<TrackerDbContext> options, CancellationToken token)
{
	const ulong primary = 994100;
	const ulong secondary = 994200;
	var config = new DiscordConfig
	{
		DiscordGuild = primary,
		DiscordGuilds = [secondary],
		GuildAppsMapping = new() { [primary] = 994101, [secondary] = 994201, [994300] = 994301 },
		LibraryDeveloperRoleId = 994102,
		BotDeveloperRoleId = 994103,
		LibraryRoleMapping = new() { [994104] = "Legacy library" }
	};
	await GuildRoleSettings.SeedLegacyAsync(db, config, token);
	var first = await GuildRoleSettings.FindAsync(db, primary, token);
	var second = await GuildRoleSettings.FindAsync(db, secondary, token);
	Expect(first is { ApplicationRoleId: "994101", AutoAssignApplicationRole: true, LibraryDeveloperRoleId: "994102", BotDeveloperRoleId: "994103", UserRoleId: null }
		&& first.LibraryRoles().GetValueOrDefault(994104UL) == "Legacy library", "only the primary server inherits legacy developer and library roles");
	Expect(second is { ApplicationRoleId: "994201", AutoAssignApplicationRole: true, LibraryDeveloperRoleId: null, BotDeveloperRoleId: null, UserRoleId: null }
		&& !second.TestBotsEnabled && !second.AllowsTestBots([994103, 994201]), "the other server inherits only its Application role and defaults off");
	Expect(first is not null && !first.AllowsUnpublishedTrackers([994102, 994103]), "legacy developer role selection alone grants no unpublished access");
	Expect(await GuildRoleSettings.FindAsync(db, 994300, token) is null, "an Application role cannot add a server to the allowlist");

	await using var admin = new TrackerDbContext(options);
	await using var stale = new TrackerDbContext(options);
	var current = await admin.Set<GuildRoleSettings>().SingleAsync(row => row.GuildId == "994200", token);
	var outdated = await stale.Set<GuildRoleSettings>().SingleAsync(row => row.GuildId == "994200", token);
	current.UserRoleId = "994202";
	current.StartingPage = GuildRoleSettings.ManageAppsStartingPage;
	current.HideTrackerTab = true;
	current.HideDocsTab = true;
	current.BotDeveloperRoleId = "994203";
	current.BotDevelopersCanViewUnpublished = true;
	await admin.SaveChangesAsync(token);
	outdated.UserRoleId = "994299";
	try
	{
		await stale.SaveChangesAsync(token);
		throw new InvalidOperationException("Stale server settings unexpectedly saved.");
	}
	catch (DbUpdateConcurrencyException) { }

	config.GuildAppsMapping[secondary] = 994299;
	config.BotDeveloperRoleId = 994199;
	await GuildRoleSettings.SeedLegacyAsync(db, config, token);
	first = await GuildRoleSettings.FindAsync(db, primary, token);
	second = await GuildRoleSettings.FindAsync(db, secondary, token);
	Expect(first is { BotDeveloperRoleId: "994103" } && second is { ApplicationRoleId: "994201", UserRoleId: "994202", BotDeveloperRoleId: "994203" }
		&& second.AllowsTestBots([994202]) && second.AllowsTestBots([994203]) && !second.AllowsTestBots([994103, 994201]),
		"restarting with legacy config preserves edits, either human role grants local access, and other-server or Application roles never do");
	Expect(first is { StartingPage: GuildRoleSettings.TrackerStartingPage, HideDocsTab: false, HideTrackerTab: false }
		&& second is { StartingPage: GuildRoleSettings.ManageAppsStartingPage, HideDocsTab: true, HideTrackerTab: true },
		"Activity settings are isolated per guild and survive reseeding.");
	Expect(second is not null && second.AllowsUnpublishedTrackers([994203]) && !second.AllowsUnpublishedTrackers([994202, 994103, 994201]),
		"an explicit Bot Developer grant is limited to that configured role and does not flow to User, Application, or another server role");
	first!.LibraryRoleMappingsEnabled = false;
	Expect(first.TestBotsEnabled && first.AllowsTestBots([994102]) && !first.AllowsTestBots([994104])
		&& first.LibraryRoles().Count is 0 && first.ReadMappings().ContainsKey(994104UL),
		"turning off mappings disables library assignments without removing them or revoking Library Developer Test Bots access");
	Expect(new GuildRoleSettings { GuildId = "994100", LibraryDeveloperRoleId = "994102" } is { TestBotsEnabled: true } libraryOnly
		&& libraryOnly.AllowsTestBots([994102]) && !libraryOnly.AllowsTestBots([994103, 994104]),
		"a server with only a Library Developer role configured still offers Test Bots exclusively to that role");
	first.LibraryDevelopersCanViewUnpublished = true;
	Expect(first.AllowsUnpublishedTrackers([994102]) && !first.AllowsUnpublishedTrackers([994103, 994104]),
		"Library Developer can independently grant unpublished access without granting it to mapped library roles");
	Console.WriteLine("Passed: role settings import, default-off unpublished access, independent developer grants, and stale-save protection.");
}

static async Task VerifyTestBotSelfServiceQueriesAsync(TrackerDbContext db, CancellationToken token)
{
	const string owner = "994000";
	const string primary = "994001";
	const string playground = "994002";
	const string other = "994003";
	string[] memberGuilds = [primary, playground];
	string[] configured = [primary, playground, other];
	var now = DateTimeOffset.UtcNow;
	db.AddRange(
		new BotRegistryEntry { GuildId = playground, BotId = "994010", MaintainerIds = [owner], UpdatedAt = now },
		new BotRegistryEntry { GuildId = playground, BotId = "994011", MaintainerIds = ["994099"], UpdatedAt = now },
		new BotRegistryEntry { GuildId = other, BotId = "994012", MaintainerIds = [owner], UpdatedAt = now },
		new BotRegistryEntry { GuildId = playground, BotId = "994013", MaintainerIds = [owner], RetiredAt = now, UpdatedAt = now },
		new BotJoinEvidence { GuildId = playground, BotId = "994020", InstallerId = owner, JoinedAt = now },
		new BotJoinEvidence { GuildId = playground, BotId = "994011", InstallerId = owner, JoinedAt = now },
		new BotJoinEvidence { GuildId = playground, BotId = "994012", InstallerId = owner, JoinedAt = now },
		new BotJoinEvidence { GuildId = primary, BotId = "994021", InstallerId = owner, JoinedAt = now },
		new BotJoinEvidence { GuildId = playground, BotId = "994022", InstallerId = owner, JoinedAt = now },
		new BotJoinEvidence { GuildId = other, BotId = "994023", InstallerId = owner, JoinedAt = now },
		new BotRegistryAuditEntry { GuildId = playground, BotId = "994022", ActorId = owner, Action = "unassign", OccurredAt = now.AddSeconds(1) });
	await db.SaveChangesAsync(token);

	var routes = typeof(ActivityTestBotSelfService);
	var registered = await InvokeListAsync("ListRegisteredAsync", [db, owner, memberGuilds, token]);
	var claimable = await InvokeListAsync("ListClaimableAsync", [db, owner, primary, memberGuilds, configured, token]);
	Expect(registered.SequenceEqual(["994010"]), "members only see their active registrations in eligible servers");
	Expect(claimable.SequenceEqual(["994020"]), "claims exclude owned, cross-server, primary, cleared and ineligible bots");
	Expect((await InvokeListAsync("ListRegisteredAsync", [db, owner, Array.Empty<string>(), token])).Length is 0,
		"an empty eligibility set yields no registrations");
	Console.WriteLine("Passed: real self-service queries, server scoping, ownership, and cleared claims.");

	async Task<string[]> InvokeListAsync(string name, object[] arguments)
	{
		var task = (Task)routes.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments)!;
		await task;
		var rows = (Array)task.GetType().GetProperty("Result")!.GetValue(task)!;
		return [.. rows.Cast<object>().Select(row => (string)row.GetType().GetProperty("BotId")!.GetValue(row)!)];
	}
}

static async Task VerifyImplementationConflictAsync(DbContextOptions<TrackerDbContext> options, Guid implementationId, Guid otherId, CancellationToken cancellationToken)
{
	await using var first = new TrackerDbContext(options);
	await using var second = new TrackerDbContext(options);
	var winner = await first.Implementations.FindAsync([implementationId], cancellationToken) ?? throw new InvalidOperationException("Missing implementation.");
	var stale = await second.Implementations.FindAsync([implementationId], cancellationToken) ?? throw new InvalidOperationException("Missing stale implementation.");
	var other = await second.Implementations.FindAsync([otherId], cancellationToken) ?? throw new InvalidOperationException("Missing independent implementation.");
	var originalVersion = stale.Version;
	Expect(originalVersion is not 0 && winner.Version == originalVersion, "both readers see the same nonzero xmin");

	winner.Status = ImplementationStatus.InProgress;
	winner.AuditEntries.Add(new() { EventType = "smoke", Summary = "accepted edit", Source = "smoke" });
	await first.SaveChangesAsync(cancellationToken);
	Expect(winner.Version != originalVersion, "a successful update returns a new xmin");

	stale.Status = ImplementationStatus.Released;
	stale.AuditEntries.Add(new() { EventType = "smoke", Summary = "stale edit", Source = "smoke" });
	stale.StatusEvents.Add(new() { PreviousStatus = ImplementationStatus.NotStarted, NewStatus = ImplementationStatus.Released, Source = "smoke" });
	other.Notes = "must roll back with batch";
	await ExpectThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(cancellationToken), "stale version rejects a parallel edit");

	await using var verification = new TrackerDbContext(options);
	Expect(await verification.Implementations.Where(item => item.Id == implementationId).Select(item => item.Status).SingleAsync(cancellationToken) == ImplementationStatus.InProgress, "the winning status survives");
	Expect(await verification.AuditEntries.Select(item => item.Summary).SingleAsync(cancellationToken) == "accepted edit", "stale audit entry rolls back");
	Expect(!await verification.StatusEvents.AnyAsync(cancellationToken), "stale status event rolls back");
	var independent = await verification.Implementations.FindAsync([otherId], cancellationToken) ?? throw new InvalidOperationException("Missing independent implementation.");
	Expect(independent.Notes is null, "other changes in the failed save also roll back");
	independent.Notes = "independent edit";
	await verification.SaveChangesAsync(cancellationToken);
}

static async Task VerifyCatalogueLockAsync(DbContextOptions<TrackerDbContext> options, string connectionString, CancellationToken cancellationToken)
{
	// Exercise the exact application helper while the independent PostgreSQL session
	// uses pg_try_advisory_xact_lock so no timing threshold is needed.
	var acquire = typeof(TrackerDbContext).GetMethod("BeginCatalogWriteAsync", BindingFlags.Instance | BindingFlags.NonPublic)
		?.CreateDelegate<Func<TrackerDbContext, CancellationToken, Task<IDbContextTransaction>>>()
		?? throw new InvalidOperationException("The catalogue lock helper was not found.");
	await using var first = new TrackerDbContext(options);
	await using var contender = new NpgsqlConnection(connectionString);
	await contender.OpenAsync(cancellationToken);
	await using var owner = await acquire(first, cancellationToken);
	await using var contenderTransaction = await contender.BeginTransactionAsync(cancellationToken);
	await using var tryLock = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(1948352171, 1)", contender, contenderTransaction);
	Expect(await tryLock.ExecuteScalarAsync(cancellationToken) is false, "another database session cannot take the held catalogue lock");
	await owner.RollbackAsync(cancellationToken);
	Expect(await tryLock.ExecuteScalarAsync(cancellationToken) is true, "rollback releases the catalogue lock");
	await contenderTransaction.CommitAsync(cancellationToken);
	await using var next = await acquire(first, cancellationToken);
	await next.CommitAsync(cancellationToken);
}

static async Task VerifyRepositoryConstraintAsync(DbContextOptions<TrackerDbContext> options, CancellationToken cancellationToken)
{
	await using var db = new TrackerDbContext(options);
	db.Libraries.Add(new() { Key = "duplicate-repo", Name = "Duplicate repo", Language = "C#", RepositoryUrl = "https://github.com/testorg/trackerlib" });
	var conflict = await ExpectThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(cancellationToken), "the database rejects a case-only repository duplicate");
	Expect(conflict.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Libraries_NormalizedRepositoryUrl" }, "the normalized repository index enforces uniqueness");
}

static async Task VerifyGitHubSyncOverviewAsync(DbContextOptions<TrackerDbContext> options, Guid implementationId, Guid otherId, CancellationToken cancellationToken)
{
	await using var db = new TrackerDbContext(options);
	var now = DateTimeOffset.UtcNow;
	db.PullRequests.AddRange(
		new() { ImplementationId = implementationId, RepositoryOwner = "TestOrg", RepositoryName = "TrackerLib", Number = 1, Url = "https://github.com/TestOrg/TrackerLib/pull/1",
			LastCheckedAt = now.AddMinutes(-2), LastSuccessfulCheckAt = now.AddHours(-2), NextCheckAt = now.AddMinutes(2), LastSyncOutcome = GitHubSyncOutcome.RateLimited },
		new() { ImplementationId = otherId, RepositoryOwner = "TestOrg", RepositoryName = "OtherLib", Number = 2, Url = "https://github.com/TestOrg/OtherLib/pull/2" });
	await db.SaveChangesAsync(cancellationToken);

	var reader = typeof(GitHubSyncOverview)
		.GetMethod("ReadAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
	var request = (Task)reader.Invoke(null, [db, true, true, 600, "TestOrg", cancellationToken])!;
	await request;
	var overview = request.GetType().GetProperty("Result")!.GetValue(request)!;
	var result = System.Text.Json.JsonSerializer.SerializeToElement(overview, new System.Text.Json.JsonSerializerOptions
	{
		Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
	});
	Expect(result.GetProperty("Mode").GetString() == "PreviewDisabled", "preview does not poll GitHub");
	Expect(result.GetProperty("Tracked").GetInt32() is 2 && result.GetProperty("Due").GetInt32() is 1, "scheduled backoff is not due");
	var limited = result.GetProperty("Rows").EnumerateArray().Single(row => row.GetProperty("Number").GetInt32() is 1);
	Expect(limited.GetProperty("Outcome").GetString() == "RateLimited", "the failed attempt is not reported as successful");
	Expect(limited.GetProperty("LastSuccess").GetDateTimeOffset() < limited.GetProperty("LastAttempt").GetDateTimeOffset(), "last success survives later failures");
	Expect(limited.GetProperty("EligibleAt").GetDateTimeOffset() > now, "explicit backoff wins over normal cadence");
	Console.WriteLine("Passed: GitHub diagnostics projection, retry eligibility, and last success retention.");
}

static async Task<T> ExpectThrowsAsync<T>(Func<Task> action, string message) where T : Exception
{
	try
	{
		await action();
	}
	catch (T exception)
	{
		return exception;
	}

	throw new InvalidOperationException($"Failed: {message}.");
}

static void Expect(bool condition, string message)
{
	if (!condition)
		throw new InvalidOperationException($"Failed: {message}.");
}


static async Task VerifyRequestUpdateReadsAsync(TrackerDbContext db, DbContextOptions<TrackerDbContext> options, CancellationToken token)
{
	const string requester = "995110", otherRequester = "995111", guild = "995120", otherGuild = "995121";
	var now = DateTimeOffset.UtcNow;
	var read = new BotRegistrationRequest { GuildId = guild, BotId = "995130", RequesterId = requester, CreatedAt = now, Decision = "approved", ReviewedAt = now };
	var another = new BotRegistrationRequest { GuildId = guild, BotId = "995131", RequesterId = requester, CreatedAt = now, Decision = "declined", ReviewedAt = now };
	var pending = new BotRegistrationRequest { GuildId = guild, BotId = "995132", RequesterId = requester, CreatedAt = now };
	var otherUser = new BotRegistrationRequest { GuildId = guild, BotId = "995133", RequesterId = otherRequester, CreatedAt = now, Decision = "approved", ReviewedAt = now };
	var unrelatedGuild = new BotRegistrationRequest { GuildId = otherGuild, BotId = "995134", RequesterId = requester, CreatedAt = now, Decision = "approved", ReviewedAt = now };
	db.AddRange(read, another, pending, otherUser, unrelatedGuild);
	await db.SaveChangesAsync(token);

	Expect(await ActivityTestBotSelfService.MarkRequestUpdatesReadAsync(db, requester, [guild],
		[read.Id, pending.Id, otherUser.Id, unrelatedGuild.Id], token) is 1,
		"only decided requests owned by the viewer in a configured server can be marked read");
	await using var reconnected = new TrackerDbContext(options);
	var rows = await reconnected.Set<BotRegistrationRequest>().AsNoTracking()
		.Where(row => row.RequesterId == requester || row.RequesterId == otherRequester)
		.ToDictionaryAsync(row => row.Id, token);
	Expect(rows.Count is 5 && rows[read.Id].UpdateReadAt is not null &&
		rows[read.Id].Decision == "approved" && rows[another.Id].UpdateReadAt is null &&
		rows[pending.Id].UpdateReadAt is null && rows[otherUser.Id].UpdateReadAt is null &&
		rows[unrelatedGuild.Id].UpdateReadAt is null,
		"reads survive reconnecting without deleting history or clearing another user's or later updates");
	Expect(await ActivityTestBotSelfService.MarkRequestUpdatesReadAsync(reconnected, requester, [guild], [read.Id], token) is 0,
		"marking an already read update is idempotent");
	Expect(await ActivityTestBotSelfService.MarkRequestUpdatesReadAsync(reconnected, requester, [guild], [read.Id, another.Id], token) is 1,
		"mark all read clears the remaining seen decision");
	Console.WriteLine("Passed: bot request updates stay read after reconnecting, with ownership, pending and history preserved.");
}

static void VerifyEmbeddedAppEligibility()
{
	static DiscordGuildEmbeddedApplication Read(string json) => DiscordJson.DeserializeObject<DiscordGuildEmbeddedApplication>(json, null);
	var snapshot = GuildEmbeddedApps.Summarize([
		Read("""{"application":{"id":"100","bot":{"id":"200"}},"status":{"supported":true}}"""),
		Read("""{"application":{"id":"101","bot":{"id":"201"}},"status":{"supported":false,"reason":2}}"""),
		Read("""{"application":{"id":"102","bot":null},"status":{"supported":false,"reason":1}}"""),
		Read("""{"application":{"id":"103","bot":{"id":"203"}},"status":{"supported":false,"reason":99}}"""),
		Read("""{"application":{"id":"104","bot":{"id":"204"}},"status":{"supported":false,"reason":2}}"""),
		Read("""{"application":{"id":"105","bot":{"id":"204"}},"status":{"supported":true}}""")
	]);
	Expect(snapshot.ByApplication[100] == "enabled" && snapshot.ByBot[200] == "enabled"
		&& !snapshot.ByBot.ContainsKey(100), "app and bot identifiers are not interchangeable");
	Expect(snapshot.ByBot[201] == "surface-not-supported" && snapshot.ByApplication[102] == "requires-bot",
		"known reasons distinguish unsupported surfaces from missing bot installations");
	Expect(!snapshot.ByApplication.ContainsKey(103) && !snapshot.ByBot.ContainsKey(203)
		&& !snapshot.ByBot.ContainsKey(204), "unknown or ambiguous entries stay unknown");
}
