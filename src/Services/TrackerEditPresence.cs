// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using Microsoft.Extensions.Logging;

using StackExchange.Redis;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed class TrackerEditPresence(string connectionString, ILogger<TrackerEditPresence> logger, TimeSpan? lifetime = null) : IAsyncDisposable
{
	private static readonly TimeSpan s_redisBudget = TimeSpan.FromSeconds(1);
	private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromSeconds(35);
	private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() =>
	{
		var options = ConfigurationOptions.Parse(connectionString);
		options.AbortOnConnectFail = false;
		options.BacklogPolicy = BacklogPolicy.FailFast;
		return ConnectionMultiplexer.ConnectAsync(options);
	});

	internal Task<IReadOnlyDictionary<Guid, Editor>> ReadAsync(Guid[] implementationIds, string viewerId, Guid tab, CancellationToken token)
		=> this.UseRedisAsync<IReadOnlyDictionary<Guid, Editor>>(async db =>
		{
			var observer = TabOwner(viewerId, tab);
			var values = await Task.WhenAll(implementationIds.Select(async id => (id, value: await db.StringGetAsync(Key(id)))));
			var busy = new Dictionary<Guid, Editor>();
			foreach (var (id, value) in values)
			{
				if (Parse(value) is { } lease && !lease.Owner.StartsWith(observer, StringComparison.Ordinal))
					busy[id] = lease.Editor;
			}
			return busy;
		}, new Dictionary<Guid, Editor>(), token);

	internal Task<Claim> ClaimAsync(Guid id, Guid tab, Guid leaseId, Editor editor, bool renewOnly, CancellationToken token)
		=> this.UseRedisAsync(async db =>
		{
			// Compare the owner prefix atomically. Heartbeats never replace another tab's lease.
			const string script = """
				local current = redis.call('GET', KEYS[1])
				if current and string.sub(current, 1, string.len(ARGV[1])) == ARGV[1] then
					redis.call('PEXPIRE', KEYS[1], ARGV[3])
					return 'acquired'
				end
				if current then return current end
				if ARGV[4] == '1' then return 'missing' end
				redis.call('PSETEX', KEYS[1], ARGV[3], ARGV[2])
				return 'acquired'
				""";
			var owner = LeaseOwner(editor.Id, tab, leaseId);
			var result = (string?)await db.ScriptEvaluateAsync(script, [Key(id)],
				[owner, owner + JsonSerializer.Serialize(editor), (long)this._lifetime.TotalMilliseconds, renewOnly ? "1" : "0"]);
			return result switch
			{
				"acquired" => new Claim("acquired"),
				"missing" => new Claim("missing"),
				_ => Parse((RedisValue)result) is { } lease ? new Claim("busy", lease.Editor) : new Claim("unavailable")
			};
		}, new Claim("unavailable"), token);

	internal Task<bool> ReleaseAsync(Guid id, string viewerId, Guid tab, Guid leaseId, CancellationToken token)
		=> this.UseRedisAsync(async db =>
		{
			const string script = """
				local current = redis.call('GET', KEYS[1])
				if current and string.sub(current, 1, string.len(ARGV[1])) == ARGV[1] then
					return redis.call('DEL', KEYS[1])
				end
				return 0
				""";
			return (int)await db.ScriptEvaluateAsync(script, [Key(id)], [LeaseOwner(viewerId, tab, leaseId)]) is 1;
		}, false, token);

	private async Task<T> UseRedisAsync<T>(Func<IDatabase, Task<T>> command, T fallback, CancellationToken token)
	{
		try
		{
			var connection = await this._connection.Value.WaitAsync(s_redisBudget, token);
			return await command(connection.GetDatabase()).WaitAsync(s_redisBudget, token);
		}
		catch (Exception ex) when (ex is RedisException or TimeoutException)
		{
			logger.LogDebug(ex, "Tracker edit presence unavailable; continuing without the advisory indicator.");
			return fallback;
		}
	}

	private static string TabOwner(string userId, Guid tab) => $"{userId}:{tab:N}:";
	private static string LeaseOwner(string userId, Guid tab, Guid leaseId) => $"{TabOwner(userId, tab)}{leaseId:N}|";
	private static RedisKey Key(Guid id) => $"tracker:edit-presence:v1:{id:N}";

	private static Lease? Parse(RedisValue value)
	{
		if (value.IsNullOrEmpty) return null;
		var text = value.ToString();
		var separator = text.IndexOf('|');
		if (separator < 0) return null;
		try
		{
			var editor = JsonSerializer.Deserialize<Editor>(text.AsSpan(separator + 1));
			return editor is null ? null : new Lease(text[..(separator + 1)], editor);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (this._connection.IsValueCreated)
		{
			try { await (await this._connection.Value).DisposeAsync(); }
			catch (RedisException) { }
		}
	}

	internal sealed record Editor(string Id, string Username, string? DisplayName, string? AvatarHash);
	internal sealed record Claim(string State, Editor? Editor = null);
	private sealed record Lease(string Owner, Editor Editor);
}
