const refreshDelayMs = 250;
const fallbackIntervalMs = 30_000;
const streamTimeoutMs = 45_000;

export function subscribeToTrackerUpdates(refresh: () => Promise<boolean>): () => void {
	let stream: EventSource | null = null;
	let disposed = false;
	let pending = false;
	let refreshing = false;
	let refreshFailed = false;
	let refreshTimer: number | null = null;
	let lastMessage = 0;

	function queueRefresh() {
		if (disposed) return;
		pending = true;
		if (refreshing || refreshTimer !== null) return;
		refreshTimer = window.setTimeout(async () => {
			refreshTimer = null;
			pending = false;
			refreshing = true;
			try {
				refreshFailed = !await refresh();
			} catch {
				refreshFailed = true;
			} finally {
				refreshing = false;
				if (pending) queueRefresh();
			}
		}, refreshDelayMs);
	}

	function connect() {
		if (typeof EventSource === "undefined") return;
		let connection: EventSource;
		try {
			connection = new EventSource("/api/v1/activity/tracker-events");
		} catch {
			return;
		}
		const onUpdate = () => {
			lastMessage = Date.now();
			queueRefresh();
		};
		connection.addEventListener("ready", onUpdate);
		connection.addEventListener("tracker-changed", onUpdate);
		connection.addEventListener("heartbeat", () => { lastMessage = Date.now(); });
		stream = connection;
	}

	connect();
	const fallbackTimer = window.setInterval(() => {
		if (document.visibilityState !== "visible" || (!refreshFailed && Date.now() - lastMessage < streamTimeoutMs)) return;
		queueRefresh();
		if (stream && stream.readyState === EventSource.CLOSED) connect();
	}, fallbackIntervalMs);

	return () => {
		disposed = true;
		stream?.close();
		window.clearInterval(fallbackTimer);
		if (refreshTimer !== null) window.clearTimeout(refreshTimer);
	};
}
