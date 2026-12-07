// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later. See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static partial class TestingAppChannelRoutes
{
	private const Permissions View = Permissions.AccessChannels;
	private const Permissions GuestPermissions = View | Permissions.ReadMessageHistory;
	private const int MaxAppsPerCategory = 10;
	private const int MaxGuildChannels = 500;
	private const int MaxGuildCategories = 50;
	private const int MaxChannelsPerCategory = 50;
	private const int MaxGuests = 20;
	private const int CategoryAnchorPosition = 9999;
	private static readonly ConcurrentDictionary<(ulong User, string Guild), List<ChannelRow>> s_previewChannels = new();
	private static long s_previewId = 900000000000001000L;
	private const string AuditReason = "Tracker Testing self-service";

	private sealed record BotChoice(string Id, string Name, string? AvatarHash = null);
	private sealed record GuestChoice(string Id, string Username, string? DisplayName, string? AvatarHash, bool IsBot = false);
	private static readonly GuestChoice[] s_previewGuests = [
		new("900000000000000201", "mika", "Mika", null),
		new("900000000000000202", "miso", "Miso", null),
		new("900000000000000203", "nori", "Nori", null)
	];
	private sealed record ChannelRow(string Id, string Name, string? AppId, string? ParentId, bool IsPrivate, string[] GuestIds, bool Editable, bool IsCategory)
	{
		public string? Revision { get; init; }
		public bool Deletable { get; init; }
		public bool Protected { get; init; }
		public bool CanAddChannel { get; init; }
		public SlotCapacity? ChildSlots { get; init; }
		public bool VisibilityLocked { get; init; }
		public bool PreservesCustomAccess { get; init; }
		public GuestChoice[] GuestMembers { get; init; } = [];
	}
	private sealed record ChannelInput(string? Name, string[]? AppIds, bool Private, string[]? GuestIds, bool Category, string? ChannelId, string? Revision, bool Delete = false, string? TargetCategoryId = null, string? CategoryRevision = null, bool RenameOnly = false);
	private sealed record Access(DiscordGuild Guild, DiscordMember Member, GuildRoleSettings Settings, Dictionary<ulong, BotChoice> Apps, ulong TrackerId);
	private sealed record ChannelSnapshot(BotChoice[] Apps, ChannelRow[] Channels, bool AllowCategories, bool CanCreate, bool ManagementEnabled = true, SlotCapacity? ServerChannels = null, SlotCapacity? ServerCategories = null, SlotCapacity? DefaultCategory = null);

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview)
	{
		var configured = TestBotRegistryRoutes.GetRegistryGuilds(config);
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
				var channels = await health.ReadGuildChannelsAsync(access.Guild, token);
				var managed = await ReadManagedAsync(db, guildId, token);
				var capacity = MeasureCapacity(channels.Select(channel => (channel.Type, channel.ParentId)));
				var defaultCategory = FindCategory(channels, access.Settings.AppChannelCategoryId);
				// Discord is the source of truth. This also discovers pre-existing channels that have no tracker row.
				var rows = channels.Where(channel => CanList(access, channel)).Select(channel => Describe(access, channel, channels, managed)).ToList();
				if (access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories)
					rows.AddRange(channels.Where(channel => channel.Type == ChannelType.Category && (IsOwnedCategory(access, channel, channels) || CanDelete(access, channel, channels, managed)))
						.Select(channel => Describe(access, channel, channels, managed, capacity)));
				return Results.Json(new ChannelSnapshot([.. access.Apps.Values.OrderBy(bot => bot.Name, StringComparer.OrdinalIgnoreCase)],
					[.. rows.OrderByDescending(row => row.IsCategory).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)],
					access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null,
					access.Settings.AllowAppChannelCreation,
					access.Settings.AllowAppChannelCreation ? capacity.ServerChannels : null,
					access.Settings.AllowAppChannelCreation && access.Settings.AllowAppChannelCategories ? capacity.ServerCategories : null,
					access.Settings.AllowAppChannelCreation && defaultCategory is not null ? capacity.ChildSlots(defaultCategory.Id) : null));
			}
			catch (Exception ex) when (IsDiscordError(ex))
			{
				return Error(503, "Discord channels are temporarily unavailable.");
			}
		});

		routes.MapGet("/members", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, ActivitySystemHealth health, string guildId, string? q, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			var query = q?.Trim().TrimStart('@') ?? "";
			if (query.Length is 0 or > 40 || query.Any(char.IsControl))
				return Results.Json(Array.Empty<GuestChoice>());
			if (designPreview)
			{
				if (!auth.IsDesignModeActive || context.Items[typeof(ActivitySession)] is not ActivitySession
					|| !TryId(guildId, out var previewId) || !configured.Contains(previewId)
					|| await GuildRoleSettings.FindAsync(db, previewId, token) is not { AllowAppChannelCreation: true })
					return Results.NotFound();
				return Results.Json(s_previewGuests.Where(person => person.Username.Contains(query, StringComparison.OrdinalIgnoreCase) || person.Id == query));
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
			if (!TryId(guildId, out var id) || !configured.Contains(id))
				return Results.NotFound();
			var gate = TestingChannelSync.Gate(id);
			if (!await gate.WaitAsync(0, token))
				return Error(409, "Another channel change is in progress. Try again in a moment.");
			var created = new List<string>();
			var updated = 0;
			try
			{
				var access = await AuthorizeAsync(context, db, discord, configured, guildId, token);
				if (access is null)
					return Error(403, "App channel management is not available in this server.");
				if (input.RenameOnly && (input.ChannelId is null || input.Delete || input.Name is null))
					return Error(400, "Choose an app channel and a new name.");
				if (!TryIds(input.RenameOnly ? [] : input.GuestIds ?? [], MaxGuests, out var guests))
					return Error(400, $"Choose at most {MaxGuests} distinct server member IDs.");
				if (!input.Private && guests.Length > 0)
					return Error(400, "A public channel does not need a member allowlist.");
				foreach (var guest in guests)
					if (await access.Guild.TryGetMemberAsync(guest, fetch: true, cancellationToken: token) is not { IsBot: false })
						return Error(400, "Every allowlisted ID must be a person in this server.");

				var channels = await access.Guild.GetChannelsAsync(token);
				var reason = $"{AuditReason} (requested by {access.Member.Id})";
				var people = input.Private ? guests.Append(access.Member.Id).Distinct().ToArray() : [];
				if (input.Delete && input.ChannelId is null)
					return Error(400, "Choose a channel to delete.");
				if (input.ChannelId is not null)
				{
					if (!TryId(input.ChannelId, out var channelId) || channels.FirstOrDefault(x => x.Id == channelId) is not { } target)
						return Results.NotFound();
					if (TrackerAppChannelProtection.IsProtectedTarget(target, channels, access.TrackerId))
						return (target.Type == ChannelType.Category ? IsOwnedCategory(access, target, channels) : CanList(access, target))
							? Error(403, TrackerAppChannelProtection.Message) : Results.NotFound();
					var managed = input.Delete || target.Type == ChannelType.Category ? await ReadManagedAsync(db, guildId, token) : null;
					if (input.Delete ? !CanDelete(access, target, channels, managed!) : !CanEdit(access, target, channels, managed))
						return Results.NotFound();
					if (string.IsNullOrEmpty(input.Revision) || input.Revision != Revision(target, channels))
						return Error(409, "The channel or its permissions changed. Refresh before continuing.");
					if (input.Delete)
						return await DeleteAsync(db, discord, access, target, channels, managed!, reason, token);
					var newName = input.Name?.Trim();
					if (input.RenameOnly && target.Type != ChannelType.Application)
						return Error(400, "Only individual app channels can be renamed.");
					newName = target.Type == ChannelType.Application && newName != target.Name ? newName : null;
					if (newName is not null && !IsValidAppChannelName(newName))
						return Error(400, "Use 2–80 lowercase letters, digits or hyphens for the channel name.");
					if (newName is not null && channels.Any(channel => channel.Id != target.Id && channel.ParentId == target.ParentId
						&& string.Equals(channel.Name, newName, StringComparison.OrdinalIgnoreCase)))
						return Error(409, "That name is already in use at this location.");
					if (input.RenameOnly && newName is null)
						return Results.Json(new { updated = 0 });
					var children = target.Type == ChannelType.Category
						? channels.Where(channel => channel.ParentId == target.Id).ToArray() : [];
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
							await VerifyUpdateAsync(discord, channel, null, reason, token, newName);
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
						await VerifyUpdateAsync(discord, channel, overwrites, reason, token, channel.Id == target.Id ? newName : null);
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
					if (existingCategory is null || !CanAdd(access, existingCategory, channels, managed))
						return Results.NotFound();
					if (input.CategoryRevision != Revision(existingCategory, channels))
						return Error(409, "This category changed. Refresh before adding a channel.");
				}
				var anchor = existingCategory ?? FindCategory(channels, input.Category ? access.Settings.AppChannelBeforeCategoryId : access.Settings.AppChannelCategoryId);
				if (anchor is null)
					return Error(409, "An admin needs to choose a valid placement category in Server Settings.");
				var capacity = MeasureCapacity(channels.Select(channel => (channel.Type, channel.ParentId)));
				var capacityError = CreationCapacityError(capacity, input.Category, apps.Length, anchor.Id, existingCategory is not null);
				if (capacityError is not null)
					return Error(409, capacityError);
				if (channels.Any(channel => string.Equals(channel.Name, name, StringComparison.OrdinalIgnoreCase)
					&& (input.Category ? channel.Type == ChannelType.Category : channel.ParentId == anchor.Id)))
					return Error(409, "That name is already in use at this location.");
				foreach (var appId in apps)
					if (await access.Guild.TryGetMemberAsync(appId, fetch: true, cancellationToken: token) is not { IsBot: true })
						return Error(409, "Every selected bot must still be installed in this server.");

				var parent = anchor;
				if (input.Category)
				{
					parent = await access.Guild.CreateChannelCategoryAsync(name, BuildOverwrites(id, input.Private, people, []), reason, token);
					created.Add(Format(parent.Id));
					try
					{
						await anchor.ModifyAsync(edit =>
						{
							edit.Position = CategoryAnchorPosition;
							edit.AuditLogReason = reason;
						}, cancellationToken: token);
					}
					catch (Exception ex) when (IsDiscordError(ex) || ex is OperationCanceledException)
					{
						logger.LogWarning(ex, "Could not move the Testing anchor {AnchorId} to the end of guild {GuildId} after creating category {CategoryId}.", anchor.Id, id, parent.Id);
						if (await RollBackCategoryAsync(discord, access, parent, reason, logger))
						{
							created.Remove(Format(parent.Id));
							return Error(409, "Discord could not move the placement category to the end. The new category was removed.");
						}
						return Partial(created, updated, "Discord could not move the placement category to the end. The new category may still exist; check Discord before retrying.");
					}
					await RecordAsync(db, access, parent, token);
				}

				foreach (var appId in apps)
				{
					var childName = input.Category ? BotChannelName(access.Apps[appId].Name, appId) : name;
					var channel = await access.Guild.CreateApplicationChannelAsync(childName, appId, parent,
						overwrites: existingCategory is null ? BuildOverwrites(id, input.Private, people, [])
							: existingCategory.PermissionOverwrites.Select(overwrite => new DiscordOverwriteBuilder(overwrite)),
						reason: reason, cancellationToken: token);
					created.Add(Format(channel.Id));
					var read = await discord.GetChannelAsync(channel.Id, fetch: true, cancellationToken: token);
					var expectedPrivate = existingCategory is null ? input.Private : IsPrivate(existingCategory, id);
					IEnumerable<string> expectedGuests = existingCategory is null ? people.Select(Format).Order(StringComparer.Ordinal) : GuestIds(access, existingCategory);
					if (!HasSimpleOverwrites(access, read) || !GuestIds(access, read).SequenceEqual(expectedGuests)
						|| read.Type != ChannelType.Application || read.ApplicationId != appId || read.GuildId != id || read.ParentId != parent.Id
						|| IsPrivate(read, id) != expectedPrivate)
						return Partial(created, updated, "Discord returned different channel details. Check the created channels before retrying.");
					await RecordAsync(db, access, read, token);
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
				logger.LogWarning(ex, "A Testing channel operation did not finish in guild {GuildId}.", id);
				return Partial(created, updated, "Discord could not finish the channel change. Refresh before retrying.");
			}
			finally
			{
				gate.Release();
			}
		});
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
		IReadOnlyList<DiscordChannel> channels, IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, string reason, CancellationToken token)
	{
		var children = target.Type == ChannelType.Category
			? channels.Where(channel => channel.ParentId == target.Id).ToArray() : [];
		List<string> deleted = [];
		try
		{
			foreach (var expected in children.Append(target))
			{
				var current = await discord.GetChannelAsync(expected.Id, fetch: true, cancellationToken: token);
				if (TrackerAppChannelProtection.IsProtected(current, access.TrackerId))
					return DeleteResult(deleted, TrackerAppChannelProtection.Message);
				if (!MatchesDeletionCustody(access.Guild.Id, current, managed, requireActivityManagement: target.Type == ChannelType.Category)
					|| Revision(current, []) != Revision(expected, []))
					return DeleteResult(deleted, "A channel changed during deletion. No further channels were removed.");
				if (current.Type == ChannelType.Category && (await access.Guild.GetChannelsAsync(token)).Any(channel => channel.ParentId == current.Id))
					return DeleteResult(deleted, "The category is no longer empty. The category was kept.");
				await current.DeleteAsync(reason, token);
				deleted.Add(Format(current.Id));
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
				var guild = Format(access.Guild.Id);
				await db.Set<ManagedTestingChannel>().Where(row => row.GuildId == guild && deleted.Contains(row.ChannelId)).ExecuteDeleteAsync(token);
			}
		}
	}

	private static IResult DeleteResult(List<string> deleted, string message)
		=> Results.Json(new { message, deleted = deleted.Count }, statusCode: 409);

	internal static bool MatchesDeletionCustody(ulong guildId, DiscordChannel channel,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, bool requireActivityManagement)
	{
		if (channel.GuildId != guildId)
			return false;
		var hasRecord = managed.TryGetValue(channel.Id, out var saved);
		return channel.Type switch
		{
			ChannelType.Category => hasRecord && saved!.ApplicationId is null,
			ChannelType.Application when channel.ApplicationId is > 0 and { } app
				=> hasRecord ? saved!.ApplicationId == Format(app) : !requireActivityManagement,
			_ => false
		};
	}

	private static bool CanAdd(Access access, DiscordChannel category, IReadOnlyList<DiscordChannel> channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
		=> category.Type == ChannelType.Category && CanDelete(access, category, channels, managed);

	private static bool CanDelete(Access access, DiscordChannel channel, IReadOnlyList<DiscordChannel> channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
	{
		if (TrackerAppChannelProtection.IsProtectedTarget(channel, channels, access.TrackerId) || !MatchesDeletionCustody(access.Guild.Id, channel, managed, requireActivityManagement: false))
			return false;
		if (channel.Type == ChannelType.Application)
			return CanList(access, channel) && HasSimpleOverwrites(access, channel)
				&& (CanEdit(access, channel, channels) || channels.Any(parent => parent.Id == channel.ParentId && IsOwnedCategory(access, parent, channels)));
		if (!access.Settings.AllowAppChannelCategories || !CanSee(access, channel) || !HasSimpleOverwrites(access, channel)
			|| Format(channel.Id) == access.Settings.AppChannelCategoryId || Format(channel.Id) == access.Settings.AppChannelBeforeCategoryId)
			return false;
		var children = channels.Where(child => child.ParentId == channel.Id).ToArray();
		return children.Length is 0
			? managed[channel.Id].CreatorId == Format(access.Member.Id)
			: IsOwnedCategory(access, channel, channels) && children.All(child => MatchesDeletionCustody(access.Guild.Id, child, managed, requireActivityManagement: true));
	}

	private static async Task<Dictionary<ulong, ManagedTestingChannel>> ReadManagedAsync(TrackerDbContext db, string guildId, CancellationToken token)
		=> await db.Set<ManagedTestingChannel>().AsNoTracking().Where(row => row.GuildId == guildId)
			.ToDictionaryAsync(row => ulong.Parse(row.ChannelId, CultureInfo.InvariantCulture), token);

	private static async Task RecordAsync(TrackerDbContext db, Access access, DiscordChannel channel, CancellationToken token)
	{
		db.Add(new ManagedTestingChannel
		{
			GuildId = Format(access.Guild.Id), ChannelId = Format(channel.Id), CreatorId = Format(access.Member.Id),
			ApplicationId = channel.ApplicationId is { } app ? Format(app) : null
		});
		await db.SaveChangesAsync(token);
	}


	private static async Task<IResult> PreviewAsync(HttpContext context, TrackerDbContext db, IReadOnlySet<ulong> configured,
		string guildId, ChannelInput? input, CancellationToken token)
	{
		if (!TryId(guildId, out var id) || !configured.Contains(id)
			|| context.Items[typeof(ActivitySession)] is not ActivitySession session
			|| await GuildRoleSettings.FindAsync(db, id, token) is not { TestBotsEnabled: true } settings)
			return Results.NotFound();
		BotChoice[] apps = [new("900000000000000101", "Preview Bot"), new("900000000000000102", "Preview Helper"),
			new(Format(TrackerAppChannelProtection.PreviewTrackerId), "Preview Tracker")];
		var rows = s_previewChannels.GetOrAdd((session.UserId, guildId), _ => []);
		var canCreate = settings.AllowAppChannelCreation && settings.AppChannelCategoryId is not null;
		lock (rows)
		{
			static bool ProtectedChannel(ChannelRow row) => TryId(row.Id, out var channel) && TrackerAppChannelProtection.IsProtected(channel,
				TryId(row.AppId, out var app) ? app : null, TrackerAppChannelProtection.PreviewTrackerId);
			bool ProtectedTarget(ChannelRow row)
				=> ProtectedChannel(row) || row.IsCategory && rows.Any(child => child.ParentId == row.Id && ProtectedChannel(child));
			var capacity = MeasureCapacity(rows.Select(row => (row.IsCategory ? ChannelType.Category : ChannelType.Application,
				TryId(row.ParentId, out var parentId) ? (ulong?)parentId : null)));
			if (input is null)
				return Results.Json(new ChannelSnapshot(apps, [.. rows.Select(row =>
				{
					var protectedTarget = ProtectedTarget(row);
					return row with
					{
						Protected = protectedTarget,
						Editable = settings.AllowAppChannelCreation && row.Editable && !protectedTarget,
						Deletable = settings.AllowAppChannelCreation && row.Deletable && !protectedTarget,
						CanAddChannel = settings.AllowAppChannelCreation && row.IsCategory && settings.AllowAppChannelCategories && !protectedTarget,
						ChildSlots = settings.AllowAppChannelCreation && row.IsCategory && row.CanAddChannel && !protectedTarget && TryId(row.Id, out var categoryId)
							? capacity.ChildSlots(categoryId, selfService: true) : null,
						Revision = protectedTarget ? null : row.Revision,
						GuestMembers = [.. s_previewGuests.Where(guest => row.GuestIds.Contains(guest.Id))]
					};
				})], settings.AllowAppChannelCreation && settings.AllowAppChannelCategories, canCreate, settings.AllowAppChannelCreation,
					settings.AllowAppChannelCreation ? capacity.ServerChannels : null,
					settings.AllowAppChannelCreation && settings.AllowAppChannelCategories ? capacity.ServerCategories : null,
					canCreate && TryId(settings.AppChannelCategoryId, out var defaultId) ? capacity.ChildSlots(defaultId) : null));
			if (!settings.AllowAppChannelCreation)
				return Error(403, "App channel management is turned off in this server.");
			if (input.RenameOnly && (input.ChannelId is null || input.Delete || input.Name is null))
				return Error(400, "Choose an app channel and a new name.");
			if (!TryIds(input.RenameOnly ? [] : input.GuestIds ?? [], MaxGuests, out var guests))
				return Error(400, "Choose valid Discord user IDs.");
			var guestIds = input.Private ? guests.Select(Format).ToArray() : [];
			if (input.Delete && input.ChannelId is null)
				return Error(400, "Choose a channel to delete.");
			if (input.ChannelId is not null)
			{
				var current = rows.FindIndex(channel => channel.Id == input.ChannelId);
				if (current < 0)
					return Results.NotFound();
				var row = rows[current];
				if (ProtectedTarget(row))
					return Error(403, TrackerAppChannelProtection.Message);
				if ((input.Delete ? !row.Deletable : !row.Editable) || row.IsCategory && !settings.AllowAppChannelCategories)
					return Results.NotFound();
				if (row.Revision != input.Revision)
					return Error(409, "The channel or its permissions changed. Refresh before continuing.");
				if (input.Delete)
				{
					var deleted = rows.RemoveAll(channel => channel.Id == row.Id || row.IsCategory && channel.ParentId == row.Id);
					var parentIndex = rows.FindIndex(channel => channel.Id == row.ParentId);
					if (parentIndex >= 0)
						rows[parentIndex] = rows[parentIndex] with { Revision = Guid.NewGuid().ToString("N") };
					return Results.Json(new { deleted });
				}
				var newName = input.Name?.Trim();
				if (input.RenameOnly && row.IsCategory)
					return Error(400, "Only individual app channels can be renamed.");
				newName = !row.IsCategory && newName != row.Name ? newName : null;
				if (newName is not null && !IsValidAppChannelName(newName))
					return Error(400, "Use 2–80 lowercase letters, digits or hyphens for the channel name.");
				if (newName is not null && rows.Any(channel => channel.Id != row.Id && channel.ParentId == row.ParentId
					&& string.Equals(channel.Name, newName, StringComparison.OrdinalIgnoreCase)))
					return Error(409, "That name is already in use at this location.");
				if (input.RenameOnly)
				{
					if (newName is not null)
						rows[current] = row with { Name = newName, Revision = Guid.NewGuid().ToString("N") };
					return Results.Json(new { updated = newName is null ? 0 : 1 });
				}
				var updated = 0;
				for (var i = 0; i < rows.Count; i++)
				{
					if (i != current && (!row.IsCategory || rows[i].ParentId != row.Id))
						continue;
					rows[i] = rows[i] with { Name = i == current && newName is not null ? newName : rows[i].Name,
						IsPrivate = input.Private, GuestIds = guestIds, Revision = Guid.NewGuid().ToString("N") };
					updated++;
				}
				return Results.Json(new { updated });
			}

			var name = input.Name?.Trim();
			if (name is null || name.Length is < 2 or > 80 || (!input.Category && !ChannelName().IsMatch(name)))
				return Error(400, "Enter a valid name.");
			if (input.Category ? !settings.AllowAppChannelCategories || settings.AppChannelBeforeCategoryId is null : !canCreate && input.TargetCategoryId is null)
				return Error(409, "Choose a placement category in Server Settings.");
			if (!TryIds(input.AppIds ?? [], input.Category ? MaxAppsPerCategory : 1, out var selected) || !input.Category && selected.Length is 0
				|| selected.Any(app => !apps.Any(bot => bot.Id == Format(app))))
				return Error(400, "Choose a preview bot.");
			var parent = settings.AppChannelCategoryId;
			var existingCategoryIndex = -1;
			if (input.TargetCategoryId is not null)
			{
				if (!settings.AllowAppChannelCategories || input.Category || input.Private || guests.Length is not 0)
					return Error(400, "A new channel in an existing category inherits its access.");
				existingCategoryIndex = rows.FindIndex(channel => channel.Id == input.TargetCategoryId && channel.CanAddChannel && !ProtectedTarget(channel));
				if (existingCategoryIndex < 0)
					return Results.NotFound();
				var category = rows[existingCategoryIndex];
				if (input.CategoryRevision != category.Revision)
					return Error(409, "This category changed. Refresh before adding a channel.");
				parent = category.Id;
				guestIds = category.GuestIds;
			}
			var capacityError = CreationCapacityError(capacity, input.Category, selected.Length,
				TryId(parent, out var destinationId) ? destinationId : null, existingCategoryIndex >= 0);
			if (capacityError is not null)
				return Error(409, capacityError);
			if (rows.Any(channel => string.Equals(channel.Name, name, StringComparison.OrdinalIgnoreCase)
				&& (input.Category ? channel.IsCategory : channel.ParentId == parent)))
				return Error(409, "That name is already in use at this location.");
			var isPrivate = existingCategoryIndex >= 0 ? rows[existingCategoryIndex].IsPrivate : input.Private;
			List<string> created = [];
			void AddRow(string rowName, string? appId, bool category)
			{
				var rowId = Interlocked.Increment(ref s_previewId).ToString(CultureInfo.InvariantCulture);
				rows.Add(new(rowId, rowName, appId, category ? null : parent, isPrivate, guestIds, category || !input.Category && existingCategoryIndex < 0, category)
				{
					Revision = Guid.NewGuid().ToString("N"), Deletable = true, CanAddChannel = category
				});
				created.Add(rowId);
			}
			if (input.Category)
			{
				AddRow(name, null, true);
				parent = created[0];
			}
			foreach (var app in selected)
				AddRow(input.Category ? BotChannelName(apps.Single(bot => bot.Id == Format(app)).Name, app) : name, Format(app), false);
			if (existingCategoryIndex >= 0)
				rows[existingCategoryIndex] = rows[existingCategoryIndex] with { Revision = Guid.NewGuid().ToString("N") };
			return Results.Json(new { created });
		}
	}

	private static async Task<Access?> AuthorizeAsync(HttpContext context, TrackerDbContext db, DiscordClient discord,
		IReadOnlySet<ulong> configured, string guildId, CancellationToken token, bool requireManagement = true, bool includeApps = true)
	{
		if (!TryId(guildId, out var id) || !configured.Contains(id)
			|| context.Items[typeof(ActivitySession)] is not ActivitySession session || !session.GuildIds.Contains(id)
			|| discord.CurrentUser is not { } tracker || !discord.Guilds.TryGetValue(id, out var guild) || guild.IsUnavailable)
			return null;
		var settings = await GuildRoleSettings.FindAsync(db, id, token);
		if (settings is not { TestBotsEnabled: true } || requireManagement && !settings.AllowAppChannelCreation)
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
			var eligible = await ListChannelMaintainerBotsAsync(db, Format(session.UserId), guildId, [.. configured.Select(Format)],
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
				apps[botId] = new(Format(botId), bot?.DisplayName ?? Format(botId), bot?.AvatarHash);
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
		var localRetired = await db.Set<TestBotRegistryEntry>().AsNoTracking()
			.Where(row => row.GuildId == targetGuild && row.RetiredAt != null)
			.Select(row => row.BotId).ToArrayAsync(token);
		var retired = localRetired.ToHashSet(StringComparer.Ordinal);
		List<ulong> allowed = [];
		foreach (var candidate in candidates.GroupBy(row => row.BotId, StringComparer.Ordinal))
		{
			if (retired.Contains(candidate.Key) || !TryId(candidate.Key, out var botId))
				continue;
			if (candidate.Any(row => row.GuildId == targetGuild) || await verifyInstall(botId, token))
				allowed.Add(botId);
		}
		return [.. allowed];
	}

	private static bool CanList(Access access, DiscordChannel channel)
		=> channel.GuildId == access.Guild.Id && channel.Type == ChannelType.Application
			&& TrackerAppChannelProtection.AssociatedApplicationId(channel, access.TrackerId) is { } app
			&& access.Apps.ContainsKey(app) && CanSee(access, channel);

	private static bool CanSee(Access access, DiscordChannel channel)
		=> (channel.Flags & ChannelFlags.Obfuscated) == 0
			&& (channel.PermissionsFor(access.Member) & (View | Permissions.Administrator)) != 0;

	private static bool CanEdit(Access access, DiscordChannel channel, IReadOnlyList<DiscordChannel> channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel>? managed = null)
		=> !TrackerAppChannelProtection.IsProtectedTarget(channel, channels, access.TrackerId)
			&& (channel.Type == ChannelType.Category ? IsOwnedCategory(access, channel, channels)
				|| managed is not null && CanDelete(access, channel, channels, managed) && !channels.Any(child => child.ParentId == channel.Id)
				: CanList(access, channel)
					&& channel.ParentId is { } parent && Format(parent) == access.Settings.AppChannelCategoryId
					&& (IsPrivate(channel, access.Guild.Id) || !LocksVisibility(access, channel)));

	private static bool IsOwnedCategory(Access access, DiscordChannel channel, IReadOnlyList<DiscordChannel> channels)
	{
		if (!access.Settings.AllowAppChannelCategories || channel.GuildId != access.Guild.Id || channel.Type != ChannelType.Category
			|| Format(channel.Id) == access.Settings.AppChannelCategoryId || Format(channel.Id) == access.Settings.AppChannelBeforeCategoryId
			|| !CanSee(access, channel) || !HasSimpleOverwrites(access, channel))
			return false;
		var children = channels.Where(child => child.ParentId == channel.Id).ToArray();
		return children.Length > 0 && children.All(child => CanList(access, child) && HasSimpleOverwrites(access, child)
			&& IsPrivate(child, access.Guild.Id) == IsPrivate(channel, access.Guild.Id)
			&& GuestIds(access, child).SequenceEqual(GuestIds(access, channel)));
	}

	private static bool IsStructural(Access access, DiscordChannel channel, DiscordOverwrite overwrite)
		=> overwrite.Type == OverwriteType.Member && IsStructuralMember(access, channel, overwrite.Id);

	private static bool IsStructuralMember(Access access, DiscordChannel channel, ulong id)
		=> id == channel.ApplicationId || id == access.TrackerId;

	private static DiscordOverwriteBuilder[] ReadOverwrites(DiscordChannel channel)
		=> [.. channel.PermissionOverwrites.Select(overwrite => new DiscordOverwriteBuilder(overwrite))];

	private static bool LocksVisibility(Access access, DiscordChannel channel)
		=> TestingChannelAccessOverwrites.LocksVisibility(access.Guild.Id, ReadOverwrites(channel), person => IsStructuralMember(access, channel, person));

	private static bool IsGuestOverwrite(DiscordOverwrite overwrite)
		=> overwrite.Type == OverwriteType.Member && overwrite.Denied == 0
			&& (overwrite.Allowed & View) != 0 && (overwrite.Allowed & ~GuestPermissions) == 0;

	private static IEnumerable<DiscordOverwriteBuilder> StructuralOverwrites(Access access, DiscordChannel channel)
		=> channel.PermissionOverwrites.Where(overwrite => IsStructural(access, channel, overwrite)).Select(overwrite => new DiscordOverwriteBuilder(overwrite));

	private static bool HasSimpleOverwrites(Access access, DiscordChannel channel)
		=> channel.PermissionOverwrites.All(overwrite => IsStructural(access, channel, overwrite)
			|| (overwrite.Type == OverwriteType.Role && overwrite.Id == access.Guild.Id && overwrite.Allowed == 0 && (overwrite.Denied & ~View) == 0)
			|| (overwrite.Type == OverwriteType.Member && overwrite.Denied == 0 && (overwrite.Allowed & View) != 0
				&& (overwrite.Allowed & ~GuestPermissions) == 0));

	private static bool IsPrivate(DiscordChannel channel, ulong guild)
		=> channel.PermissionOverwrites.Any(overwrite => overwrite.Type == OverwriteType.Role && overwrite.Id == guild && (overwrite.Denied & View) != 0);

	private static string[] GuestIds(Access access, DiscordChannel channel)
		=> [.. channel.PermissionOverwrites.Where(overwrite => overwrite.Type == OverwriteType.Member
				&& !IsStructural(access, channel, overwrite) && IsGuestOverwrite(overwrite))
			.Select(overwrite => Format(overwrite.Id)).Order(StringComparer.Ordinal)];

	private static ChannelRow Describe(Access access, DiscordChannel channel, IReadOnlyList<DiscordChannel> channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, ChannelCapacity? capacity = null)
	{
		var editable = access.Settings.AllowAppChannelCreation && CanEdit(access, channel, channels, managed);
		var deletable = access.Settings.AllowAppChannelCreation && CanDelete(access, channel, channels, managed);
		var canAdd = access.Settings.AllowAppChannelCreation && CanAdd(access, channel, channels, managed);
		var guests = editable ? GuestIds(access, channel).Where(id => id != Format(access.Member.Id)).ToArray() : [];
		return new(Format(channel.Id), channel.Name, TrackerAppChannelProtection.AssociatedApplicationId(channel, access.TrackerId) is { } app ? Format(app) : null,
			channel.ParentId is { } parent ? Format(parent) : null, IsPrivate(channel, access.Guild.Id),
			guests,
			editable, channel.Type == ChannelType.Category) { Revision = editable || deletable ? Revision(channel, channels) : null, Deletable = deletable, CanAddChannel = canAdd, ChildSlots = canAdd ? capacity?.ChildSlots(channel.Id, selfService: true) : null,
			Protected = TrackerAppChannelProtection.IsProtectedTarget(channel, channels, access.TrackerId),
			VisibilityLocked = editable && LocksVisibility(access, channel),
			PreservesCustomAccess = editable && !HasSimpleOverwrites(access, channel),
			GuestMembers = [.. guests.Select(id => access.Guild.Members.GetValueOrDefault(ulong.Parse(id, CultureInfo.InvariantCulture)))
				.OfType<DiscordMember>().Where(member => !member.IsBot).Select(ToGuest)]
		};
	}

	internal static async Task<DiscordMember[]> FindGuestMembersAsync(IReadOnlyDictionary<ulong, DiscordMember> members,
		Func<bool> cacheIsReady, ulong requesterId, string query, Func<ulong, Task<DiscordMember?>> fetchMember,
		Func<Task<IReadOnlyList<DiscordMember>>> searchMembers)
	{
		bool Eligible(DiscordMember member) => !member.IsBot && member.Id != requesterId;
		var exactId = TryId(query, out var memberId) && query.Length >= 17;
		if (cacheIsReady())
		{
			DiscordMember[] matches = exactId
				? members.GetValueOrDefault(memberId) is { } member && Eligible(member) ? [member] : []
				: [.. members.Where(pair => Eligible(pair.Value))
					.Select(pair => pair.Value)
					.Where(member => member.Username.StartsWith(query, StringComparison.OrdinalIgnoreCase)
						|| member.DisplayName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
					.OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(member => member.Id).Take(MaxGuests)];
			if (cacheIsReady())
				return matches;
		}
		if (exactId)
			return await fetchMember(memberId) is { } member && Eligible(member) ? [member] : [];
		return [.. (await searchMembers()).Where(Eligible).Take(MaxGuests)];
	}

	private static GuestChoice ToGuest(DiscordMember member)
		=> new(Format(member.Id), member.Username, member.DisplayName, member.AvatarHash);

	private static string Revision(DiscordChannel channel, IReadOnlyList<DiscordChannel> channels)
	{
		var related = channel.Type == ChannelType.Category
			? channels.Where(child => child.ParentId == channel.Id).Append(channel) : [channel];
		var key = string.Join(";", related.OrderBy(child => child.Id)
			.Select(child => $"{child.Id}:{child.ParentId}:{child.ApplicationId}:{child.Type}:{child.Name.Length}:{child.Name}:" + string.Join(",", child.PermissionOverwrites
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
				.Select(id => new DiscordOverwriteBuilder(id).Allow(GuestPermissions)));
		}
		return [.. result];
	}

	private static async Task VerifyUpdateAsync(DiscordClient discord, DiscordChannel channel, DiscordOverwriteBuilder[]? plan, string reason, CancellationToken token, string? name)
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

	private static DiscordChannel? FindCategory(IReadOnlyList<DiscordChannel> channels, string? id)
		=> TryId(id, out var value) ? channels.FirstOrDefault(channel => channel.Id == value && channel.Type == ChannelType.Category) : null;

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
			if (!TryId(value, out var id) || !result.Add(id))
				return false;
		ids = [.. result];
		return true;
	}

	private static bool TryId(string? value, out ulong id)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id is not 0 && value == Format(id);

	private static string Format(ulong id) => GuildRoleSettings.Format(id);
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
		if (capacity.ServerChannels.Remaining < channels + (category ? 1 : 0))
			return "This server does not have enough channel slots left.";
		if (category && capacity.ServerCategories.Remaining is 0)
			return "This server has reached its category limit.";
		if (!category && parentId is { } parent && capacity.ChildSlots(parent, selfService).Remaining is 0)
			return selfService ? "This app category has reached the tracker’s 10-channel limit." : "The default app category has reached Discord’s 50-channel limit.";
		return null;
	}

	private static bool IsDiscordError(Exception ex) => ex is DisCatSharpException or HttpRequestException;

	private static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);
	private static IResult Partial(List<string> created, int updated, string message)
		=> Results.Json(new { message, created, updated }, statusCode: created.Count is 0 && updated is 0 ? 502 : 409);
}
