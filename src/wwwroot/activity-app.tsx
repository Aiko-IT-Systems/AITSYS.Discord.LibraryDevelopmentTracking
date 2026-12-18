import { useStreamerMode } from "./activity/streamer-mode";
import { useActivitySession } from "./activity/use-activity-session";
import { useLibraryAudit } from "./tracker/use-library-audit";
import { useTrackerSelection } from "./tracker/use-tracker-selection";
import { useTrackerSharing } from "./tracker/use-tracker-sharing";
import {
	TestingSelfServicePanel,
	testingSelfServiceEndpoint,
	type TestingSelfServiceSnapshot,
} from "./activity/testing-self-service";
import { useVisibleRefresh } from "./activity/use-visible-refresh";
import { Button, RefreshIcon } from "@discord/mana";
import { ActivityNavigation } from "./activity/activity-navigation";
import { ActivitySignInStatus } from "./activity/activity-sign-in-status";
import { ActivityStartupSkeleton } from "./activity/activity-startup-skeleton";
import {
	canStartPublicTracker,
	startupGuildId,
	startupPage,
	usePublicTracker,
} from "./activity/use-public-tracker";
import { ActivitySectionStatus } from "./activity/activity-heading";
import { DocsPreview } from "./activity/docs-preview";
import { gremlinCommitSha } from "./tracker/gremlin-commit";
import {
	ActivityAuthCard,
	ActivityFeedbackDialog,
} from "./activity/session-feedback";
import { AdminWorkspace } from "./admin/admin-workspace";
import { ShareChartModal } from "./tracker/share-chart-modal";
import { LibraryFeatureListings, type LibraryListing } from "./tracker/library-feature-listings";
import { TrackerDashboard } from "./tracker/tracker-dashboard";
import {
	Chart,
	ArcElement,
	BarController,
	BarElement,
	CategoryScale,
	DoughnutController,
	Legend,
	LinearScale,
	Tooltip as ChartTooltip,
} from "chart.js";
import { useState, useRef, useEffect, useEffectEvent } from "react";
import {
	ActivityNotVisibleError,
	ActivityReloadRequiredError,
	ensureActivitySession,
	getIncomingCustomId,
	getSession,
} from "./activity/session";
import type { Library } from "./tracker/model";
import { describeActivityError, fetchJson } from "./activity/http";
import { setActivityPresence } from "./activity/discord-actions";
import { useFeatureAdmin } from "./admin/use-feature-admin";
import {
	subscribeToTrackerUpdates,
	type TrackerUpdateStatus,
} from "./tracker/tracker-updates";
import { isOwnLibrary } from "./tracker/library-display";
import { useLibraryEditPresence } from "./tracker/edit-presence";
import { useLibraryEditor } from "./tracker/use-library-editor";
import { useEditPresenceDemo } from "./tracker/edit-presence-demo";
import { statuses } from "./tracker/status-chart";
import { AuditLogModal } from "./tracker/audit-log-modal";
import { LibraryEditorModal } from "./tracker/library-editor-modal";

declare const __LOCAL_DOCS_PREVIEW__: boolean;

Chart.register(
	ArcElement,
	BarController,
	BarElement,
	CategoryScale,
	DoughnutController,
	Legend,
	LinearScale,
	ChartTooltip,
);

