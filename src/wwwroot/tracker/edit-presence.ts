import type { ViewerIdentity } from "../activity/session";
import { useState, useRef, useEffect } from "react";

export type PresenceEditor = Pick<
	ViewerIdentity,
	"id" | "username" | "displayName" | "avatarHash"
>;

type BusyEditors = Record<string, PresenceEditor>;

type Claim = {
	state: "acquired" | "busy" | "missing" | "unavailable";
	editor?: PresenceEditor | null;
};

type ActivityFetcher = <T>(
	input: RequestInfo | URL,
	init?: RequestInit,
) => Promise<T>;

const empty: BusyEditors = {};

function sameEditors(a: BusyEditors, b: BusyEditors) {
	const entries = Object.entries(a);
	return (
		entries.length === Object.keys(b).length &&
		entries.every(([id, previous]) => {
			const next = b[id];
			return (
				next?.id === previous.id &&
				next.username === previous.username &&
				next.displayName === previous.displayName &&
				next.avatarHash === previous.avatarHash
			);
		})
	);
}

export function useLibraryEditPresence(
	featureId: string | null,
	listen: boolean,
	fetchActivityJson: ActivityFetcher,
	libraryKey?: string,
) {
	const [tab] = useState(() => crypto.randomUUID());
	const [snapshot, setSnapshot] = useState<{
		path: string;
		editors: BusyEditors;
	} | null>(null);
	const path = listen
		? libraryKey
			? `/api/v1/activity/libraries/${encodeURIComponent(libraryKey)}/edit-presence`
			: featureId
				? `/api/v1/activity/trackers/${encodeURIComponent(featureId)}/edit-presence`
				: null
		: null;
	const currentFeature = useRef(featureId);
	currentFeature.current = featureId;
	const watchCleanup = useRef<(() => void) | null>(null);
	const disposed = useRef(false);

	useEffect(() => {
		disposed.current = false;
		return () => {
			disposed.current = true;
			watchCleanup.current?.();
			watchCleanup.current = null;
		};
	}, []);

	useEffect(() => {
		if (!path || typeof EventSource === "undefined") return;
		let stream: EventSource;
		try {
			stream = new EventSource(`${path}?tab=${tab}`);
		} catch {
			return;
		}
		const clear = () =>
			setSnapshot((previous) =>
				previous?.path === path ? null : previous,
			);
		let deadline: number | undefined;
		const resetDeadline = () => {
			window.clearTimeout(deadline);
			deadline = window.setTimeout(clear, 12_000);
		};
		stream.addEventListener("presence", (event) => {
			try {
				const editors = JSON.parse(
					(event as MessageEvent<string>).data,
				) as BusyEditors;
				setSnapshot((previous) =>
					previous?.path === path &&
					sameEditors(previous.editors, editors)
						? previous
						: { path, editors },
				);
				resetDeadline();
			} catch {
				clear();
			}
		});
		stream.onerror = clear;
		return () => {
			window.clearTimeout(deadline);
			stream.close();
			clear();
		};
	}, [path, tab]);

	function release(id: string, leaseId: string) {
		void fetch(
			`/api/v1/activity/implementations/${encodeURIComponent(id)}/edit-presence?tab=${tab}&leaseId=${leaseId}`,
			{
				method: "DELETE",
				keepalive: true,
			},
		).catch(() => {
			/* An abandoned lease expires automatically. */
		});
	}

	async function claim(id: string, leaseId: string, renew: boolean) {
		try {
			return await fetchActivityJson<Claim>(
				`/api/v1/activity/implementations/${encodeURIComponent(id)}/edit-presence`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({ tab, leaseId, renew }),
					signal: AbortSignal.timeout(3_000),
				},
			);
		} catch {
			return { state: "unavailable" } satisfies Claim;
		}
	}

	async function start(id: string, target = featureId, signal?: AbortSignal, onBusy?: () => void) {
		if (!target || signal?.aborted) return false;
		const leaseId = crypto.randomUUID();
		const result = await claim(id, leaseId, false);
		if (disposed.current || (signal ? signal.aborted : currentFeature.current !== target)) {
			if (result.state === "acquired") release(id, leaseId);
			return false;
		}
		if (result.state === "busy" && result.editor) {
			const editor = result.editor;
			onBusy?.();
			if (path) setSnapshot((previous) => ({
				path,
				editors: { ...(previous?.path === path ? previous.editors : empty), [id]: editor },
			}));
			return false;
		}
		watch(id, leaseId);
		return true; // Presence is advisory; failed requests don't block a draft.
	}

	function watch(id: string, leaseId: string) {
		watchCleanup.current?.();
		let closed = false;
		let pageActive = true;
		let pending = false;
		async function heartbeat() {
			if (closed || !pageActive || pending) return;
			pending = true;
			try {
				const renewed = await claim(id, leaseId, true);
				if (!closed && pageActive && renewed.state === "missing") {
					// After a reconnect, pick the lease back up only if nobody else got it.
					const resumed = await claim(id, leaseId, false);
					if ((closed || !pageActive) && resumed.state === "acquired")
						release(id, leaseId);
				} else if (
					(closed || !pageActive) &&
					renewed.state === "acquired"
				) {
					release(id, leaseId);
				}
			} finally {
				pending = false;
			}
		}

		const timer = window.setInterval(() => void heartbeat(), 10_000);
		const onPageShow = () => {
			pageActive = true;
			void heartbeat();
		};
		const onPageHide = () => {
			pageActive = false;
			release(id, leaseId);
		};
		const onVisibility = () => {
			if (!document.hidden) void heartbeat();
		};
		window.addEventListener("online", onPageShow);
		window.addEventListener("pageshow", onPageShow);
		window.addEventListener("pagehide", onPageHide);
		document.addEventListener("visibilitychange", onVisibility);
		watchCleanup.current = () => {
			closed = true;
			window.clearInterval(timer);
			window.removeEventListener("online", onPageShow);
			window.removeEventListener("pageshow", onPageShow);
			window.removeEventListener("pagehide", onPageHide);
			document.removeEventListener("visibilitychange", onVisibility);
			release(id, leaseId);
		};
	}

	function stop() {
		watchCleanup.current?.();
		watchCleanup.current = null;
	}

	return {
		start,
		stop,
		busyEditors:
			path && snapshot?.path === path
				? snapshot.editors
				: empty,
	};
}
