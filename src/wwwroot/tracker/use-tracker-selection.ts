import { isStreamerMode } from "../activity/streamer-mode";
import { useRef, useState, type RefObject } from "react";
import { setActivityPresence } from "../activity/discord-actions";
import { HttpError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { getAuthConfig } from "../activity/session";
import type { TrackerDetails, TrackerListItem } from "./model";

export function useTrackerSelection({
	fetchActivityJson,
	localPendingPreviewRef,
	clearError,
	showError,
}: {
	fetchActivityJson: ActivityJsonFetcher;
	localPendingPreviewRef: RefObject<boolean>;
	clearError: () => void;
	showError: (cause: unknown, title?: string) => void;
}) {
	const [trackers, setTrackers] = useState<TrackerListItem[]>([]);
	const [pendingWorkByFeature, setPendingWorkByFeature] = useState<
		Record<string, string[]>
	>({});
	const [trackerDetailsById, setTrackerDetailsById] = useState<
		Record<string, TrackerDetails>
	>({});
	const [selectedId, setSelectedId] = useState<string | null>(null);
	const selectedIdRef = useRef<string | null>(null);
	const [currentTracker, setCurrentTracker] = useState<TrackerDetails | null>(
		null,
	);
	const [loadingTrackers, setLoadingTrackers] = useState(false);
	const [loadingDetails, setLoadingDetails] = useState(false);
	const [refreshing, setRefreshing] = useState(false);
	const requestId = useRef(0);
	const trackerListRequestId = useRef(0);
	const foregroundTrackerListRequestId = useRef<number | null>(null);

	async function fetchFeatureDetails(
		id: string,
		refresh = false,
		signal?: AbortSignal,
	): Promise<TrackerDetails> {
		const suffix = refresh ? "?refresh=true" : "";
		const result = await fetchActivityJson<
			TrackerDetails & {
				documentationUrl?: string | null;
				updatedAt?: string | null;
			}
		>(`/api/v1/activity/trackers/${encodeURIComponent(id)}${suffix}`, { signal });
		return {
			...result,
			lastEditedAt: result.updatedAt ?? null,
		};
	}

	async function selectTracker(
		id: string,
		refresh = false,
		availableTrackers = trackers,
		keepVisible = false,
	) {
		const listItem = availableTrackers.find((tracker) => tracker.id === id);
		if (!listItem || (isStreamerMode() && listItem.isPublic !== true)) return true;
		selectedIdRef.current = id;
		setSelectedId(id);
		if (!keepVisible) {
			setCurrentTracker(null);
			setLoadingDetails(true);
			clearError();
		}
		const thisRequest = ++requestId.current;
		try {
			const cached = trackerDetailsById[id];
			const tracker =
				refresh ||
				!cached ||
				(cached.isActive !== false) !== listItem.isActive
					? await fetchFeatureDetails(id, refresh)
					: cached;
			if (thisRequest === requestId.current) {
				setTrackerDetailsById((existing) => ({
					...existing,
					[id]: tracker,
				}));
				setCurrentTracker(tracker);
				if (keepVisible || tracker.isActive === false || (isStreamerMode() && listItem.isPublic !== true)) return true;
				const config = await getAuthConfig();
				if (!config.localDevActive && config.activityRequired)
					await setActivityPresence({
						activity: {
							type: 0,
							name: "Discord Library Development Tracking",
							applicationId: "1413632025025314991",
							state: `Viewing library statistics for ${tracker.title}`,
							details: "Viewing tracked libraries",
							assets: {
								large_image: "cap",
								large_text: "CAP",
								small_image: "discord",
								small_text: "Discord",
							},
							emoji: { name: "CAPV2", id: "1342549467731333172" },
						},
					});
			}
			return true;
		} catch (cause) {
			if (thisRequest === requestId.current) {
				if (
					keepVisible &&
					cause instanceof HttpError &&
					cause.status === 404
				)
					setCurrentTracker(null);
				if (!keepVisible)
					showError(cause, "Couldn't load this tracker's details");
			}
			return false;
		} finally {
			if (thisRequest === requestId.current) setLoadingDetails(false);
		}
	}

	async function loadTrackers(
		preserve = false,
		targetCustomId?: string | null,
		background = preserve,
		publicKey?: () => string | null,
	) {
		if (background && foregroundTrackerListRequestId.current !== null)
			return false;
		const listRequest = ++trackerListRequestId.current;
		if (!background) {
			foregroundTrackerListRequestId.current = listRequest;
			setRefreshing(true);
			setLoadingTrackers(true);
			clearError();
		}
		try {
			const pendingWorkRequest = fetchActivityJson<
				Record<string, string[]>
			>("/api/v1/activity/pending-work").catch(() => null);
			const features = await fetchActivityJson<
				Array<{
					id: string;
					key: string;
					customId: string;
					title: string;
					isActive?: boolean;
					isPublic?: boolean;
				}>
			>("/api/v1/activity/trackers");
			if (listRequest !== trackerListRequestId.current) return true;
			const loaded: TrackerListItem[] = features.map((feature) => ({
				id: feature.id,
				key: feature.key,
				name: feature.title,
				customId: feature.customId,
				isActive: feature.isActive !== false,
				isPublic: feature.isPublic === true,
			}));
			setTrackers(loaded);
			setTrackerDetailsById({});
			const selectable = isStreamerMode() ? loaded.filter((tracker) => tracker.isPublic) : loaded;
			const firstActive = selectable.find((tracker) => tracker.isActive);
			// Pending-work badges can arrive after the initial tracker is visible.
			void pendingWorkRequest.then((pendingWork) => {
				if (listRequest !== trackerListRequestId.current) return;
				if (localPendingPreviewRef.current && firstActive) {
					const firstFeatureId = firstActive.id;
					setPendingWorkByFeature({
						...(pendingWork ?? {}),
						[firstFeatureId]: [
							...new Set([
								...(pendingWork?.[firstFeatureId] ?? []),
								"DisCatSharp",
								"Concord",
							]),
						],
					});
				} else if (pendingWork !== null) {
					setPendingWorkByFeature(pendingWork);
				}
			});
			const linked = targetCustomId
				? selectable.find((tracker) => tracker.customId === targetCustomId)
				: undefined;
			const previewKey = publicKey?.();
			const preview = previewKey
				? selectable.find((tracker) => tracker.key === previewKey && tracker.isActive)
				: undefined;
			const previousId = selectedIdRef.current;
			const nextId =
				linked?.id ?? preview?.id ??
				(preserve && selectable.some((tracker) => tracker.id === previousId)
					? previousId
					: (selectable[0]?.id ?? null));
			if (nextId)
				return await selectTracker(
					nextId,
					true,
					loaded,
					preserve && nextId === previousId,
				);

			++requestId.current;
			selectedIdRef.current = null;
			setSelectedId(null);
			setCurrentTracker(null);
			setLoadingDetails(false);
			return true;
		} catch (cause) {
			if (listRequest === trackerListRequestId.current && !background)
				showError(cause, "Couldn't load the tracked trackers");
			return false;
		} finally {
			if (foregroundTrackerListRequestId.current === listRequest)
				foregroundTrackerListRequestId.current = null;
			if (listRequest === trackerListRequestId.current) {
				setRefreshing(false);
				setLoadingTrackers(false);
			}
		}
	}

	return {
		trackers,
		pendingWorkByFeature,
		selectedId,
		currentTracker,
		loadingTrackers,
		loadingDetails,
		refreshing,
		loadTrackers,
		selectTracker,
		fetchFeatureDetails,
	};
}
