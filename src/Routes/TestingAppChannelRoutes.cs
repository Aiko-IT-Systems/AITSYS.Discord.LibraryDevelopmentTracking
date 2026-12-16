// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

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
using Microsoft.Extensions.Logging;

using static AITSYS.Discord.LibraryDevelopmentTracking.Helpers.TrackerHttpResults;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static partial class TestingAppChannelRoutes
{
	private const Permissions View = Permissions.AccessChannels;
	private const int MaxAppsPerCategory = 10;
	private const int MaxGuildChannels = 500;
	private const int MaxGuildCategories = 50;
	private const int MaxChannelsPerCategory = 50;
	private const int MaxGuests = 20;
	private const int MaxPreloadedMembers = 500;
	private const string AuditReason = "Tracker Testing self-service";

	private sealed record CategoryMoveChoice(string Id, bool AccessDiffers, bool CanKeepAccess, bool CanUseCategoryAccess);
	private sealed record BotChoice(string Id, string Name, string? AvatarHash = null);
	private sealed record GuestChoice(string Id, string Username, string? DisplayName, string? AvatarHash, bool IsBot = false);
	private sealed record ChannelRow(string Id, string Name, string? AppId, string? ParentId, bool IsPrivate, string[] GuestIds, bool Editable, bool IsCategory)
	{
		public string? Revision { get; init; }
		public bool Deletable { get; init; }
		public bool Protected { get; init; }
		public bool CanAddChannel { get; init; }
		public bool CanMove { get; init; }
		public CategoryMoveChoice[] MoveCategories { get; init; } = [];
		public SlotCapacity? ChildSlots { get; init; }
		public bool VisibilityLocked { get; init; }
		public bool PreservesCustomAccess { get; init; }
		public GuestChoice[] GuestMembers { get; init; } = [];
	}
	private sealed record ChannelInput(string? Name, string[]? AppIds, bool Private, string[]? GuestIds, bool Category, string? ChannelId, string? Revision, bool Delete = false, string? TargetCategoryId = null, string? CategoryRevision = null, bool RenameOnly = false, bool MoveOnly = false, bool UseCategoryAccess = false);
	private sealed record Access(DiscordGuild Guild, DiscordMember Member, GuildRoleSettings Settings, Dictionary<ulong, BotChoice> Apps, ulong TrackerId);
	private sealed record ChannelSnapshot(BotChoice[] Apps, ChannelRow[] Channels, bool AllowCategories, bool CanCreate, bool ManagementEnabled = true, SlotCapacity? ServerChannels = null, SlotCapacity? ServerCategories = null, SlotCapacity? DefaultCategory = null, string? DefaultCategoryId = null, string? DefaultCategoryRevision = null);

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview)
	{
		var configured = BotRegistryRoutes.GetRegistryGuilds(config);
		var routes = app.MapGroup(ApiV1.Activity + "/testing/app-channels/{guildId}");
		routes.MapGet("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, ActivitySystemHealth health, string guildId, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (designPreview)
				return auth.IsDesignModeActive ? await PreviewAsync(context, db, configured, guildId, null, token) : Results.NotFound();
			var access = await AuthorizeAsync(context, db, discord, configured, guildId, token, requireManagement: false);
			if (access is null)
				return Error(403, "App channels are not available in this server.");
			try
			{
				var channels = new GuildChannelInventory(await health.ReadGuildChannelsAsync(access.Guild, token));
				var managed = await ReadManagedAsync(db, guildId, token);
				var capacity = MeasureCapacity(channels.All.Select(channel => (channel.Type, channel.ParentId)));
				var defaultCategory = FindCategory(channels, access.Settings.AppChannelCategoryId);
				// Discord is the source of truth. This also discovers pre-existing channels that have no tracker row.
				var moveCategories = access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories
					? channels.All.Where(channel => CanUseMoveCategory(access, channel, channels, managed)).ToArray() : [];
				var rows = channels.All.Where(channel => CanList(access, channel))
					.Select(channel => Describe(access, channel, channels, managed, moveCategories: moveCategories)).ToList();
				if (access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories)
					rows.AddRange(channels.All.Where(channel => channel.Type == ChannelType.Category && (CanManageCategoryAccess(access, channel, channels) || CanDelete(access, channel, channels, managed) || CanUseMoveCategory(access, channel, channels, managed)))
						.Select(channel => Describe(access, channel, channels, managed, capacity)));
				return Results.Json(new ChannelSnapshot([.. access.Apps.Values.OrderBy(bot => bot.Name, StringComparer.OrdinalIgnoreCase)],
					[.. rows.OrderByDescending(row => row.IsCategory).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)],
					access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null,
					access.Settings.AllowAppChannelCreation,
					access.Settings.AllowAppChannelCreation ? capacity.ServerChannels : null,
					access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories ? capacity.ServerCategories : null,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null ? capacity.ChildSlots(defaultCategory.Id) : null,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null ? DiscordSnowflake.Format(defaultCategory.Id) : null,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null ? Revision(defaultCategory, channels.GetChildren(defaultCategory.Id)) : null));
			}
			catch (Exception ex) when (IsDiscordError(ex))
			{
				return Error(503, "Discord channels are temporarily unavailable.");
			}
		});

		routes.MapGet("/member-options", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, ActivitySystemHealth health, string guildId, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (designPreview)
				return await CanSearchPreviewMembersAsync(context, auth, db, configured, guildId, token)
					? Results.Json(new { members = s_previewGuests }) : Results.NotFound();

			var access = await AuthorizeAsync(context, db, discord, configured, guildId, token, includeApps: false);
			if (access is null)
				return Results.NotFound();

			var guild = access.Guild;
			var members = ReadGuestOptions(guild.Members, () => health.HasLiveGuildMemberCache(guild), access.Member.Id);
			return Results.Json(new { members = members?.Select(ToGuest).ToArray() });
		});

		routes.MapGet("/members", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, ActivitySystemHealth health, string guildId, string? q, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			var query = q?.Trim().TrimStart('@') ?? "";
			if (query.Length is 0 or > 40 || query.Any(char.IsControl))
				return Results.Json(Array.Empty<GuestChoice>());
			if (designPreview)
			{
				return !await CanSearchPreviewMembersAsync(context, auth, db, configured, guildId, token)
					? Results.NotFound()
					: Results.Json(s_previewGuests.Where(person => person.Username.Contains(query, StringComparison.OrdinalIgnoreCase) || person.Id == query));
			}
			var access = await AuthorizeAsync(context, db, discord, configured, guildId, token, includeApps: false);
			if (access is null)
				return Results.NotFound();
			try
			{
				var guild = access.Guild;
				var matches = await FindGuestMembersAsync(guild.Members, () => health.HasLiveGuildMemberCache(guild), access.Member.Id, query,
					id => guild.TryGetMemberAsync(id, fetch: true, cancellationToken: token),
					() => guild.SearchMembersAsync(query, MaxGuests, token));
				return Results.Json(matches.Select(ToGuest));
			}
			catch (Exception ex) when (IsDiscordError(ex))
			{
				return Error(503, "Discord member search is temporarily unavailable.");
			}
		});

		routes.MapPost("/", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			ILogger<DiscordBot> logger, string guildId, ChannelInput input, CancellationToken token) =>
		{
			if (designPreview)
				return auth.IsDesignModeActive ? await PreviewAsync(context, db, configured, guildId, input, token) : Results.NotFound();
			if (!DiscordSnowflake.TryParseCanonical(guildId, out var id) || !configured.Contains(id))
				return Results.NotFound();
			var gate = TestingChannelSync.Gate(id);
			if (!await gate.WaitAsync(0, token))
				return Error(409, "Another channel change is in progress. Try again in a moment.");
			var created = new List<string>();
			var updated = 0;
			var creatingAppChannel = false;
			var overwriteCount = 0;
			try
			{
				var access = await AuthorizeAsync(context, db, discord, configured, guildId, token);
				if (access is null)
					return Error(403, "App channel management is not available in this server.");
				if (input.MoveOnly ? !IsMoveRequest(input) : input.UseCategoryAccess)
					return Error(400, "Choose an app channel and a destination category without changing its name or access.");
				if (input.RenameOnly && (input.ChannelId is null || input.Delete || input.Name is null))
					return Error(400, "Choose an app channel and a new name.");
				if (!TryIds(input.RenameOnly ? [] : input.GuestIds ?? [], MaxGuests, out var guests))
					return Error(400, $"Choose at most {MaxGuests} distinct server member IDs.");
				if (!input.Private && guests.Length > 0)
					return Error(400, "A public channel does not need a member allowlist.");
				foreach (var guest in guests)
					if (await access.Guild.TryGetMemberAsync(guest, fetch: true, cancellationToken: token) is not { IsBot: false })
						return Error(400, "Every allowlisted ID must be a person in this server.");

				var channels = new GuildChannelInventory(await access.Guild.GetChannelsAsync(token));
				var reason = $"{AuditReason} (requested by {access.Member.Id})";
				var people = input.Private ? guests.Append(access.Member.Id).Distinct().ToArray() : [];
				if (input.Delete && input.ChannelId is null)
					return Error(400, "Choose a channel to delete.");
				if (input.ChannelId is not null)
				{
					if (!DiscordSnowflake.TryParseCanonical(input.ChannelId, out var channelId) || channels.FindById(channelId) is not { } target)
						return Results.NotFound();
					if (IsProtectedTarget(access, target, channels))
						return (target.Type == ChannelType.Category ? CanManageCategoryAccess(access, target, channels) : CanList(access, target))
							? Error(403, TrackerAppChannelProtection.Message) : Results.NotFound();
					if (input.MoveOnly)
						return await MoveAsync(db, discord, access, input, target, channels, reason, token);
					var managed = input.Delete || target.Type == ChannelType.Category ? await ReadManagedAsync(db, guildId, token) : null;
					if (input.Delete ? !CanDelete(access, target, channels, managed!) : !CanEdit(access, target, channels, managed))
						return Results.NotFound();
					if (string.IsNullOrEmpty(input.Revision) || input.Revision != Revision(target, channels.GetChildren(target.Id)))
						return Error(409, "The channel or its permissions changed. Refresh before continuing.");
					if (input.Delete)
						return await DeleteAsync(db, discord, access, target, channels, managed!, reason, token);
					var newName = input.Name?.Trim();
					if (input.RenameOnly && target.Type != ChannelType.Application)
						return Error(400, "Only individual app channels can be renamed.");
					newName = target.Type == ChannelType.Application && newName != target.Name ? newName : null;
					if (newName is not null && !IsValidAppChannelName(newName))
						return Error(400, "Use 2–80 lowercase letters, digits or hyphens for the channel name.");
					if (newName is not null && channels.All.Any(channel => channel.Id != target.Id && channel.ParentId == target.ParentId
						&& string.Equals(channel.Name, newName, StringComparison.OrdinalIgnoreCase)))
						return Error(409, "That name is already in use at this location.");
					if (input.RenameOnly && newName is null)
						return Results.Json(new { updated = 0 });
					var children = target.Type == ChannelType.Category
						? channels.GetChildren(target.Id) : [];
					// Tighten child permissions before their category, so a private update cannot leave a public child behind.
					foreach (var expected in children.Append(target))
					{
						var channel = await discord.GetChannelAsync(expected.Id, fetch: true, cancellationToken: token);
						if (TrackerAppChannelProtection.IsProtected(channel, access.TrackerId))
							return Partial(created, updated, TrackerAppChannelProtection.Message);
						if (channel.Id != expected.Id || channel.GuildId != id || Revision(channel, []) != Revision(expected, []))
							return Partial(created, updated, "The channel or its permissions changed. Refresh before continuing.");
						if (channel.Type == ChannelType.Category && TrackerAppChannelProtection.IsProtectedTarget(channel,
							await access.Guild.GetChannelsAsync(token), access.TrackerId))
							return Partial(created, updated, TrackerAppChannelProtection.Message);
						if (input.RenameOnly)
						{
							await VerifyUpdateAsync(discord, channel, null, reason, newName, token);
							updated++;
							continue;
						}
						var overwrites = channel.Type == ChannelType.Application && !HasSimpleOverwrites(access, channel)
							? TestingChannelAccessOverwrites.PlanEdit(id, IsPrivate(channel, id), input.Private,
								people.Where(person => person != access.Member.Id || !channel.PermissionOverwrites.Any(overwrite =>
									overwrite.Id == person && overwrite.Type == OverwriteType.Member && !IsGuestOverwrite(overwrite))),
								ReadOverwrites(channel), person => IsStructuralMember(access, channel, person))
							: BuildOverwrites(id, input.Private, people, StructuralOverwrites(access, channel));
						if (overwrites is null)
							return Partial(created, updated, "This change would replace custom Discord access. Adjust it in Discord instead.");
						await VerifyUpdateAsync(discord, channel, overwrites, reason, channel.Id == target.Id ? newName : null, token);
						updated++;
					}
					return Results.Json(new { updated });
				}

				if (access.Apps.Count is 0)
					return Error(403, "Maintain an eligible bot in this server before creating app channels or categories.");
				if (!TryIds(input.AppIds ?? [], input.Category ? MaxAppsPerCategory : 1, out var apps)
					|| (!input.Category && apps.Length is 0) || !apps.All(access.Apps.ContainsKey))
					return Error(403, "Only active bots you maintain in this server can get app channels.");
				var name = input.Name?.Trim();
				if (name is null || name.Length is < 2 or > 80 || (!input.Category && !ChannelName().IsMatch(name)) || name.Any(char.IsControl))
					return Error(400, "Enter a valid name. App channel names use lowercase letters, digits and hyphens.");
				if (input.Category && !access.Settings.AllowAppChannelCategories)
					return Error(403, "Creating app categories is turned off in this server.");
				DiscordChannel? existingCategory = null;
				if (input.TargetCategoryId is not null)
				{
					if (input.Category || input.Private || guests.Length is not 0)
						return Error(400, "A new channel in an existing category inherits its access.");
					existingCategory = FindCategory(channels, input.TargetCategoryId);
					var managed = await ReadManagedAsync(db, guildId, token);
					if (existingCategory is null || !CanAddAppChannel(access, existingCategory, channels, managed))
						return Results.NotFound();
					if (input.CategoryRevision != Revision(existingCategory, channels.GetChildren(existingCategory.Id)))
						return Error(409, "This category changed. Refresh before adding a channel.");
				}
				var anchor = existingCategory ?? FindCategory(channels, input.Category ? access.Settings.AppChannelBeforeCategoryId : access.Settings.AppChannelCategoryId);
				if (anchor is null)
					return Error(409, "An admin needs to choose a valid placement category in Server Settings.");
				var capacity = MeasureCapacity(channels.All.Select(channel => (channel.Type, channel.ParentId)));
				var capacityError = CreationCapacityError(capacity, input.Category, apps.Length, anchor.Id, existingCategory is not null);
				if (capacityError is not null)
					return Error(409, capacityError);
				if (channels.All.Any(channel => string.Equals(channel.Name, name, StringComparison.OrdinalIgnoreCase)
					&& (input.Category ? channel.Type == ChannelType.Category : channel.ParentId == anchor.Id)))
					return Error(409, "That name is already in use at this location.");
				foreach (var appId in apps)
					if (await access.Guild.TryGetMemberAsync(appId, fetch: true, cancellationToken: token) is not { IsBot: true })
						return Error(409, "Every selected bot must still be installed in this server.");

				var parent = anchor;
				if (input.Category)
				{
					var defaultCategory = FindCategory(channels, access.Settings.AppChannelCategoryId);
					if (defaultCategory is null || defaultCategory.Id == anchor.Id)
						return Error(409, "Choose separate default and placement categories in Server Settings.");
					var managed = await ReadManagedAsync(db, guildId, token);
					parent = await access.Guild.CreateChannelCategoryAsync(name, BuildOverwrites(id, input.Private, people, []), reason, token);
					created.Add(DiscordSnowflake.Format(parent.Id));
					try
					{
						await PlaceNewCategoryAsync(discord, access, defaultCategory.Id, anchor.Id, parent.Id, managed, config, reason, token);
					}
					catch (Exception ex) when (IsDiscordError(ex) || ex is OperationCanceledException)
					{
						logger.LogWarning(ex, "Could not verify the new App Channel category order in guild {GuildId} after creating category {CategoryId}.", id, parent.Id);
						if (await RollBackCategoryAsync(discord, access, parent, reason, logger))
						{
							created.Remove(DiscordSnowflake.Format(parent.Id));
							return Error(409, "Discord did not confirm the requested category order. The new category was removed.");
						}
						return Partial(created, updated, "Discord did not confirm the category order. The new category may still exist; check Discord before retrying.");
					}
					await RecordAsync(db, access, parent, token);
				}

				foreach (var appId in apps)
				{
					var childName = input.Category ? BotChannelName(access.Apps[appId].Name, appId) : name;
					var overwrites = existingCategory is null ? BuildOverwrites(id, input.Private, people, [])
						: existingCategory.PermissionOverwrites.Select(overwrite => new DiscordOverwriteBuilder(overwrite)).ToArray();
					overwriteCount = overwrites.Length;
					creatingAppChannel = true;
					var channel = await access.Guild.CreateApplicationChannelAsync(childName, appId, parent,
						overwrites: overwrites, reason: reason, cancellationToken: token);
					creatingAppChannel = false;
					created.Add(DiscordSnowflake.Format(channel.Id));
					var read = await discord.GetChannelAsync(channel.Id, fetch: true, cancellationToken: token);
					var expectedPrivate = existingCategory is null ? input.Private : IsPrivate(existingCategory, id);
					IEnumerable<string> expectedGuests = existingCategory is null ? people.Select(DiscordSnowflake.Format).Order(StringComparer.Ordinal) : GuestIds(access, existingCategory);
					if (!HasSimpleOverwrites(access, read) || !GuestIds(access, read).SequenceEqual(expectedGuests)
						|| read.Type != ChannelType.Application || read.ApplicationId != appId || read.GuildId != id
						|| IsPrivate(read, id) != expectedPrivate)
						return Partial(created, updated, "Discord returned different channel details. Check the created channels before retrying.");
					await RecordAsync(db, access, read, token);
					if (read.ParentId != parent.Id)
					{
						logger.LogWarning("Discord created App Channel {ChannelId} in guild {GuildId} with parent {ActualParentId}, expected {ExpectedParentId}.", read.Id, id, read.ParentId, parent.Id);
						return Partial(created, updated, read.ParentId is null
							? "Discord created the channel without its category. Refresh and use Move to place it; do not create it again."
							: "Discord placed the channel in a different category. Check Discord before retrying.");
					}
				}
				return Results.Json(new { created });
			}
			catch (BadRequestException ex) when (input.ChannelId is null && ex.Code is 30013 or 30030)
			{
				return Partial(created, updated, ex.Code is 30013 ? "Discord says this server has no channel slots left."
					: "Discord says this server has no category slots left.");
			}
			catch (Exception ex) when (IsDiscordError(ex) || ex is DbUpdateException)
			{
				if (creatingAppChannel && ex is BadRequestException rejected)
				{
					var validation = DescribeCreateValidation(rejected.Errors);
					logger.LogWarning("Discord rejected App Channel creation in guild {GuildId}. HTTP 400, Discord code {DiscordCode}, validation {Validation}, requested private {RequestedPrivate}, overwrite count {OverwriteCount}, trace {TraceId}.",
						id, rejected.Code, validation, input.Private, overwriteCount, context.TraceIdentifier);
					if (rejected.Code is 50035 && validation.Split(", ").Contains("body.application_id:APP_CHANNEL_APPLICATION_NOT_EMBEDDED", StringComparer.Ordinal))
					{
						const string message = "Discord says the selected application isn’t enabled for App Channels. Check its Activities settings in the Discord Developer Portal.";
						return created.Count is 0 && updated is 0 ? Error(400, message) : Partial(created, updated, message);
					}
				}
				else
					logger.LogWarning(ex, "A Testing channel operation did not finish in guild {GuildId}.", id);
				return Partial(created, updated, "Discord could not finish the channel change. Refresh before retrying.");
			}
			finally
			{
				gate.Release();
			}
		});
	}

	internal static string DescribeCreateValidation(string? errors)
	{
		if (errors is null || errors.Length > 16_384)
			return "unavailable";
		try
		{
			using var document = JsonDocument.Parse(errors, new JsonDocumentOptions { MaxDepth = 12 });
			var fields = new HashSet<string>(StringComparer.Ordinal);
			Visit(document.RootElement, "body");
			return fields.Count is 0 ? "none" : string.Join(", ", fields.Order(StringComparer.Ordinal));

			void Visit(JsonElement element, string path)
			{
				if (fields.Count >= 12 || element.ValueKind != JsonValueKind.Object)
					return;
				foreach (var property in element.EnumerateObject())
				{
					if (fields.Count >= 12)
						break;
					if (property.NameEquals("_errors") && property.Value.ValueKind == JsonValueKind.Array)
					{
						foreach (var error in property.Value.EnumerateArray())
						{
							var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value)
								&& value.ValueKind == JsonValueKind.String ? value.GetString() : null;
							fields.Add(code is { Length: > 0 and <= 64 } && code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
								? $"{path}:{code}" : path);
							if (fields.Count >= 12)
								break;
						}
						continue;
					}
					// Only schema names and small array indices. Never log Discord's free-form messages or submitted values.
					var key = property.Name switch
					{
						"name" or "type" or "parent_id" or "application_id" or "permission_overwrites" or "allow" or "deny" or "id" or "flags" => property.Name,
						var index when index.Length is > 0 and <= 2 && index.All(char.IsAsciiDigit) => index,
						_ => "other"
					};
					Visit(property.Value, $"{path}.{key}");
				}
			}
		}
		catch (JsonException)
		{
			return "unavailable";
		}
	}

	private static async Task<bool> RollBackCategoryAsync(DiscordClient discord, Access access, DiscordChannel created, string reason, ILogger logger)
	{
		// A browser disconnect must not cancel cleanup of a category Discord already created.
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		try
		{
			var current = await discord.GetChannelAsync(created.Id, fetch: true, cancellationToken: timeout.Token);
			if (current.Id != created.Id || current.GuildId != access.Guild.Id || current.Type != ChannelType.Category
				|| current.Name != created.Name || Revision(current, []) != Revision(created, [])
				|| TrackerAppChannelProtection.IsProtected(current, access.TrackerId)
				|| (await access.Guild.GetChannelsAsync(timeout.Token)).Any(channel => channel.ParentId == current.Id))
				return false;
			await current.DeleteAsync(reason + " (placement rollback)", timeout.Token);
			return true;
		}
		catch (NotFoundException)
		{
			return true;
		}
		catch (Exception ex) when (IsDiscordError(ex) || ex is OperationCanceledException)
		{
			logger.LogWarning(ex, "Could not roll back new Testing category {CategoryId} in guild {GuildId}.", created.Id, access.Guild.Id);
			return false;
		}
	}

	private static async Task<IResult> DeleteAsync(TrackerDbContext db, DiscordClient discord, Access access, DiscordChannel target,
		GuildChannelInventory channels, IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, string reason, CancellationToken token)
	{
		var children = target.Type == ChannelType.Category
			? channels.GetChildren(target.Id) : [];
		List<string> deleted = [];
		try
		{
			foreach (var expected in children.Append(target))
			{
				var current = await discord.GetChannelAsync(expected.Id, fetch: true, cancellationToken: token);
				if (TrackerAppChannelProtection.IsProtected(current, access.TrackerId))
					return DeleteResult(deleted, TrackerAppChannelProtection.Message);
				if (!IsDeletionTargetInScope(access.Guild.Id, current, managed, requireActivityManagement: target.Type == ChannelType.Category)
					|| Revision(current, []) != Revision(expected, []))
					return DeleteResult(deleted, "A channel changed during deletion. No further channels were removed.");
				if (current.Type == ChannelType.Category && (await access.Guild.GetChannelsAsync(token)).Any(channel => channel.ParentId == current.Id))
					return DeleteResult(deleted, "The category is no longer empty. The category was kept.");
				await current.DeleteAsync(reason, token);
				deleted.Add(DiscordSnowflake.Format(current.Id));
			}
			return Results.Json(new { deleted = deleted.Count });
		}
		catch (Exception ex) when (IsDiscordError(ex))
		{
			return DeleteResult(deleted, "Discord could not finish deleting. Refresh to see what remains.");
		}
		finally
		{
			if (deleted.Count > 0)
			{
				var guild = DiscordSnowflake.Format(access.Guild.Id);
				await db.Set<ManagedTestingChannel>().Where(row => row.GuildId == guild && deleted.Contains(row.ChannelId)).ExecuteDeleteAsync(token);
			}
		}
	}

	private static IResult DeleteResult(List<string> deleted, string message)
		=> Results.Json(new { message, deleted = deleted.Count }, statusCode: 409);

	internal static bool IsDeletionTargetInScope(ulong guildId, DiscordChannel channel,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, bool requireActivityManagement)
	{
		if (channel.GuildId != guildId)
			return false;
		var hasRecord = managed.TryGetValue(channel.Id, out var saved);
		return channel.Type switch
		{
			ChannelType.Category => hasRecord && saved!.ApplicationId is null,
			ChannelType.Application when channel.ApplicationId is > 0 and { } app
				=> hasRecord ? saved!.ApplicationId == DiscordSnowflake.Format(app) : !requireActivityManagement,
			_ => false
		};
	}

	private static async Task<Dictionary<ulong, ManagedTestingChannel>> ReadManagedAsync(TrackerDbContext db, string guildId, CancellationToken token)
		=> await db.Set<ManagedTestingChannel>().AsNoTracking().Where(row => row.GuildId == guildId)
			.ToDictionaryAsync(row => ulong.Parse(row.ChannelId, CultureInfo.InvariantCulture), token);

	private static async Task RecordAsync(TrackerDbContext db, Access access, DiscordChannel channel, CancellationToken token)
	{
		db.Add(new ManagedTestingChannel
		{
			GuildId = DiscordSnowflake.Format(access.Guild.Id),
			ChannelId = DiscordSnowflake.Format(channel.Id),
			CreatorId = DiscordSnowflake.Format(access.Member.Id),
			ApplicationId = channel.ApplicationId is { } app ? DiscordSnowflake.Format(app) : null
		});
		await db.SaveChangesAsync(token);
	}

	private static async Task<Access?> AuthorizeAsync(HttpContext context, TrackerDbContext db, DiscordClient discord,
		IReadOnlySet<ulong> configured, string guildId, CancellationToken token, bool requireManagement = true, bool includeApps = true)
	{
		if (!DiscordSnowflake.TryParseCanonical(guildId, out var id) || !configured.Contains(id)
			|| context.Items[typeof(ActivitySession)] is not ActivitySession session || !session.GuildIds.Contains(id)
			|| discord.CurrentUser is not { } tracker || !discord.Guilds.TryGetValue(id, out var guild) || guild.IsUnavailable)
			return null;
		var settings = await GuildRoleSettings.FindAsync(db, id, token);
		if (settings is not { TestBotsEnabled: true } || (requireManagement && !settings.AllowAppChannelCreation))
			return null;
		DiscordMember? member;
		try
		{
			member = await guild.TryGetMemberAsync(session.UserId, fetch: true, cancellationToken: token);
		}
		catch (Exception ex) when (IsDiscordError(ex))
		{
			return null;
		}
		if (member is not { IsBot: false } || !settings.AllowsTestBots(member.RoleIds))
			return null;

		var apps = new Dictionary<ulong, BotChoice>();
		if (includeApps)
		{
			var eligible = await ListChannelMaintainerBotsAsync(db, DiscordSnowflake.Format(session.UserId), guildId, [.. configured.Select(DiscordSnowflake.Format)],
				async (botId, ct) =>
				{
					try
					{
						return await guild.TryGetMemberAsync(botId, fetch: true, cancellationToken: ct) is { IsBot: true } bot
							&& bot.Id == botId;
					}
					catch (Exception ex) when (IsDiscordError(ex))
					{
						// An unverified cross-server installation must not grant access.
						return false;
					}
				}, token);
			foreach (var botId in eligible)
			{
				var bot = guild.Members.GetValueOrDefault(botId);
				apps[botId] = new(DiscordSnowflake.Format(botId), bot?.DisplayName ?? DiscordSnowflake.Format(botId), bot?.AvatarHash);
			}
		}
		return new(guild, member, settings, apps, tracker.Id);
	}

	internal static async Task<ulong[]> ListChannelMaintainerBotsAsync(TrackerDbContext db, string user, string targetGuild,
		string[] configuredGuilds, Func<ulong, CancellationToken, Task<bool>> verifyInstall, CancellationToken token)
	{
		if (!configuredGuilds.Contains(targetGuild, StringComparer.Ordinal))
			return [];

		var candidates = await ActivityTestBotSelfService.ListRegisteredAsync(db, user, configuredGuilds, token);
		var localRetired = await db.Set<BotRegistryEntry>().AsNoTracking()
			.Where(row => row.GuildId == targetGuild && row.RetiredAt != null)
			.Select(row => row.BotId).ToArrayAsync(token);
		var retired = localRetired.ToHashSet(StringComparer.Ordinal);
		List<ulong> allowed = [];
		foreach (var candidate in candidates.GroupBy(row => row.BotId, StringComparer.Ordinal))
		{
			if (retired.Contains(candidate.Key) || !DiscordSnowflake.TryParseCanonical(candidate.Key, out var botId))
				continue;
			if (candidate.Any(row => row.GuildId == targetGuild) || await verifyInstall(botId, token))
				allowed.Add(botId);
		}
		return [.. allowed];
	}

	private static ChannelRow Describe(Access access, DiscordChannel channel, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, ChannelCapacity? capacity = null, DiscordChannel[]? moveCategories = null)
	{
		var editable = access.Settings.AllowAppChannelCreation && CanEdit(access, channel, channels, managed);
		var deletable = access.Settings.AllowAppChannelCreation && CanDelete(access, channel, channels, managed);
		var canAdd = channel.Type == ChannelType.Category && deletable;
		var canMove = access.Settings.AllowAppChannelCreation && CanMove(access, channel, channels, managed);
		var actor = DiscordSnowflake.Format(access.Member.Id);
		var guests = editable ? GuestIds(access, channel).Where(id => id != actor).ToArray() : [];
		return new(DiscordSnowflake.Format(channel.Id), channel.Name, TrackerAppChannelProtection.AssociatedApplicationId(channel, access.TrackerId) is { } app ? DiscordSnowflake.Format(app) : null,
			channel.ParentId is { } parent ? DiscordSnowflake.Format(parent) : null, IsPrivate(channel, access.Guild.Id),
			guests,
			editable, channel.Type == ChannelType.Category)
		{
			Revision = editable || deletable || canMove ? Revision(channel, channels.GetChildren(channel.Id)) : null,
			Deletable = deletable,
			CanAddChannel = canAdd,
			CanMove = canMove,
			MoveCategories = canMove && moveCategories is not null
				? [.. moveCategories.Where(category => channel.ParentId != category.Id && channel.IsNsfw == category.IsNsfw)
					.Select(category => new CategoryMoveChoice(DiscordSnowflake.Format(category.Id),
						!HasMatchingCategoryAccess(access, channel, category),
						CanKeepAccessInCategory(access, channel, category), CanUseCategoryAccess(access, channel, channels)))
					.Where(choice => choice.CanKeepAccess || choice.CanUseCategoryAccess)]
				: [],
			ChildSlots = canAdd ? capacity?.ChildSlots(channel.Id, selfService: true) : null,
			Protected = IsProtectedTarget(access, channel, channels),
			VisibilityLocked = editable && LocksVisibility(access, channel),
			PreservesCustomAccess = editable && !HasSimpleOverwrites(access, channel),
			GuestMembers = [.. guests.Select(id => access.Guild.Members.GetValueOrDefault(ulong.Parse(id, CultureInfo.InvariantCulture)))
				.OfType<DiscordMember>().Where(member => !member.IsBot).Select(ToGuest)]
		};
	}

	private static async Task<bool> CanSearchPreviewMembersAsync(HttpContext context, ActivityAuthService auth, TrackerDbContext db,
		IReadOnlySet<ulong> configured, string guildId, CancellationToken token)
		=> auth.IsDesignModeActive && context.Items[typeof(ActivitySession)] is ActivitySession
			&& DiscordSnowflake.TryParseCanonical(guildId, out var id) && configured.Contains(id)
			&& await GuildRoleSettings.FindAsync(db, id, token) is { AllowAppChannelCreation: true };

	internal static DiscordMember[]? ReadGuestOptions(IReadOnlyDictionary<ulong, DiscordMember> members, Func<bool> cacheIsReady, ulong requesterId)
	{
		if (!cacheIsReady() || members.Count > MaxPreloadedMembers)
			return null;

		var options = members.Values.Where(member => IsEligibleGuest(member, requesterId))
			.OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(member => member.Id).ToArray();
		return cacheIsReady() && members.Count <= MaxPreloadedMembers ? options : null;
	}

	private static bool IsEligibleGuest(DiscordMember member, ulong requesterId)
		=> !member.IsBot && member.Id != requesterId;

	internal static async Task<DiscordMember[]> FindGuestMembersAsync(IReadOnlyDictionary<ulong, DiscordMember> members,
		Func<bool> cacheIsReady, ulong requesterId, string query, Func<ulong, Task<DiscordMember?>> fetchMember,
		Func<Task<IReadOnlyList<DiscordMember>>> searchMembers)
	{
		var exactId = DiscordSnowflake.TryParseCanonical(query, out var memberId) && query.Length >= 17;
		if (cacheIsReady())
		{
			DiscordMember[] matches = exactId
				? members.GetValueOrDefault(memberId) is { } member && IsEligibleGuest(member, requesterId) ? [member] : []
				: [.. members.Where(pair => IsEligibleGuest(pair.Value, requesterId))
					.Select(pair => pair.Value)
					.Where(member => member.Username.StartsWith(query, StringComparison.OrdinalIgnoreCase)
						|| member.DisplayName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
					.OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(member => member.Id).Take(MaxGuests)];
			if (cacheIsReady())
				return matches;
		}
		return exactId
			? await fetchMember(memberId) is { } fetchedMember && IsEligibleGuest(fetchedMember, requesterId) ? [fetchedMember] : []
			: [.. (await searchMembers()).Where(member => IsEligibleGuest(member, requesterId)).Take(MaxGuests)];
	}

	private static GuestChoice ToGuest(DiscordMember member)
		=> new(DiscordSnowflake.Format(member.Id), member.Username, member.DisplayName, member.AvatarHash);

	private static string Revision(DiscordChannel channel, IReadOnlyList<DiscordChannel> children)
	{
		var related = channel.Type == ChannelType.Category
			? children.Append(channel) : [channel];
		var key = string.Join(";", related.OrderBy(child => child.Id)
			.Select(child => $"{child.Id}:{child.ParentId}:{child.ApplicationId}:{child.Type}:{child.IsNsfw}:{child.Name.Length}:{child.Name}:" + string.Join(",", child.PermissionOverwrites
				.OrderBy(x => x.Id).ThenBy(x => x.Type).Select(x => $"{x.Id}:{x.Type}:{(ulong)x.Allowed}:{(ulong)x.Denied}"))));
		return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
	}

	internal static DiscordOverwriteBuilder[] BuildOverwrites(ulong guild, bool privateChannel, ulong[] guests, IEnumerable<DiscordOverwriteBuilder> structural)
	{
		var result = structural.ToList();
		if (privateChannel)
		{
			result.Add(new DiscordOverwriteBuilder(guild, OverwriteType.Role).Deny(View));
			result.AddRange(guests.Distinct().Where(id => id != guild && result.All(existing => existing.Target != id)).ToArray()
				.Select(id => new DiscordOverwriteBuilder(id).Allow(TestingChannelAccessOverwrites.GuestPermissions)));
		}
		return [.. result];
	}

	private static async Task VerifyUpdateAsync(DiscordClient discord, DiscordChannel channel, DiscordOverwriteBuilder[]? plan, string reason, string? name, CancellationToken token)
	{
		await channel.ModifyAsync(edit =>
		{
			if (name is not null)
				edit.Name = name;
			if (plan is not null)
				edit.PermissionOverwrites = plan;
			edit.AuditLogReason = reason;
		}, cancellationToken: token);
		var current = await discord.GetChannelAsync(channel.Id, fetch: true, cancellationToken: token);
		if (name is not null && current.Name != name)
			throw new HttpRequestException("Discord did not retain the requested channel name.");
		if (plan is not null && (!plan.All(expected => current.PermissionOverwrites.Any(actual => actual.Id == expected.Target && actual.Type == expected.Type
			&& actual.Allowed == expected.Allowed && actual.Denied == expected.Denied))
			|| current.PermissionOverwrites.Count != plan.Length))
			throw new HttpRequestException("Discord did not retain the requested permission overwrites.");
	}

	private static DiscordChannel? FindCategory(GuildChannelInventory channels, string? id)
		=> DiscordSnowflake.TryParseCanonical(id, out var value) && channels.FindById(value) is { Type: ChannelType.Category } category ? category : null;

	private static string BotChannelName(string name, ulong id)
	{
		var normalized = InvalidNameCharacter().Replace(name.ToLowerInvariant(), "-").Trim('-');
		return normalized.Length > 0 ? normalized[..Math.Min(normalized.Length, 60)] : $"app-{id}";
	}

	private static bool IsValidAppChannelName(string name)
		=> name.Length is >= 2 and <= 80 && ChannelName().IsMatch(name);

	[GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
	private static partial Regex ChannelName();

	[GeneratedRegex("[^a-z0-9]+")]
	private static partial Regex InvalidNameCharacter();

	private static bool TryIds(string[] values, int max, out ulong[] ids)
	{
		ids = [];
		if (values.Length > max)
			return false;
		var result = new HashSet<ulong>();
		foreach (var value in values)
			if (!DiscordSnowflake.TryParseCanonical(value, out var id) || !result.Add(id))
				return false;
		ids = [.. result];
		return true;
	}

	internal sealed record SlotCapacity(int Limit, int Remaining);
	internal sealed record ChannelCapacity(SlotCapacity ServerChannels, SlotCapacity ServerCategories, IReadOnlyDictionary<ulong, int> ChildCounts)
	{
		internal SlotCapacity ChildSlots(ulong parentId, bool selfService = false)
			=> Slots(selfService ? MaxAppsPerCategory : MaxChannelsPerCategory, this.ChildCounts.GetValueOrDefault(parentId));
	}

	private static SlotCapacity Slots(int limit, int used) => new(limit, Math.Max(0, limit - used));

	internal static ChannelCapacity MeasureCapacity(IEnumerable<(ChannelType Type, ulong? ParentId)> channels)
	{
		var count = 0;
		var categories = 0;
		Dictionary<ulong, int> children = [];
		foreach (var (type, parent) in channels)
		{
			if (type is ChannelType.NewsThread or ChannelType.PublicThread or ChannelType.PrivateThread)
				continue;
			count++;
			if (type == ChannelType.Category)
				categories++;
			else if (parent is { } id)
				children[id] = children.GetValueOrDefault(id) + 1;
		}
		return new(Slots(MaxGuildChannels, count), Slots(MaxGuildCategories, categories), children);
	}

	internal static string? CreationCapacityError(ChannelCapacity capacity, bool category, int channels, ulong? parentId, bool selfService)
	{
		return capacity.ServerChannels.Remaining < channels + (category ? 1 : 0)
			? "This server does not have enough channel slots left."
			: category && capacity.ServerCategories.Remaining is 0
			? "This server has reached its category limit."
			: !category && parentId is { } parent && capacity.ChildSlots(parent, selfService).Remaining is 0
			? selfService ? "This app category has reached the tracker’s 10-channel limit." : "The default app category has reached Discord’s 50-channel limit."
			: null;
	}

	private static bool IsDiscordError(Exception ex) => ex is DisCatSharpException or HttpRequestException;

	private static IResult Partial(List<string> created, int updated, string message)
		=> Results.Json(new { message, created, updated }, statusCode: created.Count is 0 && updated is 0 ? 502 : 409);
}
