// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

// Index a single Discord read. Mutation handlers still take fresh snapshots/checks where needed.
internal sealed class GuildChannelInventory
{
	private readonly Dictionary<ulong, DiscordChannel> _byId = [];
	private readonly Dictionary<ulong, List<DiscordChannel>> _byParent = [];

	internal GuildChannelInventory(IReadOnlyList<DiscordChannel> channels)
	{
		this.All = channels;
		foreach (var channel in channels)
		{
			this._byId.TryAdd(channel.Id, channel);
			if (channel.ParentId is not { } parent)
				continue;
			if (!this._byParent.TryGetValue(parent, out var children))
				this._byParent[parent] = children = [];
			children.Add(channel);
		}
	}

	internal IReadOnlyList<DiscordChannel> All { get; }

	internal DiscordChannel? FindById(ulong id) => this._byId.GetValueOrDefault(id);

	internal IReadOnlyList<DiscordChannel> GetChildren(ulong parentId)
		=> this._byParent.TryGetValue(parentId, out var children) ? children : [];
}
