import { useEffect, useMemo, useRef, useState } from "react";
import type { TrackerDetails, TrackerListItem } from "../tracker/model";
import { fetchJson } from "./http";
import type { SessionResponse } from "./session";

const endpoint = "/api/v1/public/trackers";
const statusNames: Record<string, string> = {
	NotStarted: "Not Started",
	InProgress: "In Progress",
	InReview: "In Review",
	ReadyForRelease: "Ready For Release",
	Released: "Released",
};

type PublicOverview = {
	features: { key: string; title: string }[];
	stats: {
		key: string;
		statusCounts: TrackerDetails["statusCounts"];
		languageBreakdown: TrackerDetails["languageBreakdown"];
	}[];
};

type PublicDetail = {
	key: string;
	title: string;
	description_markdown?: string | null;
	description?: string | null;
	references: { kind: "DocumentationPullRequest"; url: string }[];
	media: { id: string; description: string; contentType: string; url: string }[];
	libraries: {
		name: string;
		language: string;
		repositoryUrl?: string | null;
		status: string;
		version?: string | null;
		pullRequest?: { url: string } | null;
		commitUrl?: string | null;
	}[];
};

function fetchPublic<T>(path: string, signal: AbortSignal) {
	return fetchJson<T>(path, { credentials: "omit", cache: "no-store", signal });
}

function launchHintKey(guildId: string) {
	return "tracker:launch-layout:" + guildId;
}

export function isAppChannelLaunch() {
	return new URLSearchParams(window.location.search).get("instance_id") === "example-cl-instance";
}

function verifiedStartupPage() {
	return document.querySelector<HTMLMetaElement>('meta[name="tracker-startup-page"]')?.content;
}

export function prefersManageAppsAtLaunch() {
	const page = verifiedStartupPage();
	if (page === "trackers" || page === "test-bots") return page === "test-bots";
	const guildId = new URLSearchParams(window.location.search).get("guild_id");
	if (!guildId) return false;
	try {
		return sessionStorage.getItem(launchHintKey(guildId)) === "compact";
	} catch {
		return false;
	}
}

export function canStartPublicTracker() {
	const launch = new URLSearchParams(window.location.search);
	if (launch.get("custom_id")) return false;
	// In App Channels only a fresh server hint for the same verified channel
	// can opt into the published view before the full sign-in finishes.
	return isAppChannelLaunch() ? verifiedStartupPage() === "trackers" : !prefersManageAppsAtLaunch();
}

/** A launch ID is only a layout hint. Only an authenticated session can seed it. */
export function rememberTrackerLaunch(session: SessionResponse) {
	const guildId = new URLSearchParams(window.location.search).get("guild_id");
	if (!guildId || guildId !== session.activeGuildId) return;
	try {
		const key = launchHintKey(guildId);
		if (session.hideTrackerTab || session.startingPage === "test-bots")
			sessionStorage.setItem(key, "compact");
		else
			sessionStorage.removeItem(key);
	} catch { /* Storage is optional in embedded clients. */ }
}

export function usePublicTracker(enabled: boolean) {
	const [overview, setOverview] = useState<PublicOverview | null>(null);
	const [overviewFailed, setOverviewFailed] = useState(false);
	const [overviewAttempt, setOverviewAttempt] = useState(0);
	const [selectedKey, setSelectedKey] = useState<string | null>(null);
	const latestKey = useRef<string | null>(null);
	const [detail, setDetail] = useState<PublicDetail | null>(null);
	const [failedKey, setFailedKey] = useState<string | null>(null);
	const [detailAttempt, setDetailAttempt] = useState(0);

	function select(key: string) {
		if (latestKey.current === key) return;
		latestKey.current = key;
		setSelectedKey(key);
		setFailedKey(null);
	}

	useEffect(() => {
		if (!enabled) return;
		const abort = new AbortController();
		void fetchPublic<PublicOverview>(endpoint, abort.signal).then((next) => {
			if (abort.signal.aborted) return;
			if (!Array.isArray(next.features) || !Array.isArray(next.stats)) throw new Error("Invalid public catalogue.");
			setOverview(next);
			if (!latestKey.current && next.features[0]) select(next.features[0].key);
		}).catch(() => {
			if (!abort.signal.aborted) setOverviewFailed(true);
		});
		return () => abort.abort();
	}, [enabled, overviewAttempt]);

	useEffect(() => {
		if (!enabled || !selectedKey) return;
		const abort = new AbortController();
		void fetchPublic<PublicDetail>(
			endpoint + "/" + encodeURIComponent(selectedKey),
			abort.signal,
		).then((next) => {
			if (abort.signal.aborted) return;
			if (next.key !== selectedKey || !Array.isArray(next.references) || !Array.isArray(next.media) || !Array.isArray(next.libraries)) throw new Error("Invalid public feature.");
			setDetail(next);
		}).catch(() => {
			if (!abort.signal.aborted) setFailedKey(selectedKey);
		});
		return () => abort.abort();
	}, [enabled, selectedKey, detailAttempt]);

	const trackers = useMemo<TrackerListItem[]>(() => (overview?.features ?? []).map((feature) => ({
		id: feature.key, key: feature.key, customId: "", name: feature.title, isActive: true,
	})), [overview]);
	const stats = overview?.stats.find((entry) => entry.key === selectedKey);
	const currentTracker = useMemo<TrackerDetails | null>(() => detail && detail.key === selectedKey ? {
		id: detail.key,
		key: detail.key,
		customId: "",
		title: detail.title,
		description: detail.description_markdown ?? detail.description,
		statusCounts: (stats?.statusCounts ?? []).map((entry) => ({
			...entry, name: statusNames[entry.name] ?? entry.name,
		})),
		languageBreakdown: (stats?.languageBreakdown ?? []).map((entry) => ({
			language: entry.language,
			statusCounts: Object.fromEntries(Object.entries(entry.statusCounts)
				.map(([name, count]) => [statusNames[name] ?? name, count])),
		})),
		references: detail.references,
		media: detail.media.map((item, index) => ({...item, isPublic: true, sortOrder: index})),
		libraries: detail.libraries.map((library) => ({
			id: library.name + ":" + library.language,
			name: library.name,
			language: library.language,
			repositoryUrl: library.repositoryUrl,
			version: library.version,
			commitUrl: library.commitUrl,
			implementationUrl: library.pullRequest?.url,
			status: statusNames[library.status] ?? library.status,
			manualTracking: false,
		})),
	} : null, [detail, selectedKey, stats]);
	const detailFailed = selectedKey !== null && failedKey === selectedKey;
	return {
		trackers, selectedKey, latestKey, currentTracker, select,
		loadingList: !overview && !overviewFailed,
		loadingDetail: selectedKey !== null && !currentTracker && !detailFailed,
		failed: overviewFailed || detailFailed,
		retry: () => {
			if (overviewFailed) {
				setOverviewFailed(false);
				setOverviewAttempt((attempt) => attempt + 1);
			} else {
				setFailedKey(null);
				setDetailAttempt((attempt) => attempt + 1);
			}
		},
	};
}
