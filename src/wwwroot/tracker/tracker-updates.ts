const refreshDelayMs = 250;
const disconnectGraceMs = 5_000;
const fallbackIntervalMs = 30_000;
const streamTimeoutMs = 45_000;

export type TrackerUpdateStatus = {
	issue: "disconnected" | "refresh-failed" | null;
	retrying: boolean;
};

export function subscribeToTrackerUpdates(
	refresh: () => Promise<boolean>,
	onStatus: (status: TrackerUpdateStatus) => void,
) {
	let stream: EventSource | null = null;
	let disposed = false;
	let pending = false;
	let refreshing = false;
	let refreshFailed = false;
	let retrying = false;
	let streamHealthy = false;
	let showDisconnect = false;
	let refreshTimer: number | undefined;
	let silenceTimer: number | undefined;
	let disconnectTimer: number | undefined;

	function report() {
		if (!disposed)
			onStatus({
				issue:
					showDisconnect && !streamHealthy
						? "disconnected"
						: refreshFailed
							? "refresh-failed"
							: showDisconnect
								? "disconnected"
								: null,
				retrying,
			});
	}

	function queueRefresh() {
		if (disposed) return;
		pending = true;
		if (refreshing || refreshTimer !== undefined) return;
		refreshTimer = window.setTimeout(async () => {
			refreshTimer = undefined;
			pending = false;
			refreshing = true;
			try {
				refreshFailed = !(await refresh());
			} catch {
				refreshFailed = true;
			} finally {
				refreshing = false;
				if (!pending) retrying = false;
				if (streamHealthy && !refreshFailed && !pending)
					showDisconnect = false;
				report();
				if (pending) queueRefresh();
			}
		}, refreshDelayMs);
	}

	function markDisconnected() {
		streamHealthy = false;
		showDisconnect = true;
		report();
	}

	function connect() {
		window.clearTimeout(silenceTimer);
		silenceTimer = window.setTimeout(markDisconnected, streamTimeoutMs);
		if (typeof EventSource === "undefined") {
			markDisconnected();
			return;
		}

		let connection: EventSource;
		try {
			connection = new EventSource("/api/v1/activity/tracker-events");
		} catch {
			markDisconnected();
			return;
		}
		stream = connection;
		function onMessage(changed: boolean) {
			const wasOffline = !streamHealthy;
			streamHealthy = true;
			window.clearTimeout(disconnectTimer);
			disconnectTimer = undefined;
			window.clearTimeout(silenceTimer);
			silenceTimer = window.setTimeout(markDisconnected, streamTimeoutMs);
			if (changed || wasOffline) queueRefresh();
		}
		connection.addEventListener("ready", () => onMessage(true));
		connection.addEventListener("tracker-changed", () => onMessage(true));
		connection.addEventListener("heartbeat", () => onMessage(false));
		connection.addEventListener("error", () => {
			streamHealthy = false;
			window.clearTimeout(silenceTimer);
			if (!showDisconnect && disconnectTimer === undefined)
				disconnectTimer = window.setTimeout(
					markDisconnected,
					disconnectGraceMs,
				);
		});
	}

	function reconnectIfClosed() {
		if (!stream || stream.readyState === EventSource.CLOSED) connect();
	}

	connect();
	const fallbackTimer = window.setInterval(() => {
		if (
			document.visibilityState !== "visible" ||
			(streamHealthy && !refreshFailed)
		)
			return;
		reconnectIfClosed();
		queueRefresh();
	}, fallbackIntervalMs);

	return {
		retry() {
			if (disposed || retrying) return;
			retrying = true;
			report();
			reconnectIfClosed();
			queueRefresh();
		},
		dispose() {
			disposed = true;
			stream?.close();
			window.clearInterval(fallbackTimer);
			window.clearTimeout(silenceTimer);
			window.clearTimeout(disconnectTimer);
			window.clearTimeout(refreshTimer);
		},
	};
}
