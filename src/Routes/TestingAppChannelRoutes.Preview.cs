// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp.Enums;

using Microsoft.AspNetCore.Http;

using static AITSYS.Discord.LibraryDevelopmentTracking.Helpers.TrackerHttpResults;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static partial class TestingAppChannelRoutes
{
	private static readonly ConcurrentDictionary<(ulong User, string Guild), List<ChannelRow>> s_previewChannels = new();
	private static long _previewId = 900000000000001000L;
	private static readonly GuestChoice[] s_previewGuests = [
		new("900000000000000201", "mika", "Mika", null),
		new("900000000000000202", "miso", "Miso", null),
		new("900000000000000203", "nori", "Nori", null)
	];

	private static async Task<IResult> PreviewAsync(HttpContext context, TrackerDbContext db, IReadOnlySet<ulong> configured,
		string guildId, ChannelInput? input, CancellationToken token)
	{
		if (!DiscordSnowflake.TryParseCanonical(guildId, out var id) || !configured.Contains(id)
			|| context.Items[typeof(ActivitySession)] is not ActivitySession session
			|| await GuildRoleSettings.FindAsync(db, id, token) is not { TestBotsEnabled: true } settings)
			return Results.NotFound();
		BotChoice[] apps = [new("900000000000000101", "Preview Bot"), new("900000000000000102", "Preview Helper"),
			new(DiscordSnowflake.Format(TrackerAppChannelProtection.PreviewTrackerId), "Preview Tracker")];
		var rows = s_previewChannels.GetOrAdd((session.UserId, guildId), _ => []);
		var canCreate = settings.AllowAppChannelCreation && settings.AppChannelCategoryId is not null;
		lock (rows)
		{
			static bool ProtectedChannel(ChannelRow row) => DiscordSnowflake.TryParseCanonical(row.Id, out var channel) && TrackerAppChannelProtection.IsProtected(channel,
				DiscordSnowflake.TryParseCanonical(row.AppId, out var app) ? app : null, TrackerAppChannelProtection.PreviewTrackerId);
			bool ProtectedTarget(ChannelRow row)
				=> ProtectedChannel(row) || (row.IsCategory && rows.Any(child => child.ParentId == row.Id && ProtectedChannel(child)));
			string DefaultRevision() => $"{settings.AppChannelCategoryId}:" + string.Join(",", rows.Where(row => row.ParentId == settings.AppChannelCategoryId)
				.OrderBy(row => row.Id, StringComparer.Ordinal).Select(row => $"{row.Id}:{row.Revision}"));
			var capacity = MeasureCapacity(rows.Select(row => (row.IsCategory ? ChannelType.Category : ChannelType.Application,
				DiscordSnowflake.TryParseCanonical(row.ParentId, out var parentId) ? (ulong?)parentId : null)));
			if (input is null)
				return Results.Json(new ChannelSnapshot(apps, [.. rows.Select(row =>
				{
					var protectedTarget = ProtectedTarget(row);
					return row with
					{
						Protected = protectedTarget,
						Editable = settings.AllowAppChannelCreation && row.Editable && !protectedTarget,
						Deletable = settings.AllowAppChannelCreation && row.Deletable && !protectedTarget,
						CanMove = settings.AllowAppChannelCreation && !row.IsCategory && !protectedTarget,
						MoveCategories = !row.IsCategory && settings.AllowAppChannelCategories && !protectedTarget
							? [.. rows.Where(category => category.IsCategory && category.CanAddChannel && !ProtectedTarget(category) && row.ParentId != category.Id)
								.Select(category => new CategoryMoveChoice(category.Id,
									category.IsPrivate != row.IsPrivate || !row.GuestIds.ToHashSet(StringComparer.Ordinal).SetEquals(category.GuestIds),
									!category.IsPrivate || row.IsPrivate, true))]
							: [],
						CanAddChannel = settings.AllowAppChannelCreation && row.IsCategory && settings.AllowAppChannelCategories && !protectedTarget,
						ChildSlots = settings.AllowAppChannelCreation && row.IsCategory && row.CanAddChannel && !protectedTarget && DiscordSnowflake.TryParseCanonical(row.Id, out var categoryId)
							? capacity.ChildSlots(categoryId, selfService: true) : null,
						Revision = protectedTarget ? null : row.Revision,
						GuestMembers = [.. s_previewGuests.Where(guest => row.GuestIds.Contains(guest.Id))]
					};
				})], settings.AllowAppChannelCreation && settings.AllowAppChannelCategories, canCreate, settings.AllowAppChannelCreation,
					settings.AllowAppChannelCreation ? capacity.ServerChannels : null,
					settings.AllowAppChannelCreation && settings.AllowAppChannelCategories ? capacity.ServerCategories : null,
					canCreate && DiscordSnowflake.TryParseCanonical(settings.AppChannelCategoryId, out var defaultId) ? capacity.ChildSlots(defaultId) : null,
					canCreate ? settings.AppChannelCategoryId : null, canCreate ? DefaultRevision() : null));
			if (!settings.AllowAppChannelCreation)
				return Error(403, "App channel management is turned off in this server.");
			if (input.MoveOnly ? !IsMoveRequest(input) : input.UseCategoryAccess)
				return Error(400, "Choose an app channel and a destination category without changing its name or access.");
			if (input.RenameOnly && (input.ChannelId is null || input.Delete || input.Name is null))
				return Error(400, "Choose an app channel and a new name.");
			if (!TryIds(input.RenameOnly ? [] : input.GuestIds ?? [], MaxGuests, out var guests))
				return Error(400, "Choose valid Discord user IDs.");
			var guestIds = input.Private ? guests.Select(DiscordSnowflake.Format).ToArray() : [];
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
				if (input.MoveOnly)
				{
					if (row.IsCategory || !DiscordSnowflake.TryParseCanonical(input.TargetCategoryId, out var destination))
						return Results.NotFound();
					var isDefault = input.TargetCategoryId == settings.AppChannelCategoryId;
					var category = isDefault ? null : rows.FirstOrDefault(candidate => candidate.Id == input.TargetCategoryId
						&& candidate.IsCategory && candidate.CanAddChannel && !ProtectedTarget(candidate));
					if (!isDefault && (category is null || !settings.AllowAppChannelCategories))
						return Results.NotFound();
					if (row.Revision != input.Revision || (isDefault ? DefaultRevision() : category!.Revision) != input.CategoryRevision)
						return Error(409, "The channel or destination changed. Refresh before moving it.");
					if (row.ParentId == input.TargetCategoryId)
						return Error(400, "The app channel is already in this category.");
					if (input.UseCategoryAccess && isDefault)
						return Error(403, "You cannot replace this channel’s access with the default category’s access.");
					if (!input.UseCategoryAccess && category is { IsPrivate: true } && !row.IsPrivate)
						return Error(409, "A public channel cannot keep public access inside a private category. Use category access or make the channel private first.");
					if (capacity.ChildSlots(destination, selfService: !isDefault).Remaining is 0)
						return Error(409, "The destination category is full.");
					if (rows.Any(channel => channel.ParentId == input.TargetCategoryId && string.Equals(channel.Name, row.Name, StringComparison.OrdinalIgnoreCase)))
						return Error(409, "That name is already in use at this location.");
					rows[current] = row with
					{
						ParentId = input.TargetCategoryId,
						Editable = isDefault,
						IsPrivate = input.UseCategoryAccess ? category!.IsPrivate : row.IsPrivate,
						GuestIds = input.UseCategoryAccess ? category!.GuestIds : row.GuestIds,
						Revision = Guid.NewGuid().ToString("N")
					};
					for (var i = 0; i < rows.Count; i++)
						if (rows[i].IsCategory && (rows[i].Id == row.ParentId || rows[i].Id == input.TargetCategoryId))
							rows[i] = rows[i] with { Revision = Guid.NewGuid().ToString("N") };
					return Results.Json(new { updated = 1 });
				}
				if ((input.Delete ? !row.Deletable : !row.Editable) || (row.IsCategory && !settings.AllowAppChannelCategories))
					return Results.NotFound();
				if (row.Revision != input.Revision)
					return Error(409, "The channel or its permissions changed. Refresh before continuing.");
				if (input.Delete)
				{
					var deleted = rows.RemoveAll(channel => channel.Id == row.Id || (row.IsCategory && channel.ParentId == row.Id));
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
					rows[i] = rows[i] with
					{
						Name = i == current && newName is not null ? newName : rows[i].Name,
						IsPrivate = input.Private,
						GuestIds = guestIds,
						Revision = Guid.NewGuid().ToString("N")
					};
					updated++;
				}
				return Results.Json(new { updated });
			}

			var name = input.Name?.Trim();
			if (name is null || name.Length is < 2 or > 80 || (!input.Category && !ChannelName().IsMatch(name)))
				return Error(400, "Enter a valid name.");
			if (input.Category ? !settings.AllowAppChannelCategories || !canCreate || settings.AppChannelBeforeCategoryId is null
				|| settings.AppChannelBeforeCategoryId == settings.AppChannelCategoryId : !canCreate && input.TargetCategoryId is null)
				return Error(409, "Choose a placement category in Server Settings.");
			if (!TryIds(input.AppIds ?? [], input.Category ? MaxAppsPerCategory : 1, out var selected) || (!input.Category && selected.Length is 0)
				|| selected.Any(app => !apps.Any(bot => bot.Id == DiscordSnowflake.Format(app))))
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
				DiscordSnowflake.TryParseCanonical(parent, out var destinationId) ? destinationId : null, existingCategoryIndex >= 0);
			if (capacityError is not null)
				return Error(409, capacityError);
			if (rows.Any(channel => string.Equals(channel.Name, name, StringComparison.OrdinalIgnoreCase)
				&& (input.Category ? channel.IsCategory : channel.ParentId == parent)))
				return Error(409, "That name is already in use at this location.");
			var isPrivate = existingCategoryIndex >= 0 ? rows[existingCategoryIndex].IsPrivate : input.Private;
			List<string> created = [];
			void AddRow(string rowName, string? appId, bool category)
			{
				var rowId = Interlocked.Increment(ref _previewId).ToString(CultureInfo.InvariantCulture);
				rows.Add(new(rowId, rowName, appId, category ? null : parent, isPrivate, guestIds, category || (!input.Category && existingCategoryIndex < 0), category)
				{
					Revision = Guid.NewGuid().ToString("N"),
					Deletable = true,
					CanAddChannel = category
				});
				created.Add(rowId);
			}
			if (input.Category)
			{
				AddRow(name, null, true);
				parent = created[0];
			}
			foreach (var app in selected)
				AddRow(input.Category ? BotChannelName(apps.Single(bot => bot.Id == DiscordSnowflake.Format(app)).Name, app) : name, DiscordSnowflake.Format(app), false);
			if (existingCategoryIndex >= 0)
				rows[existingCategoryIndex] = rows[existingCategoryIndex] with { Revision = Guid.NewGuid().ToString("N") };
			return Results.Json(new { created });
		}
	}
}
