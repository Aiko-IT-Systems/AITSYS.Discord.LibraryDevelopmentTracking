import { StrictMode, useEffect, useEffectEvent, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import {
	Combobox,
	Heading,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Menu,
	MenuGroup,
	MenuItem,
	NumberBadge,
	ProgressBar,
	Text,
	TextArea,
	TabBar,
	Card,
	Chip,
	ButtonGroup,
	Button,
} from "@discord/mana";
import {
	ArcElement,
	BarController,
	BarElement,
	CategoryScale,
	Chart,
	DoughnutController,
	Legend,
	LinearScale,
	Tooltip as ChartTooltip,
} from "chart.js";
import {
	ensureActivitySession,
	fetchJson,
	getIncomingCustomId,
	getAuthConfig,
	openActivityLink,
	openTrackedMediaInViewer,
	openActivityMediaViewer,
	openActivityShareContent,
	openActivityShareMoment,
	shareActivityLink,
	setActivityPresence,
	describeActivityError,
	HttpError,
	type SessionResponse,
} from "./auth";
import { ActionTooltipButton } from "./action-tooltip-button";
import { useLibraryEditPresence } from "./edit-presence";
import { useEditPresenceDemo } from "./edit-presence-demo";
import { subscribeToTrackerUpdates } from "./tracker-updates";
import {
	DiscordAnnouncementIcon,
	GitHubIcon,
	InboxIcon,
	InviteIcon,
	LalaCatShrugIcon,
	LalaCatSmugIcon,
	PublicFeatureIcon,
	RefreshIcon,
	ShareImageIcon,
	AppBrandingIcon,
    PrivateFeatureIcon,
} from "./icons";
import {
	StatusChart,
	ViewerAvatar,
	createChartShareImage,
	fileToDataUrl,
	statusColors,
	statuses,
	type ImplementationAudit,
	isOwnLibrary,
	type Library,
	type ShareImageResponse,
	type TrackerDetails,
	type TrackerListItem,
} from "./functions";
import {
	LibrariesTable,
	AuditLogModal,
	LibraryEditorModal,
	TrackerAdminPanel,
} from "./components";
import { useFeatureAdmin, useLibraryEditor } from "./hooks";
import { SystemHealthPanel } from "./system-health";
import { GitHubSyncPanel } from "./github-sync";
import { LibraryManagementPanel } from "./library-management";
import { TestBotRegistryPanel } from "./test-bot-registry";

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

function ActivityFeedbackDialog({ title, message, isError, onAcknowledge }: {
	title: string;
	message?: string;
	isError: boolean;
	onAcknowledge: () => void;
}) {
	return (
		<Modal open={!!title} onClose={onAcknowledge} dismissable={false} role={isError ? "alertdialog" : "dialog"} size="sm">
			<ModalHeader title={title} />
			{message && (
				<ModalBody>
					<Text variant="text-md/normal" color={isError ? "text-feedback-critical" : undefined} tag="p" selectable style={{ overflowWrap: "anywhere" }}>{message}</Text>
				</ModalBody>
			)}
			<ModalActionBar actions={[{ text: "Okay", variant: "secondary", autoFocus: true, onClick: onAcknowledge }]} />
		</Modal>
	);
}

function App() {
	const [authMessage, setAuthMessage] = useState("Connecting to Discord…");
	const [authProgress, setAuthProgress] = useState(8);
	const [authDetail, setAuthDetail] = useState("");
	const [authFailed, setAuthFailed] = useState(false);
	const [session, setSession] = useState<SessionResponse | null>(null);
	const [localPendingPreview, setLocalPendingPreview] = useState(false);
	const [designPresencePreview, setDesignPresencePreview] = useState(false);
	const localPendingPreviewRef = useRef(false);
	const [liveUpdatesReady, setLiveUpdatesReady] = useState(false);
	const [trackers, setTrackers] = useState<TrackerListItem[]>([]);
	const [inboxOpen, setInboxOpen] = useState(false);
	const [pendingWorkByFeature, setPendingWorkByFeature] = useState<
		Record<string, string[]>
	>({});
	const [trackerDetailsById, setTrackerDetailsById] = useState<
		Record<string, TrackerDetails>
	>({});
	const sessionRecovery = useRef<Promise<SessionResponse> | null>(null);
	const [selectedId, setSelectedId] = useState<string | null>(null);
	const selectedIdRef = useRef<string | null>(null);
	const [currentTracker, setCurrentTracker] = useState<TrackerDetails | null>(
		null,
	);
	const [loadingTrackers, setLoadingTrackers] = useState(false);
	const [loadingDetails, setLoadingDetails] = useState(false);
	const [refreshing, setRefreshing] = useState(false);
	const [error, setError] = useState<{
		title: string;
		message: string;
	} | null>(null);
	const [auditLibrary, setAuditLibrary] = useState<Library | null>(null);
	const [auditEntries, setAuditEntries] = useState<ImplementationAudit[]>([]);
	const [auditLoading, setAuditLoading] = useState(false);
	const [view, setView] = useState<"trackers" | "admin">("trackers");
	const [shareBusy, setShareBusy] = useState(false);
	const [shareChartBusy, setShareChartBusy] = useState<string | null>(null);
	const [shareChartDialogKind, setShareChartDialogKind] = useState<
		"status" | "language" | null
	>(null);
	const [shareChartContent, setShareChartContent] = useState("");
	const statusChart = useRef<Chart | null>(null);
	const languageChart = useRef<Chart | null>(null);
	const requestId = useRef(0);
	const trackerListRequestId = useRef(0);
	const foregroundTrackerListRequestId = useRef<number | null>(null);
	const mainContentRef = useRef<HTMLElement>(null);
	const activityShellRef = useRef<HTMLDivElement>(null);
	const canManageTrackers =
		!!session &&
		(session.localDev ||
			session.user.type === "Admin" ||
			session.user.type === "Employee");
	const adminView = canManageTrackers && view === "admin";
	const TrackerPanel = canManageTrackers ? TabBar.Panel : "div";
	const trackerDisabled = currentTracker?.isActive === false;
	const trackerReferences = currentTracker?.references ?? [];
	const gremlinDocumentationCommitUrl = trackerReferences.find(
		(reference) => reference.kind === "GremlinDocumentationCommit",
	)?.url;
	const documentationPullRequestUrl = trackerReferences.find(
		(reference) => reference.kind === "DocumentationPullRequest",
	)?.url;
	const announcementUrl = trackerReferences.find(
		(reference) => reference.kind === "Announcement",
	)?.url;
	const showError = (cause: unknown, title = "Something went wrong") => {
		const message = describeActivityError(cause);
		setError({
			title,
			message: /^5\d\d(?:\s|$)/.test(message)
				? "The server could not complete that request. Check the Activity host log for the underlying error."
				: message,
		});
	};
	const clearError = () => setError(null);
	const setAuth = (
		message: string,
		progress: number,
		detail?: string,
		failed = false,
	) => {
		setAuthMessage(message);
		setAuthProgress(Math.max(0, Math.min(progress, 100)));
		setAuthDetail(detail ?? "");
		setAuthFailed(failed);
	};

	async function fetchActivityJson<T>(
		input: RequestInfo | URL,
		init?: RequestInit,
	) {
		try {
			return await fetchJson<T>(input, init);
		} catch (error) {
			if (!(error instanceof HttpError) || error.status !== 401)
				throw error;

			if (!sessionRecovery.current) {
				const recovery = ensureActivitySession(() => {}).then(
					({ session: refreshedSession }) => {
						setSession(refreshedSession);
						return refreshedSession;
					},
				);
				sessionRecovery.current = recovery;
			}

			const recovery = sessionRecovery.current;
			try {
				await recovery;
			} finally {
				if (sessionRecovery.current === recovery)
					sessionRecovery.current = null;
			}

			return fetchJson<T>(input, init);
		}
	}

	async function fetchFeatureDetails(
		id: string,
		refresh = false,
	): Promise<TrackerDetails> {
		const suffix = refresh ? "?refresh=true" : "";
		const result = await fetchActivityJson<
			TrackerDetails & {
				documentationUrl?: string | null;
				updatedAt?: string | null;
			}
		>(`/api/tracking/features/${encodeURIComponent(id)}${suffix}`);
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
		if (!listItem) return true;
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
			const tracker = refresh || !cached || (cached.isActive !== false) !== listItem.isActive
				? await fetchFeatureDetails(id, refresh)
				: cached;
			if (thisRequest === requestId.current) {
				setTrackerDetailsById((existing) => ({
					...existing,
					[id]: tracker,
				}));
				setCurrentTracker(tracker);
				if (keepVisible || tracker.isActive === false) return true;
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
			const [features, pendingWork] = await Promise.all([
				fetchActivityJson<
					Array<{ id: string; customId: string; title: string; isActive?: boolean }>
				>("/api/tracking/features"),
				fetchActivityJson<Record<string, string[]>>(
					"/api/tracking/pending-work",
				).catch(() => null),
			]);
			if (listRequest !== trackerListRequestId.current) return true;
			const loaded: TrackerListItem[] = features.map((feature) => ({
				id: feature.id,
				name: feature.title,
				customId: feature.customId,
				isActive: feature.isActive !== false,
			}));
			setTrackers(loaded);
			setTrackerDetailsById({});
			const firstActive = loaded.find((tracker) => tracker.isActive);
			if (localPendingPreviewRef.current && firstActive) {
				const firstFeatureId = firstActive.id;
				const pendingForFirstFeature =
					pendingWork?.[firstFeatureId] ?? [];
				setPendingWorkByFeature({
					...(pendingWork ?? {}),
					[firstFeatureId]: Array.from(
						new Set([
							...pendingForFirstFeature,
							"DisCatSharp",
							"Concord",
						]),
					),
				});
			} else if (pendingWork !== null) {
				setPendingWorkByFeature(pendingWork);
			}
			const linked = targetCustomId
				? loaded.find((tracker) => tracker.customId === targetCustomId)
				: undefined;
			const previousId = selectedIdRef.current;
			const nextId =
				linked?.id ??
				(preserve && loaded.some((tracker) => tracker.id === previousId)
					? previousId
					: (loaded[0]?.id ?? null));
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

	const featureAdmin = useFeatureAdmin({
		fetchActivityJson,
		loadTrackers,
		showError,
		clearError,
	});


	async function openLibraryAudit(library: Library) {
		setAuditLibrary(library);
		setAuditEntries([]);
		setAuditLoading(true);
		try {
			const entries = await fetchActivityJson<ImplementationAudit[]>(
				`/api/tracking/implementations/${encodeURIComponent(library.id)}/audit`,
			);
			setAuditEntries(entries);
		} catch (cause) {
			showError(cause, "Couldn't load the implementation history");
			setAuditLibrary(null);
		} finally {
			setAuditLoading(false);
		}
	}

	useEffect(() => {
		if (adminView) void featureAdmin.loadFeatureVisibility();
	}, [adminView]);

	function selectActivityView(nextView: string | number) {
		if (nextView !== "trackers" && nextView !== "admin") return;
		if (nextView === "admin" && !canManageTrackers) return;
		if (nextView === view) return;
		setInboxOpen(false);
		setView(nextView);
		mainContentRef.current?.scrollTo(0, 0);
		activityShellRef.current?.scrollTo(0, 0);
	}

	useEffect(() => {
		let alive = true;
		void (async () => {
			try {
				setAuth("Authenticating your Discord Activity session.", 12);
				const { config, session: newSession } =
					await ensureActivitySession(
						(message, progress) =>
							alive && setAuth(message, progress),
					);
				if (!alive) return;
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
				await loadTrackers(false, await getIncomingCustomId(config));
				if (alive) setLiveUpdatesReady(true);
			} catch (cause) {
				if (alive)
					setAuth(
						"Unable to authenticate this Discord Activity.",
						100,
						describeActivityError(cause, "Discord did not provide more detail. Reopen the Activity and try again."),
						true,
					);
			}
		})();
		return () => {
			alive = false;
		};
	}, []);

	const refreshFromTrackerUpdate = useEffectEvent(async () => {
		const [refreshed] = await Promise.all([
			loadTrackers(true),
			adminView
				? featureAdmin.loadFeatureVisibility(true)
				: null,
		]);
		return refreshed;
	});

	useEffect(() => {
		if (!liveUpdatesReady) return;
		return subscribeToTrackerUpdates(() => refreshFromTrackerUpdate());
	}, [liveUpdatesReady]);

	async function shareCurrentActivity() {
		if (!currentTracker) return;
		setShareBusy(true);
		try {
			await shareActivityLink(
				currentTracker.customId,
				`Open ${currentTracker.title} in Library Tracking.`,
			);
		} catch (cause) {
			showError(cause, "Couldn't share this Activity link");
		} finally {
			setShareBusy(false);
		}
	}

	function openShareChartDialog(kind: "status" | "language") {
		setShareChartContent("");
		setShareChartDialogKind(kind);
	}

	async function shareChart() {
		const kind = shareChartDialogKind;
		if (!currentTracker || !kind) return;
		const content = shareChartContent.trim();
		const chart =
			kind === "status" ? statusChart.current : languageChart.current;
		const chartTitle =
			kind === "status" ? "Implementation status" : "Language support";
		setShareChartBusy(kind);
		try {
			const image = await createChartShareImage(
				currentTracker,
				chart,
				chartTitle,
			);
			setShareChartDialogKind(null);
			if (content) {
				await openActivityShareContent(
					await fileToDataUrl(image),
					image.name,
					content,
				);
			} else {
				const form = new FormData();
				form.append("image", image);
				const response = await fetchActivityJson<ShareImageResponse>(
					`/api/tracking/features/${encodeURIComponent(currentTracker.id)}/share-image`,
					{ method: "POST", body: form },
				);
				await openActivityShareMoment(response.mediaUrl);
			}
		} catch (cause) {
			showError(cause, "Couldn't share this chart image");
		} finally {
			setShareChartBusy(null);
		}
	}

	const viewer = session?.user;
	const seesOwnLibrary = (library: Library) => isOwnLibrary(library, viewer?.libraries);
	const observesLibraryPresence = !!viewer && !adminView && !trackerDisabled
		&& ["Admin", "Employee", "Library Developer"].includes(viewer.type)
		&& !!currentTracker?.libraries.some((library) => library.isLibraryActive !== false && seesOwnLibrary(library));
	const editPresence = useLibraryEditPresence(currentTracker?.id ?? null, observesLibraryPresence, fetchActivityJson);
	const libraryEditor = useLibraryEditor({
		editPresence,
		hasTracker: !!currentTracker,
		clearError,
		fetchActivityJson,
		reloadTrackers: () => loadTrackers(true),
	});
	const demoEditors = useEditPresenceDemo(
		designPresencePreview && observesLibraryPresence,
		currentTracker?.id ?? null,
		currentTracker?.libraries.filter((library) => library.isLibraryActive !== false && seesOwnLibrary(library)).map((library) => library.id) ?? [],
		viewer ?? null,
		libraryEditor.editLibrary?.id ?? libraryEditor.openingLibraryId,
		editPresence.busyEditors,
	);
	const canViewDiscordAnnouncement =
		!!viewer &&
		["Admin", "Bot Developer", "Library Developer", "Employee"].includes(
			viewer.type,
		);
	const canEditLibrary = (library: Library) =>
		library.isLibraryActive !== false &&
		!!viewer &&
		["Admin", "Library Developer", "Employee"].includes(viewer.type) &&
		(viewer.type !== "Library Developer" ||
			seesOwnLibrary(library));
	const counts = new Map(
		(currentTracker?.statusCounts ?? []).map((item) => [
			item.name,
			item.count,
		]),
	);
	const total = (currentTracker?.statusCounts ?? []).reduce(
		(sum, item) => sum + item.count,
		0,
	);
	const getPendingLibraries = (trackerId: string) =>
		pendingWorkByFeature[trackerId] ?? [];
	const trackerOptions = trackers.map((tracker) => ({
		value: tracker.id,
		label: tracker.isActive ? tracker.name : `${tracker.name} (Disabled)`,
	}));
	const pendingInboxItems = trackers
		.map((tracker) => ({
			tracker: tracker,
			libraries: getPendingLibraries(tracker.id),
		}))
		.filter((item) => item.tracker.isActive && item.libraries.length > 0);
	const pendingInboxCount = pendingInboxItems.length;
	return (
		<div className="activity-shell" ref={activityShellRef}>
			{!session ? (
				<Card
					className="auth-card"
					padding={16}
				>
					<div className="auth-card-header">
						<AppBrandingIcon />
						<Heading level={3}>
							Library Development Tracking
						</Heading>
					</div>
					<Text variant="text-md/normal" color="text-subtle" tag="p">
						{authFailed
							? "Unable to authenticate this Discord Activity."
							: authMessage}
					</Text>
					<ProgressBar
						value={authProgress}
						aria-label="Activity authentication"
					/>
					{authDetail && (
						<Text variant="text-sm/normal" color={authFailed ? "text-feedback-critical" : undefined}
							tag="p" role={authFailed ? "alert" : undefined} className="auth-card-detail" selectable>
							{authDetail}
						</Text>
					)}
				</Card>
			) : (
				<>
					<aside
						className="sidebar sticky-navigation"
						aria-label="Activity navigation"
					>
						<div className="navigation-primary" data-tracker-view={!adminView}>
							<header className="sidebar-header">
								<AppBrandingIcon className="small" />
								{canManageTrackers && (
									<TabBar
										type="top-pill"
										selectedItem={adminView ? "admin" : "trackers"}
										onItemSelect={selectActivityView}
										aria-label="Activity view"
										className="activity-view-tabs"
									>
										<TabBar.Item id="trackers">Trackers</TabBar.Item>
										<TabBar.Item id="admin">Admin</TabBar.Item>
									</TabBar>
								)}
							</header>
							{!adminView && (
								<Combobox
									options={trackerOptions}
									value={selectedId ?? ""}
									placeholder={
										loadingTrackers
											? "Loading trackers…"
											: "Select a tracker"
									}
									aria-label="Search and select a tracker"
									className="topbar-tracker-select"
									disabled={!trackers.length}
									onChange={(value: string) => {
										void selectTracker(value);
									}}
								/>
							)}
							<div className="sidebar-tools">
								{!adminView && (
									<>
										<div className="inbox-action">
											<Menu
												trigger={
													<ActionTooltipButton
														aria-label={`Trackers with pending work: ${pendingInboxCount}`}
														tooltip="Pending library work"
														size="md"
														icon={InboxIcon}
														variant="secondary"
													/>
												}
												open={inboxOpen}
												onOpenChange={setInboxOpen}
												placement="bottom-end"
												aria-label="Pending library work by tracker"
											>
												<MenuGroup
													label={
														localPendingPreview
															? "Pending work · local preview"
															: "Pending work"
													}
												>
													{pendingInboxItems.length ? (
														pendingInboxItems.map(
															({
																tracker: tracker,
																libraries,
															}) => (
																<MenuItem
																	key={tracker.id}
																	label={tracker.name}
																	subtext={libraries.join(
																		", ",
																	)}
																	trailing={
																		libraries.length
																	}
																	onAction={() =>
																		void selectTracker(
																			tracker.id,
																		)
																	}
																/>
															),
														)
													) : (
														<MenuItem
															label="No pending library work."
															disabled
														/>
													)}
												</MenuGroup>
											</Menu>
											{pendingInboxCount > 0 && (
												<span
													className="inbox-count-badge"
													aria-hidden="true"
												>
													<NumberBadge
														count={pendingInboxCount}
														color="var(--badge-notification-background)"
													/>
												</span>
											)}
										</div>
										<ActionTooltipButton
											aria-label="Refresh tracker list"
											tooltip="Refresh tracker list"
											size="md"
											icon={RefreshIcon}
											variant="secondary"
											loading={refreshing}
											onClick={() =>
												void loadTrackers(
													true,
													undefined,
													false,
												)
											}
										/>
									</>
								)}
								{viewer && (
									<ViewerAvatar
										viewer={viewer}
										onError={showError}
									/>
								)}
							</div>
						</div>
					</aside>
					<ActivityFeedbackDialog
						title={error?.title ?? featureAdmin.adminStatus}
						message={error?.message}
						isError={!!error}
						onAcknowledge={error ? clearError : featureAdmin.clearAdminStatus}
					/>
					<main className="main-content" ref={mainContentRef}>

						{adminView ? (
							<TabBar.Panel id="admin" aria-label="Administration">
								<TrackerAdminPanel controller={featureAdmin}>
									<SystemHealthPanel
										load={() => fetchActivityJson("/api/admin/tracker/system-health")}
										onError={showError}
									/>
									<GitHubSyncPanel
										load={(search) => fetchActivityJson("/api/admin/tracker/github-sync?" + new URLSearchParams({ search }))}
										onError={showError}
									/>
									<LibraryManagementPanel
										load={(search, active) => fetchActivityJson("/api/admin/tracker/libraries?" + new URLSearchParams({ search, active: String(active) }))}
										loadUsage={(id) => fetchActivityJson(`/api/admin/tracker/libraries/${encodeURIComponent(id)}/usage`)}
										createLibrary={(request) => fetchActivityJson("/api/admin/tracker/libraries", {
											method: "POST",
											headers: { "Content-Type": "application/json" },
											body: JSON.stringify(request),
										})}
										editLibrary={(id, request) => fetchActivityJson(`/api/admin/tracker/libraries/${encodeURIComponent(id)}`, {
											method: "PUT",
											headers: { "Content-Type": "application/json" },
											body: JSON.stringify(request),
										})}
										changeLibrary={(id, action, request) => fetchActivityJson(
											`/api/admin/tracker/libraries/${encodeURIComponent(id)}${action === "delete" ? "" : "/" + action}`,
											{
												method: action === "delete" ? "DELETE" : "POST",
												headers: { "Content-Type": "application/json" },
												body: JSON.stringify(request),
											},
										)}
										onError={showError}
										onSuccess={(message) => {
											clearError();
											featureAdmin.setAdminStatus(message);
											void loadTrackers(true);
										}}
									/>
									<TestBotRegistryPanel
										fetchActivityJson={fetchActivityJson}
										onError={showError}
										onSuccess={(message) => {
											clearError();
											featureAdmin.setAdminStatus(message);
										}}
									/>
								</TrackerAdminPanel>
							</TabBar.Panel>
						) : (
							<TrackerPanel id="trackers" aria-label="Trackers">
								{loadingDetails && (
									<section
										className="dashboard-skeleton"
										role="status"
										aria-label="Loading tracker details"
									>
										<header className="dashboard-skeleton-header">
											<div className="dashboard-skeleton-title">
												<span className="skeleton-block skeleton-title" />
												<span className="skeleton-block skeleton-description" />
											</div>
											<div className="dashboard-skeleton-actions">
												<span className="skeleton-block dashboard-skeleton-sync" />
												<span className="skeleton-block" />
												<span className="skeleton-block" />
											</div>
										</header>
										<div className="dashboard-skeleton-metrics">
											{Array.from({ length: 5 }, (_, index) => (
												<div
													className="dashboard-skeleton-metric"
													key={index}
												>
													<span className="skeleton-block" />
													<span className="skeleton-block" />
													<span className="skeleton-block" />
												</div>
											))}
										</div>
										<div className="dashboard-skeleton-chart">
											<div className="dashboard-skeleton-surface dashboard-skeleton-language-chart">
												<div className="dashboard-skeleton-surface-heading">
													<span className="skeleton-block" />
													<span className="skeleton-block" />
												</div>
												<div className="dashboard-skeleton-bars">
													{[
														20, 42, 32, 18, 24, 38, 30, 34,
														20, 22, 38, 74, 20, 28, 94,
													].map((height, index) => (
														<span
															className="dashboard-skeleton-language-column"
															key={index}
														>
															<span
																className="skeleton-block"
																style={{
																	height: `${height}%`,
																}}
															/>
															<span className="skeleton-block" />
														</span>
													))}
												</div>
												<div className="dashboard-skeleton-language-legend">
													{Array.from(
														{ length: 5 },
														(_, index) => (
															<span key={index}>
																<i className="skeleton-block" />
																<i className="skeleton-block" />
															</span>
														),
													)}
												</div>
											</div>
										</div>
										<div className="dashboard-skeleton-surface dashboard-skeleton-table">
											<div className="dashboard-skeleton-surface-heading">
												<div className="dashboard-skeleton-table-title">
													<span className="skeleton-block" />
													<span className="skeleton-block" />
												</div>
												<div className="dashboard-skeleton-table-controls">
													<span className="skeleton-block" />
													<span className="skeleton-block" />
												</div>
											</div>
											<div className="dashboard-skeleton-table-heading">
												{Array.from(
													{ length: 5 },
													(_, index) => (
														<span
															className="skeleton-block"
															key={index}
														/>
													),
												)}
											</div>
											{Array.from({ length: 5 }, (_, row) => (
												<div
													className="dashboard-skeleton-table-row"
													key={row}
												>
													<span className="dashboard-skeleton-library">
														<i className="skeleton-block" />
														<i className="skeleton-block" />
													</span>
													<span className="dashboard-skeleton-status">
														<i className="skeleton-block" />
													</span>
													<span className="skeleton-block dashboard-skeleton-version" />
													<span className="dashboard-skeleton-implementation">
														<i className="skeleton-block" />
													</span>
													<span className="dashboard-skeleton-row-actions">
														<i className="skeleton-block" />
														<i className="skeleton-block" />
														<i className="skeleton-block" />
														<i className="skeleton-block" />
													</span>
												</div>
											))}
										</div>
									</section>
								)}
								{!currentTracker && !loadingDetails && (
									<section className="welcome-panel">
										<Heading level={1}>
											{trackers.length
												? "Select a tracker"
												: "No trackers available"}
										</Heading>
										<Text
											variant="text-md/normal"
											color="text-subtle"
											tag="p"
										>
											{trackers.length
												? "Choose a tracker from the menu."
												: "No trackers has been added yet."}
										</Text>
									</section>
								)}
								{currentTracker && (
									<>
										<Card
											type="custom"
											padding={16}
											className="tracker-detail-card"
											style={{
												backgroundColor: "var(--background-base-lower, #2b2d31)",
												borderColor: "var(--border-subtle, rgba(255, 255, 255, .08))",
												borderRadius: 10,
											}}
										>
										<header className="page-header">
											<div className="page-title">
												<div>
													<Heading level={1}>
														{currentTracker.title}
													</Heading>
													{trackerDisabled && <Chip text="Disabled" variant="grayDark" />}
													<Text
														variant="text-md/normal"
														color="text-subtle"
														tag="p"
														className="tracker-description"
													>
														{currentTracker.description ||
															"No description is available."}
													</Text>
												</div>
											</div>
											<div className="page-actions">
												<span className="sync-state">
													<i />
													{currentTracker.lastEditedAt
														? `Updated ${new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" }).format(new Date(currentTracker.lastEditedAt))}`
														: "Loaded from database"}
												</span>
												<ButtonGroup size="md">
													<ActionTooltipButton
														aria-label="Open Gremlin documentation commit"
														tooltip="Open Gremlin documentation commit"
														variant="secondary"
														icon={!gremlinDocumentationCommitUrl ? LalaCatShrugIcon : LalaCatSmugIcon}
														disabled={
															!gremlinDocumentationCommitUrl
														}
														onClick={() =>
															gremlinDocumentationCommitUrl &&
															void openActivityLink(gremlinDocumentationCommitUrl)
														}
													/>
													<ActionTooltipButton
														aria-label="Open documentation pull request"
														tooltip="Open documentation pull request"
														variant="secondary"
														icon={GitHubIcon}
														disabled={
															!documentationPullRequestUrl
														}
														onClick={() =>
															documentationPullRequestUrl &&
															void openActivityLink(documentationPullRequestUrl)
														}
													/>
													<ActionTooltipButton
														aria-label="Open Discord announcement"
														 tooltip="Open Discord announcement"
														variant="secondary"
														icon={DiscordAnnouncementIcon}
														disabled={
															!canViewDiscordAnnouncement ||
															!announcementUrl
														}
														onClick={() =>
															announcementUrl &&
															void openActivityLink(announcementUrl)
														}
													/>
													<ActionTooltipButton
														aria-label="Open public tracker page"
														tooltip="Open public tracker page"
														variant="secondary"
														icon={currentTracker.publicPageUrl ? PublicFeatureIcon : PrivateFeatureIcon}
														disabled={
															!currentTracker.publicPageUrl
														}
														onClick={() =>
															currentTracker.publicPageUrl &&
															void openActivityLink(
																currentTracker.publicPageUrl,
															)
														}
													/>
													<ActionTooltipButton
														aria-label="Invite to Discord Activity"
														tooltip="Invite to Discord Activity"
														variant="secondary"
														icon={InviteIcon}
														loading={shareBusy}
														disabled={
															trackerDisabled || !currentTracker.customId
														}
														onClick={() =>
															void shareCurrentActivity()
														}
													/>
												</ButtonGroup>
											</div>
										</header>
										{currentTracker.media.length > 0 && (
											<details className="tracker-media-details">
												<summary className="tracker-media-summary">
													<span className="tracker-media-summary-copy">
														<Text variant="text-md/semibold" tag="span">Attachments</Text>
														<Text variant="text-sm/normal" color="text-subtle" tag="span">{currentTracker.media.length} items</Text>
													</span>
													<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
												</summary>
												<div className="tracker-feature-media-groups">
													{currentTracker.media.some((media) => !media.contentType.startsWith("video/")) && (
														<section className="tracker-feature-media-group" aria-label="Images">
															<Text variant="text-md/semibold" tag="h3">Images</Text>
															<div className="tracker-feature-media">
																{currentTracker.media.filter((media) => !media.contentType.startsWith("video/")).map((media) => (
																	<figure className="tracker-feature-media-item" key={media.id}>
																		<button
																			className="tracker-feature-media-preview"
																			type="button"
																			aria-label={`View image: ${media.description}`}
																			title={media.description}
																			onClick={() => {
																				const item = { url: new URL(media.url, window.location.origin).href, type: "image" as const, alt: media.description };
																				void (trackerDisabled
																					? openActivityMediaViewer([item], 0)
																					: openTrackedMediaInViewer(currentTracker.id, media.id, item)
																				).catch((cause) => showError(cause, "Couldn't open media"));
																			}}
																		>
																			<img src={media.url} alt="" loading="lazy" />
																		</button>
																		<figcaption><Text variant="text-sm/normal" color="text-subtle">{media.description}</Text></figcaption>
																	</figure>
																))}
															</div>
														</section>
													)}
													{currentTracker.media.some((media) => media.contentType.startsWith("video/")) && (
														<section className="tracker-feature-media-group" aria-label="Videos">
															<Text variant="text-md/semibold" tag="h3">Videos</Text>
															<div className="tracker-feature-media-videos">
																{currentTracker.media.filter((media) => media.contentType.startsWith("video/")).map((media) => (
																	<figure className="tracker-feature-media-video-item" key={media.id}>
																		<video
																			className="tracker-feature-media-video"
																			src={media.url}
																			controls
																			playsInline
																			preload="metadata"
																			aria-label={media.description}
																		/>
																		<figcaption><Text variant="text-sm/normal" color="text-subtle">{media.description}</Text></figcaption>
																</figure>
																))}
															</div>
														</section>
													)}
												</div>
											</details>
										)}
										</Card>
										{!trackerDisabled && <>
										<section
											className="metrics-grid"
											aria-label="Implementation status"
										>
											{statuses.map((status) => (
												<article
													className="metric-card"
													key={status}
												>
													<span>{status}</span>
													<Text
														variant="text-sm/bold"
														color="text-default"
														tag="strong"
													>
														{counts.get(status) ?? 0}
													</Text>
													<Text
														variant="text-sm/semibold"
														color="text-subtle"
														tag="em"
													>
														{total
															? `${Math.round(((counts.get(status) ?? 0) / total) * 100)}%`
															: "0%"}
													</Text>
													<i
														style={{
															background:
																statusColors[status],
														}}
													/>
												</article>
											))}
										</section>
										<section className="chart-grid">
											<article className="surface chart-panel">
												<header className="surface-heading">
													<div>
														<Heading level={2}>
															Language support
														</Heading>
														<Text
															variant="text-sm/normal"
															color="text-subtle"
															tag="p"
														>
															Implementation status
															grouped by language
														</Text>
													</div>
													<ActionTooltipButton
														aria-label="Share"
														tooltip="Share chart"
														variant="secondary"
														size="sm"
														icon={ShareImageIcon}
														loading={
															shareChartBusy ===
															"language"
														}
														onClick={() =>
															openShareChartDialog(
																"language",
															)
														}
													/>
												</header>
												<div className="chart-canvas">
													<StatusChart
														kind="bar"
														tracker={currentTracker}
														onReady={(chart) => {
															languageChart.current =
																chart;
														}}
													/>
												</div>
											</article>
										</section>
										<LibrariesTable
											key={viewer.id}
											tracker={currentTracker}
											canEditLibrary={canEditLibrary}
											onEditLibrary={(library) => void libraryEditor.openLibraryEditor(library)}
											busyEditors={demoEditors}
											openingLibraryId={libraryEditor.openingLibraryId}
											onOpenLibraryAudit={(library) =>
												void openLibraryAudit(library)
											}
											canFilterOwn={!!viewer.libraries?.length}
											ownLibraryNames={viewer.libraries ?? []}
											viewerId={viewer.id}
										/>
										</>}
									</>
								)}
							</TrackerPanel>
						)}
					</main>
				</>
			)}

			<Modal
				open={shareChartDialogKind !== null}
				onClose={() => {
					if (shareChartBusy === null) setShareChartDialogKind(null);
				}}
				size="sm"
			>
				<ModalHeader
					title="Share chart"
					subtitle={`${shareChartDialogKind === "status" ? "Implementation status" : "Language support"} · ${currentTracker?.title ?? ""}`}
				/>
				<ModalBody>
					<TextArea
						label="Comment (optional)"
						description="Leave blank for the original share dialog, or add a message to send with the image."
						rows={4}
						maxLength={2000}
						showCharacterCount
						disabled={shareChartBusy !== null}
						value={shareChartContent}
						onChange={setShareChartContent}
						placeholder="Add a comment about this chart (optional)"
					/>
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: shareChartBusy !== null,
							onClick: () => setShareChartDialogKind(null),
						},
						{
							text: "Share chart",
							variant: "primary",
							loading: shareChartBusy !== null,
							disabled: shareChartBusy !== null,
							onClick: () => void shareChart(),
						},
					]}
				/>
			</Modal>

			<AuditLogModal
				library={auditLibrary}
				entries={auditEntries}
				loading={auditLoading}
				onClose={() => setAuditLibrary(null)}
				onError={showError}
			/>

			<LibraryEditorModal
				controller={libraryEditor}
				statuses={statuses}
			/>
		</div>
	);
}

const root = document.getElementById("root");
if (!root) throw new Error("Missing React root element.");
createRoot(root).render(<StrictMode><App /></StrictMode>);
