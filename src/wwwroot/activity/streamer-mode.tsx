import { useSyncExternalStore, type ReactNode } from "react";

const attribute = "data-discord-hide-personal-information";
const listeners = new Set<() => void>();
let observer: MutationObserver | undefined;

function subscribe(listener: () => void) {
	listeners.add(listener);
	if (!observer) {
		observer = new MutationObserver(() => {
			for (const notify of listeners) notify();
		});
		observer.observe(document.documentElement, { attributeFilter: [attribute] });
	}
	return () => {
		listeners.delete(listener);
		if (!listeners.size) {
			observer?.disconnect();
			observer = undefined;
		}
	};
}

export function isStreamerMode() {
	return document.documentElement.getAttribute(attribute) === "true";
}

export function useStreamerMode() {
	return useSyncExternalStore(subscribe, isStreamerMode, () => false);
}

export function StreamerRedaction({ children }: { children: ReactNode }) {
	return useStreamerMode()
		? <span className="streamer-redaction">Hidden in Streamer Mode</span>
		: children;
}
