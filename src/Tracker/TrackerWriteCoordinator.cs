// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class TrackerWriteCoordinator : IDisposable
{
	private readonly SemaphoreSlim _gate = new(1, 1);
	private long _revision;

	internal long Revision => Interlocked.Read(ref this._revision);

	internal void RecordWrite() => Interlocked.Increment(ref this._revision);

	internal Task RunExclusiveAsync(Func<Task> action, CancellationToken cancellationToken)
		=> this.RunExclusiveAsync(async () =>
		{
			await action();
			return true;
		}, cancellationToken);

	internal async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
	{
		await this._gate.WaitAsync(cancellationToken);
		try
		{
			return await action();
		}
		finally
		{
			this._gate.Release();
		}
	}

	internal Task<T> CommitAsync<T>(Func<Task<T>> save, CancellationToken cancellationToken)
		=> this.RunExclusiveAsync(async () =>
		{
			var result = await save();
			this.RecordWrite();
			return result;
		}, cancellationToken);

	public void Dispose() => this._gate.Dispose();
}
