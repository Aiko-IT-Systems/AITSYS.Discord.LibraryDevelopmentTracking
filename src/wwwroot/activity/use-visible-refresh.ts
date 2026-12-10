import { useEffect, useEffectEvent } from "react";

const refreshIntervalMs = 8_000;

/** Refresh private views without adding registry activity to the shared tracker stream. */
export function useVisibleRefresh(
	enabled: boolean | string,
	refresh: (signal: AbortSignal) => Promise<void>,
	intervalMs = refreshIntervalMs,
) {
	const refreshCurrent = useEffectEvent(refresh);
	useEffect(() => {
		if (!enabled) return;
		const controller = new AbortController();
		let running = false;
		let timer: number | undefined;

		const tick = async () => {
			window.clearTimeout(timer);
			if (
				controller.signal.aborted ||
				running ||
				document.visibilityState !== "visible"
			)
				return;
			running = true;
			try {
				await refreshCurrent(controller.signal);
			} catch {
				// Keep the current view usable during a transient outage; retry on the next tick.
			} finally {
				running = false;
				if (
					!controller.signal.aborted &&
					document.visibilityState === "visible"
				)
					timer = window.setTimeout(() => void tick(), intervalMs);
			}
		};
		const resume = () => {
			if (document.visibilityState === "visible") void tick();
			else window.clearTimeout(timer);
		};

		void tick();
		document.addEventListener("visibilitychange", resume);
		window.addEventListener("focus", resume);
		return () => {
			controller.abort();
			window.clearTimeout(timer);
			document.removeEventListener("visibilitychange", resume);
			window.removeEventListener("focus", resume);
		};
	}, [enabled, intervalMs]);
}
