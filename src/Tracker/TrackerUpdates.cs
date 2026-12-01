// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class TrackerUpdates
{
	private static readonly TimeSpan s_heartbeat = TimeSpan.FromSeconds(20);
	private static readonly TimeSpan s_connectionLifetime = TimeSpan.FromMinutes(5);
	private TaskCompletionSource _nextChange = new(TaskCreationOptions.RunContinuationsAsynchronously);

	internal void Publish() =>
		Interlocked.Exchange(ref this._nextChange, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

	internal async IAsyncEnumerable<SseItem<string>> ReadAsync(Func<bool> isSessionActive, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		var deadline = DateTimeOffset.UtcNow + s_connectionLifetime;
		var pending = Volatile.Read(ref this._nextChange).Task;
		yield return new SseItem<string>("{}", "ready");

		while (DateTimeOffset.UtcNow < deadline && isSessionActive())
		{
			var changed = false;
			try
			{
				await pending.WaitAsync(s_heartbeat, cancellationToken);
				changed = true;
			}
			catch (TimeoutException)
			{
			}

			if (!isSessionActive() || DateTimeOffset.UtcNow >= deadline)
				yield break;

			if (changed)
				pending = Volatile.Read(ref this._nextChange).Task;
			yield return new SseItem<string>("{}", changed ? "tracker-changed" : "heartbeat");
		}
	}
}