export function App() {
	const {
		session,
		setSession,
		authMessage,
		authProgress,
		authDetail,
		authFailed,
		setAuth,
		fetchActivityJson,
		recoveryError,
		dismissRecoveryError,
	} = useActivitySession();
	const [authAttempt, setAuthAttempt] = useState(0);
	const [showAuthRetry, setShowAuthRetry] = useState(false);
	const [authNeedsReload, setAuthNeedsReload] = useState(false);
	const [publicFirst, setPublicFirst] = useState(canStartPublicTracker);
	const [layoutHint] = useState(startupPage);
	const [launchGuild] = useState(startupGuildId);
	const preferredGuildId = session?.activeGuildId ?? launchGuild;
	const [manageAppsStarting, setManageAppsStarting] = useState(
		() => layoutHint === "test-bots" && !new URLSearchParams(window.location.search).get("custom_id"),
	);
	const showManageAppsSkeleton = !session && manageAppsStarting;
	const showDocsSkeleton = !session && layoutHint === "docs";
	const showCornerSignIn = publicFirst || manageAppsStarting || layoutHint === "docs" || layoutHint === "pending";
	const publicTracker = usePublicTracker(publicFirst);
	function retrySignIn() {
		setShowAuthRetry(false);
		setAuthNeedsReload(false);
		setAuthAttempt((attempt) => attempt + 1);
	}
	const [localPendingPreview, setLocalPendingPreview] = useState(false);
	const [designPresencePreview, setDesignPresencePreview] = useState(false);
	const localPendingPreviewRef = useRef(false);
	const [liveUpdatesReady, setLiveUpdatesReady] = useState(false);
	const [trackerUpdateStatus, setTrackerUpdateStatus] =
		useState<TrackerUpdateStatus>({ issue: null, retrying: false });
	const trackerUpdatesRef = useRef<ReturnType<
		typeof subscribeToTrackerUpdates
	> | null>(null);
	const [inboxOpen, setInboxOpen] = useState(false);
	const [openRequestsVersion, setOpenRequestsVersion] = useState(0);
	const [staffPending, setStaffPending] = useState(0);
	const staffRefresh = useRef(0);
	const [error, setError] = useState<{
		title: string;
		message: string;
	} | null>(null);
	const [view, setView] = useState<
		"trackers" | "libraries" | "test-bots" | "admin" | "docs" | "docs-changes"
	>("trackers");
	const mainContentRef = useRef<HTMLElement>(null);
	const activityShellRef = useRef<HTMLDivElement>(null);
	const canManageTrackers =
		session?.localDev === true || session?.canManageTrackers === true;
	const sessionUserId = session?.user.id;
	const [testingSnapshot, setTestingSnapshot] =
		useState<TestingSelfServiceSnapshot | null>(null);
	const [testingLoadFailed, setTestingLoadFailed] = useState(false);
	const testBotRefresh = useRef(0);
	const testingViewer = useRef<string | undefined>(undefined);
	async function refreshTesting(signal?: AbortSignal) {
		const refresh = ++testBotRefresh.current;
		const next = await fetchActivityJson<TestingSelfServiceSnapshot>(
			testingSelfServiceEndpoint,
			{ signal },
		);
		if (!signal?.aborted && refresh === testBotRefresh.current) {
			setTestingSnapshot(next);
			setTestingLoadFailed(false);
		}
	}
	useEffect(() => {
		if (testingViewer.current === sessionUserId) return;
		testingViewer.current = sessionUserId;
		++testBotRefresh.current;
		setTestingSnapshot(null);
		setTestingLoadFailed(false);
	}, [sessionUserId]);
	async function persistInboxReads(ids: string[]) {
		const viewerId = sessionUserId;
		if (!viewerId) return;
		await fetchActivityJson<void>(`${testingSelfServiceEndpoint}/request-updates/read`, {
			method: "PUT",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ ids }),
		});
		if (testingViewer.current !== viewerId) return;
		// A poll started before the write must not bring these rows back.
		++testBotRefresh.current;
		const readIds = new Set(ids);
		const readAt = new Date().toISOString();
		setTestingSnapshot((snapshot) =>
			snapshot && {
				...snapshot,
				requests: snapshot.requests.map((request) =>
					request.decision && readIds.has(request.id)
						? { ...request, updateReadAt: request.updateReadAt ?? readAt }
						: request,
				),
			},
		);
		void refreshTesting().catch(() => { /* The next poll can retry. */ });
	}
	const canUseTesting = canManageTrackers || !!testingSnapshot?.guilds.length;
	const canViewAdmin = canManageTrackers || session?.canViewAdmin === true;
	const canViewTracker = session?.hideTrackerTab !== true;
	type DocsAccess = { read: boolean; manage: boolean; bundles?: boolean; collectionId?: string | null };
	const docsRequested = view === "docs" || view === "docs-changes";
	const docsScope = sessionUserId ? sessionUserId + ":" + (session?.activeGuildId ?? "") : "";
	const [docsAccessState, setDocsAccess] = useState<{ scope: string; access: DocsAccess } | null>(null);
	const [docsSettingsRevision, setDocsSettingsRevision] = useState(0);
	const docsAccess = docsAccessState?.scope === docsScope ? docsAccessState.access : null;
	useEffect(() => {
		if (!docsScope) {
			setDocsAccess(null);
			return;
		}
		const abort = new AbortController();
		void fetchActivityJson<DocsAccess>(
			"/api/v1/activity/docs/availability",
			{ signal: abort.signal },
		)
			.then((access) => {
				if (!abort.signal.aborted) setDocsAccess({ scope: docsScope, access });
			})
			.catch(() => {
				if (!abort.signal.aborted) setDocsAccess({ scope: docsScope, access: { read: false, manage: false } });
			});
		return () => abort.abort();
	}, [docsScope, docsSettingsRevision, docsRequested]);
	const localDocs =
		typeof __LOCAL_DOCS_PREVIEW__ !== "undefined" &&
		__LOCAL_DOCS_PREVIEW__ &&
		designPresencePreview &&
		canManageTrackers;
	const canPreviewDocs = localDocs || docsAccess?.read === true;
	const waitingForDocs = docsRequested && !!session && !docsAccess && !localDocs;
	const fallbackView = canViewTracker
		? "trackers"
		: canUseTesting
			? "test-bots"
			: canPreviewDocs
				? "docs"
				: canViewAdmin
					? "admin"
					: null;
	const activeView = waitingForDocs ? null :
		((view === "trackers" || view === "libraries") && !canViewTracker) ||
		(view === "test-bots" && !canUseTesting) ||
		(view === "admin" && !canViewAdmin) ||
		((view === "docs" || view === "docs-changes") && !canPreviewDocs)
			? fallbackView
			: view;
	const adminView = activeView === "admin";
	const testingView = activeView === "test-bots";
	const trackerView = activeView === "trackers";
	const showPublicTracker = publicFirst && trackerView && canViewTracker;
	const showActivityShell = !!session || showPublicTracker;
	const showSignedInNavigation = !!session && !showPublicTracker;
	const librariesView = activeView === "libraries";
	const libraryScope = (sessionUserId ?? "") + ":" + (session?.activeGuildId ?? "");
	const [librarySelection, setLibrarySelection] = useState<{ scope: string; key: string } | null>(null);
	const selectedLibraryKey = librarySelection?.scope === libraryScope ? librarySelection.key : "";
	const libraryRequest = useRef<AbortController | null>(null);
	const [loadingLibraryAction, setLoadingLibraryAction] = useState<string | null>(null);
	useEffect(() => {
		return () => libraryRequest.current?.abort();
	}, [librariesView, libraryScope, selectedLibraryKey]);
	const [libraryListingsRevision, setLibraryListingsRevision] = useState(0);
	const docsView = activeView === "docs" || activeView === "docs-changes" ? activeView : null;
	useVisibleRefresh(
		sessionUserId ?? false,
		async (signal) => {
			try {
				await refreshTesting(signal);
			} catch {
				if (!signal.aborted) setTestingLoadFailed(true);
			}
		},
		testingView || inboxOpen ? 8_000 : 30_000,
	);
	async function refreshStaffPending(signal?: AbortSignal) {
		const refresh = ++staffRefresh.current;
		const next = await fetchActivityJson<{ count: number }>(
			"/api/v1/admin/bot-registration-requests/pending-count",
			{ signal },
		);
		if (
			!signal?.aborted &&
			refresh === staffRefresh.current &&
			Number.isSafeInteger(next.count) &&
			next.count >= 0
		)
			setStaffPending(next.count);
	}
	useEffect(() => {
		++staffRefresh.current;
		setStaffPending(0);
	}, [sessionUserId, canManageTrackers]);
	useVisibleRefresh(
		canManageTrackers,
		refreshStaffPending,
		inboxOpen ? 8_000 : 30_000,
	);
	const showError = (cause: unknown, title = "Something went wrong") => {
		if (cause instanceof ActivityReloadRequiredError) return;
		const message = describeActivityError(cause);
		setError({
			title,
			message: /^5\d\d(?:\s|$)/.test(message)
				? "The server could not complete that request. Check the Activity host log for the underlying error."
				: message,
		});
	};
	const clearError = () => setError(null);
	const {
		trackers,
		pendingWorkByFeature,
		selectedId,
		currentTracker,
		loadingTrackers,
		loadingDetails,
		loadTrackers,
		selectTracker,
		fetchFeatureDetails,
	} = useTrackerSelection({
		fetchActivityJson,
		localPendingPreviewRef,
		clearError,
		showError,
	});
	const streamerMode = useStreamerMode();
	const visibleTrackers = streamerMode ? trackers.filter((tracker) => tracker.isPublic) : trackers;
	const visibleTracker = !streamerMode || visibleTrackers.some((tracker) => tracker.id === currentTracker?.id)
		? currentTracker
		: null;
	const visibleSelectedId = streamerMode && !visibleTrackers.some((tracker) => tracker.id === selectedId)
		? null
		: selectedId;
	const firstStreamerTracker = streamerMode && !visibleSelectedId
		? (visibleTrackers.find((tracker) => tracker.isActive) ?? visibleTrackers[0])?.id
		: undefined;
	const selectStreamerTracker = useEffectEvent((id: string) => { void selectTracker(id); });
	useEffect(() => {
		if (trackerView && !showPublicTracker && firstStreamerTracker)
			selectStreamerTracker(firstStreamerTracker);
	}, [trackerView, showPublicTracker, firstStreamerTracker]);
	const trackerDisabled = visibleTracker?.isActive === false;
	const handoffKey = useRef<string | null>(null);
	const finishPublicHandoff = useEffectEvent(() => {
		if (!liveUpdatesReady || !session || !showPublicTracker || loadingDetails) return;
		const key = publicTracker.latestKey.current;
		if (!key || currentTracker?.key === key) {
			setPublicFirst(false);
			return;
		}
		const target = trackers.find((tracker) => tracker.key === key && tracker.isActive);
		if (!target || handoffKey.current === key) {
			setPublicFirst(false);
			return;
		}
		handoffKey.current = key;
		void selectTracker(target.id);
	});
	useEffect(() => {
		finishPublicHandoff();
	}, [liveUpdatesReady, session, showPublicTracker, loadingDetails, currentTracker, publicTracker.selectedKey]);
	const docsCatalogKey =
		docsView && docsAccess?.read === true
			? docsScope + ":" + (docsAccess.collectionId ?? trackers
					.map(({ id, isActive }) => id + ":" + isActive)
					.sort()
					.join(","))
			: undefined;
	const {
		shareBusy,
		shareChartBusy,
		shareChartDialogKind,
		setShareChartDialogKind,
		shareChartContent,
		setShareChartContent,
		languageChart,
		openShareChartDialog,
		shareCurrentActivity,
		shareChart,
	} = useTrackerSharing({ currentTracker, fetchActivityJson, showError });
	useEffect(() => {
		if (streamerMode && !visibleTracker) setShareChartDialogKind(null);
	}, [streamerMode, visibleTracker, setShareChartDialogKind]);
	const {
		auditLibrary,
		auditEntries,
		auditLoading,
		openLibraryAudit,
		closeLibraryAudit,
	} = useLibraryAudit({ fetchActivityJson, showError });
	const featureAdmin = useFeatureAdmin({
		fetchActivityJson,
		loadTrackers,
		showError,
		clearError,
	});

	useEffect(() => {
		if (adminView) void featureAdmin.loadFeatureVisibility();
	}, [adminView]);

	function selectActivityView(nextView: string | number) {
		if (!session) return;
		if (
			nextView !== "trackers" &&
			nextView !== "libraries" &&
			nextView !== "admin" &&
			nextView !== "test-bots" &&
			nextView !== "docs" &&
			nextView !== "docs-changes"
		)
			return;
		if (
			(nextView === "docs" || nextView === "docs-changes") &&
			!canPreviewDocs
		)
			return;
		if ((nextView === "trackers" || nextView === "libraries") && !canViewTracker) return;
		if (nextView === "test-bots" && !canUseTesting) return;
		if (nextView === "admin" && !canViewAdmin) return;
		setPublicFirst(false);
		if (nextView === view) return;
		setInboxOpen(false);
		setView(nextView);
		if (docsView && (nextView === "docs" || nextView === "docs-changes"))
			return;
		mainContentRef.current?.scrollTo(0, 0);
		activityShellRef.current?.scrollTo(0, 0);
	}

	useEffect(() => {
		let alive = true;
		const abort = new AbortController();
		void (async () => {
			try {
				setAuth("Authenticating your Discord Activity session.", 12);
				const { config, session: newSession } =
					await ensureActivitySession(
						(message, progress) =>
							alive && setAuth(message, progress),
					);
				if (!alive) return;
				const customId = newSession.hideTrackerTab
					? undefined
					: await getIncomingCustomId(config);
				if (!alive) return;
				// Tracker links override the default only when Tracker is shown.
				const startsInDocs = !customId && newSession.startingPage === "docs";
				if (startsInDocs) {
					setView("docs");
					setManageAppsStarting(false);
				}
				if (
					!customId && !startsInDocs &&
					(newSession.hideTrackerTab || newSession.startingPage === "test-bots") &&
					newSession.activeGuildId
				) {
					setManageAppsStarting(true);
					setPublicFirst(false);
					setAuth("Checking Manage Apps access.", 95);
					const snapshot =
						await fetchJson<TestingSelfServiceSnapshot>(
							testingSelfServiceEndpoint,
							{
								signal: AbortSignal.any([
									abort.signal,
									AbortSignal.timeout(5_000),
								]),
							},
						).catch(() => null);
					if (!alive) return;
					testingViewer.current = newSession.user.id;
					setTestingSnapshot(snapshot);
					if (
						snapshot?.guilds.some(
							(guild) => guild.id === newSession.activeGuildId,
						)
					)
						setView("test-bots");
				}
				if (customId || startsInDocs || newSession.hideTrackerTab || newSession.startingPage === "test-bots")
					setPublicFirst(false);
				setSession(newSession);
				const previewPendingWork =
					config.localDevActive ||
					(config.designModeActive && config.previewPendingWork);
				localPendingPreviewRef.current = previewPendingWork;
				setLocalPendingPreview(previewPendingWork);
				setDesignPresencePreview(config.designModeActive);
				if (!config.localDevActive && config.activityRequired)
					await setActivityPresence({
						activity: {
							type: 0,
							name: "Discord Library Development Tracking",
							applicationId: "1413632025025314991",
							state: "Loading tracked libraries and statistics",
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
				await loadTrackers(false, customId, false, () => publicTracker.latestKey.current);
				if (alive) setLiveUpdatesReady(true);
			} catch (cause) {
				if (!alive) return;
				if (cause instanceof ActivityNotVisibleError) {
					setAuth("Sign-in paused", 45, cause.message);
					setShowAuthRetry(true);
				} else {
					setAuthNeedsReload(cause instanceof ActivityReloadRequiredError);
					setAuth(
						cause instanceof ActivityReloadRequiredError
							? "Could not authenticate."
							: "Unable to authenticate this Discord Activity.",
						100,
						describeActivityError(
							cause,
							"Discord did not provide more detail. Reopen the Activity and try again.",
						),
						true,
					);
				}
			}
		})();
		return () => {
			alive = false;
			abort.abort();
		};
	}, [authAttempt]);

	const refreshFromTrackerUpdate = useEffectEvent(async () => {
		if (librariesView) setLibraryListingsRevision((value) => value + 1);
		const [refreshed] = await Promise.all([
			loadTrackers(true),
			adminView ? featureAdmin.loadFeatureVisibility(true) : null,
		]);
		return refreshed;
	});

	useEffect(() => {
		if (!liveUpdatesReady) return;
		const updates = subscribeToTrackerUpdates(
			() => refreshFromTrackerUpdate(),
			setTrackerUpdateStatus,
		);
		trackerUpdatesRef.current = updates;
		return () => {
			updates.dispose();
			trackerUpdatesRef.current = null;
		};
	}, [liveUpdatesReady]);

	const viewer = session?.user;
	const seesOwnLibrary = (library: Library) =>
		isOwnLibrary(library, viewer?.libraries);
	const observesLibraryPresence =
		!!viewer &&
		trackerView &&
		!trackerDisabled &&
		(canManageTrackers || viewer.type === "Library Developer") &&
		!!currentTracker?.libraries.some(
			(library) =>
				library.isLibraryActive !== false && seesOwnLibrary(library),
		);
	const observesListingPresence = librariesView && !!selectedLibraryKey &&
		!!viewer?.libraries?.length && (canManageTrackers || viewer.type === "Library Developer");
	const editPresence = useLibraryEditPresence(
		currentTracker?.id ?? null,
		observesLibraryPresence || observesListingPresence,
		fetchActivityJson,
		librariesView ? selectedLibraryKey : undefined,
	);
	const libraryEditor = useLibraryEditor({
		editPresence,
		clearError,
		fetchActivityJson,
		reloadTrackers: () => {
			if (librariesView) setLibraryListingsRevision((value) => value + 1);
			return loadTrackers(true);
		},
	});
	const demoEditors = useEditPresenceDemo(
		designPresencePreview && observesLibraryPresence,
		currentTracker?.id ?? null,
		currentTracker?.libraries
			.filter(
				(library) =>
					library.isLibraryActive !== false &&
					seesOwnLibrary(library),
			)
			.map((library) => library.id) ?? [],
		viewer ?? null,
		libraryEditor.editLibrary?.id ?? libraryEditor.openingLibraryId,
		editPresence.busyEditors,
	);
	const canEditLibrary = (library: Pick<Library, "name" | "libraryRoleName" | "isLibraryActive">) =>
		library.isLibraryActive !== false &&
		!!viewer &&
		(canManageTrackers ||
			(viewer.type === "Library Developer" && isOwnLibrary(library, viewer.libraries)));

	function selectLibrary(key: string) {
		setLibrarySelection({ scope: libraryScope, key });
	}

	async function openLibraryListingAction(row: LibraryListing, action: "edit" | "history") {
		if (!librariesView || libraryEditor.editLibrary || (libraryRequest.current && !libraryRequest.current.signal.aborted)) return;
		const request = new AbortController();
		libraryRequest.current = request;
		setLoadingLibraryAction(row.featureId + ":" + action);
		try {
			const tracker = await fetchFeatureDetails(row.featureId, true, request.signal);
			if (request.signal.aborted) return;
			const library = tracker.libraries.find((item) => item.libraryKey === row.libraryKey);
			if (tracker.isActive === false || !library || !canEditLibrary(library)) {
				showError(new Error("This listing is no longer available to edit."));
				return;
			}
			if (action === "history") await openLibraryAudit(library);
			else await libraryEditor.openLibraryEditor(library, tracker.id, request.signal, () =>
				showError(new Error("Someone else is editing this listing."), "Listing is busy"));
		} catch (cause) {
			if (!request.signal.aborted) showError(cause, "Could not open this listing");
		} finally {
			if (libraryRequest.current === request) {
				libraryRequest.current = null;
				setLoadingLibraryAction(null);
			}
		}
	}
	return (
		<div className="activity-shell" ref={activityShellRef}>
			{showManageAppsSkeleton && <ActivityStartupSkeleton />}
			{showDocsSkeleton && <ActivityStartupSkeleton page="Docs" />}
			{!session && !showCornerSignIn && (
				<ActivityAuthCard
					authMessage={authMessage}
					authProgress={authProgress}
					authDetail={authDetail}
					authFailed={authFailed}
					onRetry={showAuthRetry ? retrySignIn : undefined}
				/>
			)}
			{showActivityShell && (
				<>
					<ActivityNavigation
						trackerView={trackerView}
						librariesView={librariesView}
						canViewTracker={canViewTracker}
						adminView={adminView}
						testingView={testingView}
						docsView={docsView}
						canPreviewDocs={showSignedInNavigation && canPreviewDocs}
						canUseTesting={showSignedInNavigation && canUseTesting}
						canViewAdmin={showSignedInNavigation && canViewAdmin}
						selectActivityView={selectActivityView}
						trackers={showPublicTracker ? publicTracker.trackers : visibleTrackers}
						selectedId={showPublicTracker ? publicTracker.selectedKey : visibleSelectedId}
						loadingTrackers={showPublicTracker ? publicTracker.loadingList : loadingTrackers}
						selectTracker={showPublicTracker ? async (key) => publicTracker.select(key) : selectTracker}
						inboxOpen={inboxOpen}
						setInboxOpen={setInboxOpen}
						localPendingPreview={localPendingPreview}
						pendingWorkByFeature={pendingWorkByFeature}
						viewer={showSignedInNavigation ? viewer : undefined}
						showError={showError}
						botSnapshot={testingSnapshot}
						onReadUpdates={persistInboxReads}
						staffPending={canManageTrackers ? staffPending : 0}
						onOpenStaffRequests={() => {
							if (!canManageTrackers) return;
							setOpenRequestsVersion((value) => value + 1);
							selectActivityView("admin");
						}}
					/>
					<ActivityFeedbackDialog
						title={
							recoveryError
								? "Could not authenticate."
								: (error?.title ?? featureAdmin.adminStatus)
						}
						message={recoveryError?.message ?? error?.message}
						isError={!!(recoveryError || error)}
						onAcknowledge={
							recoveryError
								? dismissRecoveryError
								: error
									? clearError
									: featureAdmin.clearAdminStatus
						}
					/>
					<main className="main-content" ref={mainContentRef}>
						{showPublicTracker && publicTracker.failed && (
							<ActivitySectionStatus>
								Public Tracker data is unavailable.{" "}
								<Button text="Retry" size="sm" variant="secondary" onClick={publicTracker.retry} />
							</ActivitySectionStatus>
						)}
						{waitingForDocs ? (
							<ActivitySectionStatus>Checking Docs access…</ActivitySectionStatus>
						) : docsView ? (
							<DocsPreview
								key={docsCatalogKey}
								authenticated={docsAccess?.read === true}

								view={docsView}
								setView={selectActivityView}
								trackerTitle={visibleTracker?.title}
								onLinkError={(cause) =>
									showError(cause, "Could not open link.")
								}
								trackerSha={gremlinCommitSha(
									visibleTracker?.references.find(
										(reference) =>
											reference.kind ===
											"GremlinDocumentationCommit",
									)?.url,
								)}
							/>
						) : adminView ? (
							<AdminWorkspace
								initialGuildId={preferredGuildId}
								showDocsBundles={docsAccess?.bundles ?? docsAccess?.manage === true}
								showDocsCollections={docsAccess?.manage === true}
								onServerSettingsSaved={() => setDocsSettingsRevision((previous) => previous + 1)}
								readOnly={!canManageTrackers}
								featureAdmin={featureAdmin}
								fetchActivityJson={fetchActivityJson}
								showError={showError}
								clearError={clearError}
								loadTrackers={loadTrackers}
								openRequestsVersion={openRequestsVersion}
								onRequestsChanged={() =>
									void refreshStaffPending().catch(() => {})
								}
							/>
						) : testingView ? (
							<TestingSelfServicePanel
								snapshot={testingSnapshot}
								loadFailed={testingLoadFailed}
								fetchActivityJson={fetchActivityJson}
								initialGuildId={preferredGuildId}
								onError={showError}
								onSuccess={(message) => {
									clearError();
									featureAdmin.setAdminStatus(message);
								}}
								refresh={refreshTesting}
							/>
						) : librariesView && session ? (
							<LibraryFeatureListings
								key={libraryScope}
								selected={selectedLibraryKey}
								viewer={session.user}
								ownLibraryNames={session.user.libraries ?? []}
								onSelect={selectLibrary}
								canEditMetadata={canEditLibrary}
								onMetadataSaved={() => {
									setLibraryListingsRevision((value) => value + 1);
									void loadTrackers(true).catch((cause) => showError(cause, "Saved, but the Tracker list couldn’t refresh."));
									void getSession().then((next) => {
										if (next) setSession((current) =>
											current?.user.id === next.user.id && current.activeGuildId === next.activeGuildId ? next : current,
										);
									}).catch(() => {});
								}}
								canEdit={(row) => canEditLibrary({ name: row.libraryName, libraryRoleName: row.libraryRoleName })}
								loadingAction={loadingLibraryAction}
								busyEditors={editPresence.busyEditors}
								demoPresence={designPresencePreview && observesListingPresence}
								ownEditingId={libraryEditor.editLibrary?.id ?? libraryEditor.openingLibraryId}
								onAction={(row, action) => void openLibraryListingAction(row, action)}
								revision={libraryListingsRevision}
								onLinkError={(cause, title) => showError(cause, title ?? "Could not open implementation link.")}
								fetchActivityJson={fetchActivityJson}
								navigableIds={new Set(visibleTrackers.map((tracker) => tracker.id))}
								onOpenFeature={(id) => {
									selectActivityView("trackers");
									void selectTracker(id);
								}}
							/>
						) : trackerView ? (
							<TrackerDashboard
								loadingDetails={showPublicTracker ? publicTracker.loadingList || publicTracker.loadingDetail : loadingDetails}
								hasTrackers={(showPublicTracker ? publicTracker.trackers : visibleTrackers).length > 0}
								currentTracker={showPublicTracker ? publicTracker.currentTracker : visibleTracker}
								onOpenDocs={
									!showPublicTracker && canPreviewDocs
										? () => selectActivityView("docs")
										: undefined
								}
								viewer={showPublicTracker ? undefined : session?.user}
								shareBusy={shareBusy}
								shareCurrentActivity={shareCurrentActivity}
								shareChartBusy={shareChartBusy}
								openShareChartDialog={openShareChartDialog}
								languageChart={languageChart}
								canEditLibrary={showPublicTracker ? () => false : canEditLibrary}
								libraryEditor={libraryEditor}
								onOpenLibrary={(key) => {
									selectLibrary(key);
									selectActivityView("libraries");
								}}
								demoEditors={demoEditors}
								openLibraryAudit={openLibraryAudit}
								showError={showError}
							/>
						) : (
							<ActivitySectionStatus
								loading={!testingLoadFailed && testingSnapshot === null}
							>
								{!testingLoadFailed && testingSnapshot === null
									? "Checking Activity access…"
									: "No Activity pages are available to you in this server."}
							</ActivitySectionStatus>
						)}
					</main>
					{!showPublicTracker && (trackerView || librariesView || docsView || adminView) && trackerUpdateStatus.issue && (
						<div className="tracker-update-notice">
							<span role="status">
								{trackerUpdateStatus.issue === "disconnected"
									? "Live tracker updates disconnected."
									: "Couldn’t refresh tracker data."}
							</span>
							<Button
								text="Refresh"
								icon={RefreshIcon}
								size="sm"
								variant="secondary"
								minWidth={0}
								loading={trackerUpdateStatus.retrying}
								onClick={() =>
									trackerUpdatesRef.current?.retry()
								}
							/>
						</div>
					)}
				</>
			)}

			{!session && showCornerSignIn && (
				<ActivitySignInStatus
					failed={authFailed}
					paused={showAuthRetry}
					reloadRequired={authNeedsReload}
					onRetry={retrySignIn}
				/>
			)}

			<ShareChartModal
				shareChartDialogKind={visibleTracker ? shareChartDialogKind : null}
				setShareChartDialogKind={setShareChartDialogKind}
				shareChartBusy={shareChartBusy}
				trackerTitle={visibleTracker?.title ?? ""}
				shareChartContent={shareChartContent}
				setShareChartContent={setShareChartContent}
				shareChart={shareChart}
			/>

			<AuditLogModal
				library={auditLibrary}
				entries={auditEntries}
				loading={auditLoading}
				onClose={closeLibraryAudit}
				onError={showError}
			/>

			<LibraryEditorModal
				controller={libraryEditor}
				statuses={statuses}
			/>
		</div>
	);
}
