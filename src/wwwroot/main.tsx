import { useEffect, useEffectEvent, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import {
	Badge,
	Button,
	Checkbox,
	Heading,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	NumberBadge,
	ProgressBar,
	Popover,
	Table,
	TableBody,
	TableCell,
	TableColumn,
	TableHeader,
	TableRow,
	TextArea,
	TextInput,
	Tooltip as ManaTooltip,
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
	openActivityUserPopout,
	openActivityShareContent,
	openActivityShareMoment,
	shareActivityLink,
	setActivityPresence,
	HttpError,
	type SessionResponse,
	type ViewerIdentity,
} from "./auth";
import { subscribeToTrackerUpdates } from "./tracker-updates";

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

type NotionListItem = { id: string; name: string; customId: string };
type AdminNotion = {
	id: string;
	name: string;
	databaseId?: string | null;
	dataSourceId: string;
	enabled: boolean;
	isTemplate: boolean;
};
type NotionMetadata = { title: string; description: string };
type NotionCreationResponse = {
	id: string;
	name: string;
	enabled: boolean;
	titleUpdated: boolean;
	descriptionUpdated: boolean;
};
type FeatureVisibility = {
	id: string;
	title: string;
	description: string | null;
	discordReleaseDate: string | null;
	isActive: boolean;
	isPublic: boolean;
};
type ImplementationAudit = {
	eventType: string;
	summary: string;
	previousValue?: string | null;
	newValue?: string | null;
	source: string;
	actorDiscordUserId?: string | null;
	actorName?: string | null;
	actorAvatarUrl?: string | null;
	occurredAt: string;
};
type StatusCount = { name: string; count: number };
type LanguageBreakdown = {
	language: string;
	statusCounts: Record<string, number>;
};
type Library = {
	id: string;
	name: string;
	language: string;
	repositoryUrl?: string | null;
	status: string;
	version?: string | null;
	implementationUrl?: string | null;
	commitUrl?: string | null;
	notes?: string | null;
	releases?: { version: string; url?: string | null; releasedAt: string }[];
	pullRequests?: {
		url: string;
		title?: string | null;
		state: string;
		isDraft: boolean;
		mergedAt?: string | null;
	}[];
};
type NotionDetails = {
	id: string;
	key: string;
	customId: string;
	title: string;
	publicPageUrl?: string | null;
	description?: string | null;
	icon?: string | null;
	url?: string | null;
	lastEditedAt?: string | null;
	statusCounts: StatusCount[];
	languageBreakdown: LanguageBreakdown[];
	libraries: Library[];
};
type ShareImageResponse = { mediaUrl: string };
type ChartKind = "doughnut" | "bar";

const statuses = [
	"Not Started",
	"In Progress",
	"In Review",
	"Ready For Release",
	"Released",
];
const statusColors: Record<string, string> = {
	"Not Started": "#80848e",
	"In Progress": "#da8a3a",
	"In Review": "#5865f2",
	"Ready For Release": "#f0b232",
	Released: "#23a55a",
};

function isGitHubRepositoryUrl(value: string): boolean {
	try {
		const url = new URL(value);
		return (
			url.protocol === "https:" &&
			url.hostname === "github.com" &&
			!url.username &&
			!url.password &&
			(!url.port || url.port === "443") &&
			url.pathname.split("/").filter(Boolean).length === 2 &&
			!url.search &&
			!url.hash
		);
	} catch {
		return false;
	}
}

function StatusChart({
	kind,
	notion,
	onReady,
}: {
	kind: ChartKind;
	notion: NotionDetails;
	onReady: (chart: Chart | null) => void;
}) {
	const canvasRef = useRef<HTMLCanvasElement>(null);
	useEffect(() => {
		const canvas = canvasRef.current;
		if (!canvas) return;
		const labels = notion.statusCounts.map((item) => item.name);
		const palette = labels.map((label) => statusColors[label] ?? "#747f8d");
		const chart =
			kind === "doughnut"
				? new Chart(canvas, {
						type: "doughnut",
						data: {
							labels,
							datasets: [
								{
									data: notion.statusCounts.map(
										(item) => item.count,
									),
									backgroundColor: palette,
									borderWidth: 0,
								},
							],
						},
						options: {
							responsive: true,
							maintainAspectRatio: false,
							plugins: {
								legend: {
									position: "bottom",
									labels: { color: "#b5bac1", padding: 18 },
								},
							},
						},
					})
				: new Chart(canvas, {
						type: "bar",
						data: {
							labels: notion.languageBreakdown.map(
								(item) => item.language,
							),
							datasets: labels.map((status, index) => ({
								label: status,
								data: notion.languageBreakdown.map(
									(item) => item.statusCounts[status] ?? 0,
								),
								backgroundColor: palette[index],
								borderWidth: 0,
							})),
						},
						options: {
							responsive: true,
							maintainAspectRatio: false,
							scales: {
								x: {
									stacked: true,
									ticks: { color: "#b5bac1" },
									grid: { color: "rgba(255,255,255,.06)" },
								},
								y: {
									stacked: true,
									beginAtZero: true,
									ticks: { precision: 0, color: "#b5bac1" },
									grid: { color: "rgba(255,255,255,.06)" },
								},
							},
							plugins: {
								legend: {
									position: "bottom",
									labels: { color: "#b5bac1", padding: 18 },
								},
							},
						},
					});
		onReady(chart);
		return () => {
			onReady(null);
			chart.destroy();
		};
	}, [kind, notion]);
	return (
		<canvas
			ref={canvasRef}
			aria-label={
				kind === "doughnut"
					? "Implementation status chart"
					: "Language support chart"
			}
			role="img"
		/>
	);
}

function App() {
	const [sidebarExpanded, setSidebarExpanded] = useState(false);
	const [authMessage, setAuthMessage] = useState("Connecting to Discord…");
	const [authProgress, setAuthProgress] = useState(8);
	const [authDetail, setAuthDetail] = useState("");
	const [authFailed, setAuthFailed] = useState(false);
	const [session, setSession] = useState<SessionResponse | null>(null);
	const [liveUpdatesReady, setLiveUpdatesReady] = useState(false);
	const [notions, setNotions] = useState<NotionListItem[]>([]);
	const [sidebarSearch, setSidebarSearch] = useState("");
	const [pendingWorkByFeature, setPendingWorkByFeature] = useState<
		Record<string, string[]>
	>({});
	const [notionDetailsById, setNotionDetailsById] = useState<
		Record<string, NotionDetails>
	>({});
	const sessionRecovery = useRef<Promise<SessionResponse> | null>(null);
	const [selectedId, setSelectedId] = useState<string | null>(null);
	const selectedIdRef = useRef<string | null>(null);
	const [currentNotion, setCurrentNotion] = useState<NotionDetails | null>(
		null,
	);
	const [loadingNotions, setLoadingNotions] = useState(false);
	const [loadingDetails, setLoadingDetails] = useState(false);
	const [refreshing, setRefreshing] = useState(false);
	const [error, setError] = useState<{
		title: string;
		message: string;
	} | null>(null);
	const [adminStatus, setAdminStatus] = useState("");
	const [importBusy, setImportBusy] = useState(false);
	const [createFeatureBusy, setCreateFeatureBusy] = useState(false);
	const [newFeatureTitle, setNewFeatureTitle] = useState("");
	const [newFeatureDescription, setNewFeatureDescription] = useState("");
	const [featureVisibility, setFeatureVisibility] = useState<
		FeatureVisibility[]
	>([]);
	const [adminFeatureSearch, setAdminFeatureSearch] = useState("");
	const [featureVisibilityLoaded, setFeatureVisibilityLoaded] =
		useState(false);
	const [featureAccessBusy, setFeatureAccessBusy] = useState<{
		id: string;
		action: "active" | "public";
	} | null>(null);
	const [featureEditId, setFeatureEditId] = useState<string | null>(null);
	const [featureEditTitle, setFeatureEditTitle] = useState("");
	const [featureEditDescription, setFeatureEditDescription] = useState("");
	const [featureEditDate, setFeatureEditDate] = useState("");
	const [featureEditBusy, setFeatureEditBusy] = useState(false);
	const [publicationLoading, setPublicationLoading] = useState(false);
	const [auditLibrary, setAuditLibrary] = useState<Library | null>(null);
	const [auditEntries, setAuditEntries] = useState<ImplementationAudit[]>([]);
	const [auditLoading, setAuditLoading] = useState(false);
	const [manageOpen, setManageOpen] = useState(false);
	const [editLibrary, setEditLibrary] = useState<Library | null>(null);
	const [editAction, setEditAction] = useState<
		"pull-request" | "release" | "manual" | "repository"
	>("pull-request");
	const [editLibraryBusy, setEditLibraryBusy] = useState(false);
	const [editUrl, setEditUrl] = useState("");
	const [editVersion, setEditVersion] = useState("");
	const [editManualStatus, setEditManualStatus] = useState("Not Started");
	const [editCommitUrl, setEditCommitUrl] = useState("");
	const [editRepositoryUrl, setEditRepositoryUrl] = useState("");
	const [shareBusy, setShareBusy] = useState(false);
	const [shareChartBusy, setShareChartBusy] = useState<string | null>(null);
	const [shareChartDialogKind, setShareChartDialogKind] = useState<
		"status" | "language" | null
	>(null);
	const [shareChartContent, setShareChartContent] = useState("");
	const statusChart = useRef<Chart | null>(null);
	const languageChart = useRef<Chart | null>(null);
	const requestId = useRef(0);
	const notionListRequestId = useRef(0);
	const foregroundNotionListRequestId = useRef<number | null>(null);
	const featureVisibilityRequestId = useRef(0);
	const mainContentRef = useRef<HTMLElement>(null);
	const canManageNotions =
		!!session &&
		(session.localDev ||
			session.user.type === "Admin" ||
			session.user.type === "Employee");

	const showError = (cause: unknown, title = "Something went wrong") => {
		const message = cause instanceof Error ? cause.message : String(cause);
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
	): Promise<NotionDetails> {
		const suffix = refresh ? "?refresh=true" : "";
		const result = await fetchActivityJson<
			NotionDetails & {
				documentationUrl?: string | null;
				updatedAt?: string | null;
			}
		>(`/api/tracking/features/${encodeURIComponent(id)}${suffix}`);
		return {
			...result,
			lastEditedAt: result.updatedAt ?? null,
		};
	}

	async function selectNotion(
		id: string,
		refresh = false,
		availableNotions = notions,
		keepVisible = false,
	) {
		if (!availableNotions.some((notion) => notion.id === id)) return true;
		selectedIdRef.current = id;
		setSelectedId(id);
		if (!keepVisible) {
			setCurrentNotion(null);
			setLoadingDetails(true);
			clearError();
		}
		const thisRequest = ++requestId.current;
		try {
			const notion = refresh
				? await fetchFeatureDetails(id, true)
				: (notionDetailsById[id] ?? (await fetchFeatureDetails(id)));
			if (thisRequest === requestId.current) {
				setNotionDetailsById((existing) => ({
					...existing,
					[id]: notion,
				}));
				setCurrentNotion(notion);
				if (keepVisible) return true;
				const config = await getAuthConfig();
				if (!config.localDevActive && config.activityRequired)
					await setActivityPresence({
						activity: {
							type: 0,
							name: "Discord Library Development Tracking",
							applicationId: "1413632025025314991",
							state: `Viewing library statistics for ${notion.title}`,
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
					setCurrentNotion(null);
				if (!keepVisible) showError(cause, "Couldn't load this notion");
			}
			return false;
		} finally {
			if (thisRequest === requestId.current) setLoadingDetails(false);
		}
	}

	async function loadNotions(
		preserve = false,
		targetCustomId?: string | null,
		background = preserve,
	) {
		if (background && foregroundNotionListRequestId.current !== null)
			return false;
		const listRequest = ++notionListRequestId.current;
		if (!background) {
			foregroundNotionListRequestId.current = listRequest;
			setRefreshing(true);
			setLoadingNotions(true);
			clearError();
		}
		try {
			const [features, pendingWork] = await Promise.all([
				fetchActivityJson<
					Array<{ id: string; customId: string; title: string }>
				>("/api/tracking/features"),
				fetchActivityJson<Record<string, string[]>>(
					"/api/tracking/pending-work",
				).catch(() => null),
			]);
			if (listRequest !== notionListRequestId.current) return true;
			const loaded: NotionListItem[] = features.map((feature) => ({
				id: feature.id,
				name: feature.title,
				customId: feature.customId,
			}));
			setNotions(loaded);
			setNotionDetailsById({});
			if (pendingWork !== null) setPendingWorkByFeature(pendingWork);
			const linked = targetCustomId
				? loaded.find((notion) => notion.customId === targetCustomId)
				: undefined;
			const previousId = selectedIdRef.current;
			const nextId =
				linked?.id ??
				(preserve && loaded.some((notion) => notion.id === previousId)
					? previousId
					: (loaded[0]?.id ?? null));
			if (nextId)
				return await selectNotion(
					nextId,
					true,
					loaded,
					preserve && nextId === previousId,
				);

			++requestId.current;
			selectedIdRef.current = null;
			setSelectedId(null);
			setCurrentNotion(null);
			setLoadingDetails(false);
			return true;
		} catch (cause) {
			if (listRequest === notionListRequestId.current && !background)
				showError(cause, "Couldn't load the tracked notions");
			return false;
		} finally {
			if (foregroundNotionListRequestId.current === listRequest)
				foregroundNotionListRequestId.current = null;
			if (listRequest === notionListRequestId.current) {
				setRefreshing(false);
				setLoadingNotions(false);
			}
		}
	}

	async function importExistingNotions() {
		setImportBusy(true);
		setAdminStatus(
			"Importing configured Notion trackers into the database…",
		);
		try {
			const result = await fetchActivityJson<{
				features: number;
				libraries: number;
				implementations: number;
			}>("/api/admin/tracker/import-notions", { method: "POST" });
			setAdminStatus(
				`Imported ${result.features} features, ${result.libraries} libraries, and ${result.implementations} implementation records.`,
			);
			await Promise.all([loadNotions(true), loadFeatureVisibility()]);
		} catch (cause) {
			showError(cause, "Couldn't import the existing trackers");
			setAdminStatus("Import failed. Check the error above.");
			await loadFeatureVisibility();
		} finally {
			setImportBusy(false);
		}
	}

	async function createFeature(event: React.FormEvent) {
		event.preventDefault();
		setCreateFeatureBusy(true);
		setAdminStatus("Creating feature and its library implementation rows…");
		try {
			const feature = await fetchActivityJson<{ customId: string }>(
				"/api/admin/tracker/features",
				{
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						title: newFeatureTitle.trim(),
						description: newFeatureDescription.trim() || null,
					}),
				},
			);
			setNewFeatureTitle("");
			setNewFeatureDescription("");
			setAdminStatus(
				"Feature created with a Not Started row for each active library.",
			);
			await Promise.all([
				loadNotions(false, feature.customId),
				loadFeatureVisibility(),
			]);
		} catch (cause) {
			showError(cause, "Couldn't create this feature");
			setAdminStatus("Feature creation failed. Check the error above.");
		} finally {
			setCreateFeatureBusy(false);
		}
	}

	async function loadFeatureVisibility(background = false) {
		const visibilityRequest = ++featureVisibilityRequestId.current;
		if (!background) setPublicationLoading(true);
		try {
			const items = await fetchActivityJson<FeatureVisibility[]>(
				"/api/admin/tracker/features/publication",
			);
			if (visibilityRequest !== featureVisibilityRequestId.current)
				return;
			setFeatureVisibility(items);
			setFeatureVisibilityLoaded(true);
		} catch (cause) {
			if (
				!background &&
				visibilityRequest === featureVisibilityRequestId.current
			)
				showError(cause, "Couldn't load feature access settings");
		} finally {
			if (visibilityRequest === featureVisibilityRequestId.current)
				setPublicationLoading(false);
		}
	}

	async function setFeaturePublic(
		feature: FeatureVisibility,
		isPublic: boolean,
	) {
		setFeatureAccessBusy({ id: feature.id, action: "public" });
		try {
			await fetchActivityJson(
				`/api/admin/tracker/features/${encodeURIComponent(feature.id)}/publication`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({ isPublic }),
				},
			);
			setAdminStatus(
				`${feature.title} is ${isPublic ? "public" : "private"}.`,
			);
			await loadFeatureVisibility();
		} catch (cause) {
			showError(cause, "Couldn't update public access");
		} finally {
			setFeatureAccessBusy(null);
		}
	}

	async function setFeatureActive(
		feature: FeatureVisibility,
		isActive: boolean,
	) {
		setFeatureAccessBusy({ id: feature.id, action: "active" });
		try {
			await fetchActivityJson(
				`/api/admin/tracker/features/${encodeURIComponent(feature.id)}/active`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({ isActive }),
				},
			);
			setAdminStatus(
				`${feature.title} is ${isActive ? "enabled" : "disabled"}.`,
			);
			await loadFeatureVisibility();
			await loadNotions(true);
		} catch (cause) {
			showError(cause, "Couldn't update feature availability");
		} finally {
			setFeatureAccessBusy(null);
		}
	}

	function beginFeatureEdit(feature: FeatureVisibility) {
		setFeatureEditId(feature.id);
		setFeatureEditTitle(feature.title);
		setFeatureEditDescription(feature.description ?? "");
		setFeatureEditDate(feature.discordReleaseDate ?? "");
	}

	async function saveFeatureMetadata(event: React.FormEvent) {
		event.preventDefault();
		if (!featureEditId) return;
		setFeatureEditBusy(true);
		try {
			await fetchActivityJson(
				`/api/admin/tracker/features/${encodeURIComponent(featureEditId)}`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						title: featureEditTitle.trim(),
						description: featureEditDescription.trim() || null,
						discordReleaseDate: featureEditDate || null,
					}),
				},
			);
			setAdminStatus("Feature details updated.");
			setFeatureEditId(null);
			await Promise.all([loadFeatureVisibility(), loadNotions(true)]);
		} catch (cause) {
			showError(cause, "Couldn't update this feature");
		} finally {
			setFeatureEditBusy(false);
		}
	}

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
		if (manageOpen && canManageNotions) void loadFeatureVisibility();
	}, [manageOpen, canManageNotions]);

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
				await loadNotions(false, await getIncomingCustomId(config));
				if (alive) setLiveUpdatesReady(true);
			} catch (cause) {
				if (alive)
					setAuth(
						"Unable to authenticate this Discord Activity.",
						100,
						cause instanceof Error ? cause.message : String(cause),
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
			loadNotions(true),
			manageOpen && canManageNotions ? loadFeatureVisibility(true) : null,
		]);
		return refreshed;
	});

	useEffect(() => {
		if (!liveUpdatesReady) return;
		return subscribeToTrackerUpdates(() => refreshFromTrackerUpdate());
	}, [liveUpdatesReady]);

	async function shareCurrentActivity() {
		if (!currentNotion) return;
		setShareBusy(true);
		try {
			await shareActivityLink(
				currentNotion.customId,
				`Open ${currentNotion.title} in Library Tracking.`,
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
		if (!currentNotion || !kind) return;
		const content = shareChartContent.trim();
		const chart =
			kind === "status" ? statusChart.current : languageChart.current;
		const chartTitle =
			kind === "status" ? "Implementation status" : "Language support";
		setShareChartBusy(kind);
		try {
			const image = await createChartShareImage(
				currentNotion,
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
					`/api/tracking/features/${encodeURIComponent(currentNotion.id)}/share-image`,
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

	function openLibraryEditor(library: Library) {
		setEditLibrary(library);
		const action =
			library.status === "Ready For Release" ? "release" : "pull-request";
		const latestRelease = library.releases?.[0];
		const latestPullRequest =
			library.pullRequests?.find(
				(pullRequest) => pullRequest.state.toLowerCase() === "open",
			) ?? library.pullRequests?.[0];
		setEditAction(action);
		setEditUrl(
			action === "release"
				? (latestRelease?.url ?? "")
				: (latestPullRequest?.url ?? ""),
		);
		setEditVersion(library.version ?? latestRelease?.version ?? "");
		setEditManualStatus(library.status);
		setEditCommitUrl(library.commitUrl ?? "");
		setEditRepositoryUrl(library.repositoryUrl ?? "");
	}
	function selectLibraryEditAction(
		action: "pull-request" | "release" | "manual" | "repository",
	) {
		setEditAction(action);
		if (!editLibrary) return;
		const latestRelease = editLibrary.releases?.[0];
		const latestPullRequest =
			editLibrary.pullRequests?.find(
				(pullRequest) => pullRequest.state.toLowerCase() === "open",
			) ?? editLibrary.pullRequests?.[0];
		if (action === "release") {
			setEditVersion(editLibrary.version ?? latestRelease?.version ?? "");
			setEditUrl(latestRelease?.url ?? "");
		} else if (action === "pull-request") {
			setEditUrl(latestPullRequest?.url ?? "");
		} else if (action === "manual") {
			setEditVersion(editLibrary.version ?? latestRelease?.version ?? "");
			setEditCommitUrl(editLibrary.commitUrl ?? "");
		} else {
			setEditRepositoryUrl(editLibrary.repositoryUrl ?? "");
		}
	}
	async function submitLibraryEdit(event: React.FormEvent) {
		event.preventDefault();
		if (!editLibrary || !currentNotion) return;
		setEditLibraryBusy(true);
		try {
			const path =
				editAction === "repository"
					? "repository"
					: editAction === "manual"
						? "manual"
						: editAction === "release"
							? "release"
							: "pull-requests";
			const body =
				editAction === "repository"
					? { repositoryUrl: editRepositoryUrl.trim() || null }
					: editAction === "manual"
						? {
								status: editManualStatus,
								version:
									editManualStatus === "Released"
										? editVersion.trim()
										: null,
								commitUrl: editCommitUrl.trim() || null,
							}
						: editAction === "release"
							? {
									version: editVersion.trim(),
									releaseUrl: editUrl.trim() || null,
								}
							: { url: editUrl.trim() };
			await fetchActivityJson<void>(
				`/api/tracking/implementations/${encodeURIComponent(editLibrary.id)}/${path}`,
				{
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify(body),
				},
			);
			setEditLibrary(null);
			await loadNotions(true);
		} catch (cause) {
			showError(cause, "Couldn't update this library");
		} finally {
			setEditLibraryBusy(false);
		}
	}

	const viewer = session?.user;
	const canEditLibrary = (library: Library) =>
		!!viewer &&
		["Admin", "Library Developer", "Employee"].includes(viewer.type) &&
		(viewer.type !== "Library Developer" ||
			!!viewer.libraries?.includes(library.name));
	const counts = new Map(
		(currentNotion?.statusCounts ?? []).map((item) => [
			item.name,
			item.count,
		]),
	);
	const total = (currentNotion?.statusCounts ?? []).reduce(
		(sum, item) => sum + item.count,
		0,
	);
	const getPendingLibraries = (notionId: string) =>
		pendingWorkByFeature[notionId] ?? [];
	const visibleNotions = notions.filter((notion) =>
		notion.name
			.toLocaleLowerCase()
			.includes(sidebarSearch.trim().toLocaleLowerCase()),
	);
	const visibleAdminFeatures = featureVisibility.filter((feature) =>
		feature.title
			.toLocaleLowerCase()
			.includes(adminFeatureSearch.trim().toLocaleLowerCase()),
	);

	return (
		<div className="activity-shell">
			{!session ? (
				<section
					className={`auth-card ${authFailed ? "auth-card-error" : ""}`}
				>
					<div className="brand-mark">
						<img src="discord.png" alt="" />
					</div>
					<Heading level={1}>Library Development Tracking</Heading>
					<p>
						{authFailed
							? "Unable to authenticate this Discord Activity."
							: authMessage}
					</p>
					<ProgressBar
						value={authProgress}
						aria-label="Activity authentication"
					/>
					{authDetail && <p className="auth-detail">{authDetail}</p>}
				</section>
			) : (
				<>
					<aside
						className={`sidebar ${sidebarExpanded ? "sidebar-expanded" : ""}`}
					>
						<header className="sidebar-header">
							<div className="brand-mark small">
								<img src="discord.png" alt="" />
							</div>
							<div>
								<strong>Library Tracking</strong>
								<span>Discord Libraries</span>
							</div>
						</header>
						<div className="sidebar-heading">
							<span>Features</span>
							<div className="sidebar-tools">
								<Button
									text="Refresh"
									variant="secondary"
									size="sm"
									loading={refreshing}
									onClick={() =>
										void loadNotions(true, undefined, false)
									}
								/>
								{canManageNotions && (
									<Button
										text="Admin"
										size="sm"
										variant="secondary"
										onClick={() => setManageOpen(true)}
									/>
								)}
							</div>
						</div>
						<label className="sidebar-search">
							<span>Search features</span>
							<input
								type="search"
								value={sidebarSearch}
								placeholder="Search features"
								aria-label="Search tracked features"
								onChange={(event) =>
									setSidebarSearch(event.currentTarget.value)
								}
							/>
						</label>
						<nav
							id="tracked-feature-list"
							className="notion-list"
							aria-label="Tracked features"
						>
							{loadingNotions && !notions.length ? (
								<div className="loading-copy">
									Loading trackers…
								</div>
							) : visibleNotions.length ? (
								visibleNotions.map((notion) => {
									const pendingLibraries =
										getPendingLibraries(notion.id);
									const pendingLabel = pendingLibraries.length
										? `${pendingLibraries.length} of your libraries still need work: ${pendingLibraries.join(", ")}`
										: null;

									return (
										<button
											type="button"
											key={notion.id}
											className={`notion-item ${notion.id === selectedId ? "selected" : ""}`}
											aria-label={`Select ${notion.name}${pendingLabel ? `. ${pendingLabel}` : ""}`}
											title={pendingLabel ?? undefined}
											aria-current={
												notion.id === selectedId
													? "page"
													: undefined
											}
											onClick={() =>
												void selectNotion(notion.id)
											}
										>
											<span
												className="notion-icon"
												aria-hidden="true"
											>
												▤
											</span>
											<span className="notion-name">
												{notion.name}
											</span>
											{pendingLibraries.length > 0 && (
												<span
													className="notion-work-badge"
													aria-hidden="true"
												>
													<NumberBadge
														count={
															pendingLibraries.length
														}
														color="#4752c4"
														style={{
															color: "#fff",
														}}
													/>
												</span>
											)}
										</button>
									);
								})
							) : (
								<p className="muted sidebar-empty">
									{notions.length
										? "No features match your search"
										: "No tracked features"}
								</p>
							)}
						</nav>
						<footer className="viewer-card">
							<div className="viewer-identity">
								{viewer && <ViewerAvatar viewer={viewer} />}
								<button
									className="sidebar-toggle"
									type="button"
									aria-controls="tracked-feature-list"
									aria-expanded={sidebarExpanded}
									aria-label={
										sidebarExpanded
											? "Collapse feature sidebar"
											: "Expand feature sidebar"
									}
									onClick={() =>
										setSidebarExpanded(
											(expanded) => !expanded,
										)
									}
								>
									<span aria-hidden="true">
										{sidebarExpanded ? "‹" : "›"}
									</span>
								</button>
							</div>
							<div className="viewer-copy">
								<strong>
									{viewer?.displayName?.trim() ||
										viewer?.username}
								</strong>
								<span>
									{session.localDev
										? `Local development • @${viewer?.username}`
										: `@${viewer?.username}`}
								</span>
								<span>
									Access:{" "}
									{session.localDev
										? "Admin"
										: (viewer?.type ?? "External")}
								</span>
								<span>
									Libraries:{" "}
									{session.localDev ||
									viewer?.type === "Admin" ||
									viewer?.type === "Employee"
										? "All"
										: viewer?.libraries
												?.filter(
													(library) =>
														library &&
														library !== "undefined",
												)
												.join(", ") || "None"}
								</span>
							</div>
						</footer>
					</aside>
					<main className="main-content" ref={mainContentRef}>
						{error && (
							<div className="error-banner" role="alert">
								<div>
									<strong>{error.title}</strong>
									<span>{error.message}</span>
								</div>
								<button
									type="button"
									aria-label="Dismiss error"
									onClick={clearError}
								>
									×
								</button>
							</div>
						)}
						{loadingDetails && (
							<section
								className="dashboard-skeleton"
								role="status"
								aria-label="Loading tracker details"
							>
								<header className="dashboard-skeleton-header">
									<span className="skeleton-block skeleton-page-icon" />
									<div className="dashboard-skeleton-title">
										<span className="skeleton-block skeleton-eyebrow" />
										<span className="skeleton-block skeleton-title" />
										<span className="skeleton-block skeleton-description" />
									</div>
									<div className="dashboard-skeleton-actions">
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
								<div className="dashboard-skeleton-charts">
									<div className="dashboard-skeleton-surface">
										<div className="dashboard-skeleton-surface-heading">
											<span className="skeleton-block" />
											<span className="skeleton-block" />
										</div>
										<div className="dashboard-skeleton-donut">
											<span className="skeleton-block" />
										</div>
									</div>
									<div className="dashboard-skeleton-surface">
										<div className="dashboard-skeleton-surface-heading">
											<span className="skeleton-block" />
											<span className="skeleton-block" />
										</div>
										<div className="dashboard-skeleton-bars">
											{[
												34, 56, 72, 48, 88, 62, 42, 80,
											].map((height, index) => (
												<span
													className="skeleton-block"
													key={index}
													style={{
														height: `${height}%`,
													}}
												/>
											))}
										</div>
									</div>
								</div>
								<div className="dashboard-skeleton-surface dashboard-skeleton-table">
									<div className="dashboard-skeleton-surface-heading">
										<span className="skeleton-block" />
										<span className="skeleton-block" />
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
											{Array.from(
												{ length: 5 },
												(_, column) => (
													<span
														className="skeleton-block"
														key={column}
													/>
												),
											)}
										</div>
									))}
								</div>
							</section>
						)}
						{!currentNotion && !loadingDetails && (
							<section className="welcome-panel">
								<span className="welcome-icon">▤</span>
								<Heading level={1}>
									{notions.length
										? "Select a tracked feature"
										: "No trackers available"}
								</Heading>
								<p>
									{notions.length
										? "Choose a feature from the sidebar to view its implementation progress."
										: "No features have been imported yet."}
								</p>
							</section>
						)}
						{currentNotion && (
							<>
								<header className="page-header">
									<div className="page-title">
										<span className="page-icon">
											{currentNotion.icon || "📄"}
										</span>
										<div>
											<span className="eyebrow">
												Implementation tracking
											</span>
											<Heading level={1}>
												{currentNotion.title}
											</Heading>
											<p>
												{currentNotion.description ||
													"No description is available for this feature."}
											</p>
										</div>
									</div>
									<div className="page-actions">
										<span className="sync-state">
											<i />
											{currentNotion.lastEditedAt
												? `Updated ${new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" }).format(new Date(currentNotion.lastEditedAt))}`
												: "Loaded from database"}
										</span>
										<Button
											text="Open public page"
											variant="secondary"
											disabled={
												!currentNotion.publicPageUrl
											}
											onClick={() =>
												currentNotion.publicPageUrl &&
												void openActivityLink(
													currentNotion.publicPageUrl,
												)
											}
										/>
										<Button
											text="Invite Page"
											variant="secondary"
											loading={shareBusy}
											disabled={!currentNotion.customId}
											onClick={() =>
												void shareCurrentActivity()
											}
										/>
									</div>
								</header>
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
											<strong>
												{counts.get(status) ?? 0}
											</strong>
											<small>
												{total
													? `${Math.round(((counts.get(status) ?? 0) / total) * 100)}%`
													: "0%"}
											</small>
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
													Implementation status
												</Heading>
												<p>
													Current progress across
													tracked libraries
												</p>
											</div>
											<Button
												text="Share"
												size="sm"
												variant="secondary"
												loading={
													shareChartBusy === "status"
												}
												onClick={() =>
													openShareChartDialog(
														"status",
													)
												}
											/>
										</header>
										<div className="chart-canvas doughnut">
											<StatusChart
												kind="doughnut"
												notion={currentNotion}
												onReady={(chart) => {
													statusChart.current = chart;
												}}
											/>
										</div>
									</article>
									<article className="surface chart-panel">
										<header className="surface-heading">
											<div>
												<Heading level={2}>
													Language support
												</Heading>
												<p>
													Implementation status
													grouped by language
												</p>
											</div>
											<Button
												text="Share"
												size="sm"
												variant="secondary"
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
												notion={currentNotion}
												onReady={(chart) => {
													languageChart.current =
														chart;
												}}
											/>
										</div>
									</article>
								</section>
								<section className="surface libraries-panel">
									<header className="surface-heading">
										<div>
											<Heading level={2}>
												Libraries
											</Heading>
											<p>
												Implementation state for this
												feature
											</p>
										</div>
										<Badge
											type={{
												text: `${currentNotion.libraries.length} ${currentNotion.libraries.length === 1 ? "library" : "libraries"}`,
											}}
										/>
									</header>
									<div className="table-wrap">
										<Table stickyHeader>
											<TableHeader>
												<TableRow>
													<TableColumn>
														Library
													</TableColumn>
													<TableColumn>
														Language
													</TableColumn>
													<TableColumn>
														Status
													</TableColumn>
													<TableColumn>
														Version
													</TableColumn>
													<TableColumn>
														Implementation
													</TableColumn>
													<TableColumn>
														Actions
													</TableColumn>
												</TableRow>
											</TableHeader>
											<TableBody>
												{currentNotion.libraries.map(
													(library) => (
														<TableRow
															key={library.name}
														>
															<TableCell>
																<div className="library-cell">
																	{library.repositoryUrl &&
																	isGitHubRepositoryUrl(
																		library.repositoryUrl,
																	) ? (
																		<button
																			className="library-repository-link"
																			type="button"
																			aria-label={`Open ${library.name} GitHub repository`}
																			title={`Open ${library.name} on GitHub`}
																			onClick={() =>
																				void openActivityLink(
																					library.repositoryUrl!,
																				)
																			}
																		>
																			<strong>
																				{
																					library.name
																				}
																			</strong>
																		</button>
																	) : (
																		<strong>
																			{
																				library.name
																			}
																		</strong>
																	)}
																	{library.notes && (
																		<LibraryNotes
																			name={
																				library.name
																			}
																			note={
																				library.notes
																			}
																		/>
																	)}
																</div>
															</TableCell>
															<TableCell>
																{
																	library.language
																}
															</TableCell>
															<TableCell>
																<Badge
																	type={{
																		text: library.status,
																	}}
																	variant={
																		library.status ===
																		"Released"
																			? "success"
																			: library.status ===
																				  "In Progress"
																				? "warning"
																				: "secondary"
																	}
																/>
															</TableCell>
															<TableCell>
																<div className="version-cell">
																	{library.version &&
																	library
																		.releases?.[0]
																		?.url ? (
																		<Button
																			text={
																				library.version
																			}
																			size="sm"
																			variant="secondary"
																			onClick={() =>
																				void openActivityLink(
																					library
																						.releases![0]
																						.url!,
																				)
																			}
																		/>
																	) : (
																		library.version ||
																		"—"
																	)}
																	{(library
																		.releases
																		?.length ??
																		0) >
																		1 && (
																		<ManaTooltip
																			text={library
																				.releases!.map(
																					(
																						release,
																					) =>
																						`${release.version} — ${new Intl.DateTimeFormat(undefined, { dateStyle: "medium" }).format(new Date(release.releasedAt))}`,
																				)
																				.join(
																					"\n",
																				)}
																		>
																			<button
																				className="release-history-trigger"
																				type="button"
																				aria-label={`Release history for ${library.name}`}
																			>
																				History
																			</button>
																		</ManaTooltip>
																	)}
																</div>
															</TableCell>
															<TableCell>
																{library.implementationUrl ? (
																	<Button
																		text="Open"
																		size="sm"
																		variant="secondary"
																		onClick={() =>
																			void openActivityLink(
																				library.implementationUrl!,
																			)
																		}
																	/>
																) : (
																	"—"
																)}
															</TableCell>
															<TableCell>
																{canEditLibrary(
																	library,
																) ? (
																	<div className="library-action-group">
																		<Button
																			text="Edit"
																			size="sm"
																			onClick={() =>
																				openLibraryEditor(
																					library,
																				)
																			}
																		/>
																		<Button
																			text="History"
																			size="sm"
																			variant="secondary"
																			onClick={() =>
																				void openLibraryAudit(
																					library,
																				)
																			}
																		/>
																	</div>
																) : (
																	"—"
																)}
															</TableCell>
														</TableRow>
													),
												)}
											</TableBody>
										</Table>
									</div>
								</section>
							</>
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
					subtitle={`${shareChartDialogKind === "status" ? "Implementation status" : "Language support"} · ${currentNotion?.title ?? ""}`}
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

			<Modal
				open={auditLibrary !== null}
				onClose={() => setAuditLibrary(null)}
				size="lg"
			>
				<ModalHeader
					title="Implementation history"
					subtitle={auditLibrary?.name ?? ""}
				/>
				<ModalBody>
					<div className="audit-list" aria-live="polite">
						{auditLoading ? (
							<p className="muted">Loading history…</p>
						) : auditEntries.length ? (
							auditEntries.map((entry, index) => (
								<article
									className="audit-entry"
									key={`${entry.occurredAt}-${index}`}
								>
									<div className="audit-entry-heading">
										<strong>{entry.summary}</strong>
										<time dateTime={entry.occurredAt}>
											{new Intl.DateTimeFormat(
												undefined,
												{
													dateStyle: "medium",
													timeStyle: "short",
												},
											).format(
												new Date(entry.occurredAt),
											)}
										</time>
									</div>
									{entry.actorDiscordUserId ? (
										<button
											className="audit-actor"
											type="button"
											aria-label={`Open ${entry.actorName || `Discord user ${entry.actorDiscordUserId}`} profile`}
											onClick={(event) => {
												const bounds =
													event.currentTarget.getBoundingClientRect();
												void openActivityUserPopout(
													entry.actorDiscordUserId!,
													Math.round(
														bounds.left +
															bounds.width / 2,
													),
													Math.round(bounds.bottom),
												).catch((cause) =>
													showError(
														cause,
														"Couldn't open this Discord profile",
													),
												);
											}}
										>
											{entry.actorAvatarUrl ? (
												<img
													src={entry.actorAvatarUrl}
													alt=""
													className="audit-actor-avatar"
												/>
											) : (
												<span
													className="audit-actor-avatar-fallback"
													aria-hidden="true"
												>
													{(entry.actorName || "?")
														.slice(0, 1)
														.toUpperCase()}
												</span>
											)}
											<span>
												{entry.actorName ||
													`Discord user ${entry.actorDiscordUserId}`}
											</span>
											<span className="audit-actor-hint">
												View profile ↗
											</span>
										</button>
									) : (
										<p>
											{entry.actorName ||
												(entry.source === "github"
													? "GitHub automation"
													: "System")}
										</p>
									)}
									{(entry.previousValue ||
										entry.newValue) && (
										<div className="audit-values">
											<span>
												{entry.previousValue || "—"}
											</span>
											<span aria-hidden="true">→</span>
											<span>{entry.newValue || "—"}</span>
										</div>
									)}
								</article>
							))
						) : (
							<p className="muted">
								No changes have been recorded for this
								implementation yet.
							</p>
						)}
					</div>
				</ModalBody>
			</Modal>

			<Modal
				open={!!editLibrary}
				onClose={() => !editLibraryBusy && setEditLibrary(null)}
				size="md"
			>
				<ModalHeader
					title={
						editAction === "repository"
							? "Update library repository"
							: editAction === "manual"
								? "Update manually"
								: editAction === "release"
									? "Record release"
									: "Track a pull request"
					}
					subtitle={editLibrary?.name}
				/>
				<ModalBody>
					{editLibrary && (
						<form
							id="library-edit-form"
							onSubmit={(event) => void submitLibraryEdit(event)}
							className="form-stack"
						>
							<div
								className="edit-mode-switch"
								role="group"
								aria-label="Tracking mode"
							>
								<Button
									text="Track PR"
									size="sm"
									variant={
										editAction === "pull-request"
											? "primary"
											: "secondary"
									}
									type="button"
									onClick={() =>
										selectLibraryEditAction("pull-request")
									}
								/>
								<Button
									text="Manual status"
									size="sm"
									variant={
										editAction === "manual"
											? "primary"
											: "secondary"
									}
									type="button"
									onClick={() =>
										selectLibraryEditAction("manual")
									}
								/>
								<Button
									text="Repository"
									size="sm"
									variant={
										editAction === "repository"
											? "primary"
											: "secondary"
									}
									type="button"
									onClick={() =>
										selectLibraryEditAction("repository")
									}
								/>
								{editLibrary.status === "Ready For Release" && (
									<Button
										text="Record release"
										size="sm"
										variant={
											editAction === "release"
												? "primary"
												: "secondary"
										}
										type="button"
										onClick={() =>
											selectLibraryEditAction("release")
										}
									/>
								)}
							</div>
							{editAction === "repository" ? (
								<>
									<p className="manual-mode-hint">
										This link is shared by this library
										across every tracked feature. Leave it
										empty to remove the link.
									</p>
									<TextInput
										label="GitHub repository URL"
										type="url"
										value={editRepositoryUrl}
										onChange={setEditRepositoryUrl}
										placeholder="https://github.com/owner/repository"
									/>
								</>
							) : editAction === "release" ? (
								<>
									<TextInput
										label="Released version"
										maxLength={100}
										value={editVersion}
										onChange={setEditVersion}
										required
									/>
									<TextInput
										label="Release URL (optional)"
										type="url"
										value={editUrl}
										onChange={setEditUrl}
									/>
								</>
							) : editAction === "manual" ? (
								<>
									<p className="manual-mode-hint">
										Manual status is never changed by GitHub
										polling. Add a commit link as evidence
										if you have one.
									</p>
									<div
										className="manual-status-picker"
										role="group"
										aria-label="Implementation status"
									>
										{statuses.map((status) => (
											<button
												key={status}
												type="button"
												aria-pressed={
													editManualStatus === status
												}
												onClick={() =>
													setEditManualStatus(status)
												}
											>
												{status}
											</button>
										))}
									</div>
									{editManualStatus === "Released" && (
										<TextInput
											label="Released version"
											maxLength={100}
											value={editVersion}
											onChange={setEditVersion}
											required
										/>
									)}
									<TextInput
										label="Commit URL (optional)"
										type="url"
										value={editCommitUrl}
										onChange={setEditCommitUrl}
										placeholder="https://github.com/owner/repository/commit/sha"
									/>
								</>
							) : (
								<TextInput
									label="GitHub pull request URL"
									type="url"
									value={editUrl}
									onChange={setEditUrl}
									placeholder="https://github.com/owner/repository/pull/123"
									required
								/>
							)}
						</form>
					)}
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: editLibraryBusy,
							onClick: () => setEditLibrary(null),
						},
						{
							text:
								editAction === "repository"
									? "Save repository URL"
									: editAction === "manual"
										? "Save manual status"
										: editAction === "release"
											? "Record release"
											: "Add pull request",
							variant: "primary",
							loading: editLibraryBusy,
							onClick: () =>
								(
									document.getElementById(
										"library-edit-form",
									) as HTMLFormElement | null
								)?.requestSubmit(),
						},
					]}
				/>
			</Modal>

			<Modal
				open={manageOpen}
				onClose={() => setManageOpen(false)}
				size="lg"
				className="manage-modal"
			>
				<ModalHeader
					title="Tracker administration"
					subtitle="Library Implementation Trackers"
				/>
				<ModalBody>
					<div className="manage-content">
						<section>
							<Heading level={3}>Create a feature</Heading>
							<form
								className="form-stack"
								onSubmit={(event) => void createFeature(event)}
							>
								<TextInput
									label="Title"
									maxLength={200}
									required
									value={newFeatureTitle}
									onChange={setNewFeatureTitle}
								/>
								<TextArea
									label="Description (optional)"
									rows={3}
									maxLength={5000}
									value={newFeatureDescription}
									onChange={setNewFeatureDescription}
								/>
								<Button
									text="Create feature"
									type="submit"
									loading={createFeatureBusy}
									disabled={!newFeatureTitle.trim()}
								/>
							</form>
						</section>
						<section>
							<div className="admin-list-heading">
								<div>
									<Heading level={3}>Feature access</Heading>
									<p>
										Enable or disable features in Activity,
										and control which enabled features
										appear in the public catalogue.
									</p>
								</div>
								<div className="admin-list-tools">
									<input
										className="admin-feature-search"
										type="search"
										value={adminFeatureSearch}
										placeholder="Search features"
										aria-label="Search feature access settings"
										onChange={(event) =>
											setAdminFeatureSearch(
												event.currentTarget.value,
											)
										}
									/>
									<Button
										text="Refresh"
										size="sm"
										variant="secondary"
										loading={publicationLoading}
										onClick={() =>
											void loadFeatureVisibility()
										}
									/>
								</div>
							</div>
							<div className="publication-list">
								{visibleAdminFeatures.map((feature) => (
									<div
										className="publication-row"
										key={feature.id}
									>
										<div className="publication-title">
											<strong>{feature.title}</strong>
											<span>
												{feature.isActive
													? "Enabled"
													: "Disabled"}{" "}
												·{" "}
												{feature.isPublic
													? "Public"
													: "Private"}
											</span>
										</div>
										<div className="feature-access-actions">
											<Button
												text={
													featureEditId === feature.id
														? "Cancel edit"
														: "Edit"
												}
												size="sm"
												variant="secondary"
												disabled={
													featureAccessBusy !==
														null || featureEditBusy
												}
												onClick={() =>
													featureEditId === feature.id
														? setFeatureEditId(null)
														: beginFeatureEdit(
																feature,
															)
												}
											/>
											<Button
												text={
													feature.isActive
														? "Disable"
														: "Enable"
												}
												size="sm"
												variant={
													feature.isActive
														? "secondary"
														: "primary"
												}
												loading={
													featureAccessBusy?.id ===
														feature.id &&
													featureAccessBusy.action ===
														"active"
												}
												disabled={
													featureAccessBusy !== null
												}
												onClick={() =>
													void setFeatureActive(
														feature,
														!feature.isActive,
													)
												}
											/>
											<Button
												text={
													feature.isPublic
														? "Make private"
														: "Make public"
												}
												size="sm"
												variant={
													feature.isPublic
														? "secondary"
														: "primary"
												}
												loading={
													featureAccessBusy?.id ===
														feature.id &&
													featureAccessBusy.action ===
														"public"
												}
												disabled={
													featureAccessBusy !== null
												}
												onClick={() =>
													void setFeaturePublic(
														feature,
														!feature.isPublic,
													)
												}
											/>
										</div>
										{featureEditId === feature.id && (
											<form
												className="feature-edit-form"
												onSubmit={(event) =>
													void saveFeatureMetadata(
														event,
													)
												}
											>
												<TextInput
													label="Title"
													maxLength={200}
													required
													value={featureEditTitle}
													onChange={
														setFeatureEditTitle
													}
												/>
												<TextArea
													label="Description"
													rows={3}
													maxLength={5000}
													value={
														featureEditDescription
													}
													onChange={
														setFeatureEditDescription
													}
												/>
												<label className="native-field">
													<span>
														Discord release date
														(optional)
													</span>
													<input
														type="date"
														value={featureEditDate}
														onChange={(event) =>
															setFeatureEditDate(
																event
																	.currentTarget
																	.value,
															)
														}
													/>
												</label>
												<div className="feature-edit-actions">
													<Button
														text="Cancel"
														type="button"
														size="sm"
														variant="secondary"
														disabled={
															featureEditBusy
														}
														onClick={() =>
															setFeatureEditId(
																null,
															)
														}
													/>
													<Button
														text="Save changes"
														size="sm"
														type="submit"
														loading={
															featureEditBusy
														}
														disabled={
															!featureEditTitle.trim()
														}
													/>
												</div>
											</form>
										)}
									</div>
								))}
								{visibleAdminFeatures.length === 0 && (
									<p className="muted">
										{publicationLoading
											? "Loading features…"
											: featureVisibility.length
												? "No features match your search."
												: "No features yet."}
									</p>
								)}
							</div>
						</section>
						{featureVisibilityLoaded &&
							featureVisibility.length === 0 && (
								<section>
									<Heading level={3}>
										Import existing tracker data
									</Heading>
									<p>
										This one-time import copies the
										configured Notion pages into PostgreSQL.
										It only runs while the database is empty
										and commits all records together.
									</p>
									<Button
										text="Import from Notion"
										loading={importBusy}
										disabled={publicationLoading}
										onClick={() =>
											void importExistingNotions()
										}
									/>
								</section>
							)}
						{adminStatus && (
							<p
								className="admin-status"
								role="status"
								aria-live="polite"
							>
								{adminStatus}
							</p>
						)}
					</div>
				</ModalBody>
			</Modal>
		</div>
	);
}

function ViewerAvatar({ viewer }: { viewer: ViewerIdentity }) {
	const [failed, setFailed] = useState(false);
	const name = viewer.displayName?.trim() || viewer.username;
	if (!viewer.avatarHash || failed)
		return (
			<div className="avatar avatar-fallback">
				{Array.from(name)[0]?.toUpperCase() || "?"}
			</div>
		);
	const extension = viewer.avatarHash.startsWith("a_") ? "gif" : "webp";
	return (
		<button
			className="audit-actor"
			type="button"
			aria-label={`Open ${name || `Discord user ${viewer.id}`} profile`}
			onClick={(event) => {
				const bounds = event.currentTarget.getBoundingClientRect();
				void openActivityUserPopout(
					viewer.id!,
					Math.round(bounds.left + bounds.width / 2),
					Math.round(bounds.bottom),
				).catch((cause) =>
					showError(cause, "Couldn't open this Discord profile"),
				);
			}}
		>
			<img
				className="avatar"
				src={`https://cdn.discordapp.com/avatars/${encodeURIComponent(viewer.id)}/${viewer.avatarHash}.${extension}?size=128`}
				alt={`${name}'s avatar`}
				onError={() => setFailed(true)}
			/>
		</button>
	);
}

function LibraryNotes({ name, note }: { name: string; note: string }) {
	const triggerRef = useRef<HTMLButtonElement>(null);
	const [open, setOpen] = useState(false);
	return (
		<>
			<ManaTooltip text="View notes" position="top">
				<button
					ref={triggerRef}
					className="note-trigger"
					type="button"
					aria-label={`View notes for ${name}`}
					aria-expanded={open}
					onClick={() => setOpen((current) => !current)}
				>
					i
				</button>
			</ManaTooltip>
			<Popover
				targetElementRef={triggerRef}
				shouldShow={open}
				onRequestClose={() => setOpen(false)}
				position="top"
				align="start"
				title={`Notes · ${name}`}
				body={<span className="note-popover-body">{note}</span>}
				aria-label={`Notes for ${name}`}
			/>
		</>
	);
}

function AdminRow({
	notion,
	onEdit,
	onToggle,
}: {
	notion: AdminNotion;
	onEdit: () => void;
	onToggle: () => Promise<void>;
}) {
	const [busy, setBusy] = useState(false);
	return (
		<div className="admin-row">
			<div className="admin-row-copy">
				<strong>{notion.name}</strong>
				<small>{notion.id}</small>
			</div>
			<div className="admin-row-actions">
				<Button
					text="Edit"
					variant="secondary"
					size="sm"
					onClick={onEdit}
				/>
				<Button
					text={notion.enabled ? "Disable" : "Enable"}
					variant={notion.enabled ? "secondary" : "primary"}
					size="sm"
					loading={busy}
					onClick={async () => {
						setBusy(true);
						try {
							await onToggle();
						} finally {
							setBusy(false);
						}
					}}
				/>
			</div>
		</div>
	);
}

async function fileToDataUrl(file: File) {
	return new Promise<string>((resolve, reject) => {
		const reader = new FileReader();
		reader.onload = () => {
			if (typeof reader.result === "string") resolve(reader.result);
			else reject(new Error("The chart image could not be read."));
		};
		reader.onerror = () =>
			reject(
				reader.error ?? new Error("The chart image could not be read."),
			);
		reader.readAsDataURL(file);
	});
}

async function createChartShareImage(
	notion: NotionDetails,
	chart: Chart | null,
	chartTitle: string,
) {
	const canvas = document.createElement("canvas");
	canvas.width = 1600;
	canvas.height = 900;
	const context = canvas.getContext("2d");
	if (!context || !chart?.canvas)
		throw new Error("The chart is not ready to share.");
	context.fillStyle = "#313338";
	context.fillRect(0, 0, canvas.width, canvas.height);
	context.fillStyle = "#2b2d31";
	context.fillRect(48, 48, canvas.width - 96, canvas.height - 96);
	context.strokeStyle = "rgba(255, 255, 255, 0.12)";
	context.lineWidth = 2;
	context.strokeRect(48, 48, canvas.width - 96, canvas.height - 96);
	context.font = '600 28px "gg sans", "Noto Sans", sans-serif';
	context.fillStyle = "#949ba4";
	context.fillText("LIBRARY DEVELOPMENT TRACKING", 100, 120);
	context.font = '700 48px "gg sans", "Noto Sans", sans-serif';
	context.fillStyle = "#f2f3f5";
	context.fillText(
		`${notion.icon || "📄"} ${truncateText(notion.title, 48)}`,
		100,
		190,
	);
	context.font = '400 28px "gg sans", "Noto Sans", sans-serif';
	context.fillStyle = "#b5bac1";
	const descriptionBottom = drawWrappedText(
		context,
		notion.description || "Read-only implementation statistics.",
		100,
		240,
		1350,
		38,
		2,
	);
	context.font = '600 30px "gg sans", "Noto Sans", sans-serif';
	context.fillStyle = "#f2f3f5";
	context.fillText(chartTitle, 100, Math.max(descriptionBottom + 62, 350));
	const chartTop = Math.max(descriptionBottom + 92, 390),
		chartHeight = canvas.height - chartTop - 90,
		chartLeft = 90,
		chartWidth = canvas.width - chartLeft * 2;
	context.fillStyle = "#232428";
	context.fillRect(chartLeft, chartTop - 25, chartWidth, chartHeight + 35);
	drawImageContained(
		context,
		chart.canvas,
		chartLeft + 16,
		chartTop - 10,
		chartWidth - 32,
		chartHeight,
	);
	const blob = await new Promise<Blob>((resolve, reject) =>
		canvas.toBlob(
			(value) =>
				value
					? resolve(value)
					: reject(
							new Error("The chart image could not be created."),
						),
			"image/png",
		),
	);
	return new File(
		[blob],
		`${notion.id}-${chartTitle.toLowerCase().replaceAll(" ", "-")}.png`,
		{ type: "image/png" },
	);
}
function drawImageContained(
	context: CanvasRenderingContext2D,
	image: CanvasImageSource & { width: number; height: number },
	x: number,
	y: number,
	maximumWidth: number,
	maximumHeight: number,
) {
	const scale = Math.min(
			maximumWidth / image.width,
			maximumHeight / image.height,
		),
		width = Math.round(image.width * scale),
		height = Math.round(image.height * scale);
	context.drawImage(
		image,
		x + Math.round((maximumWidth - width) / 2),
		y + Math.round((maximumHeight - height) / 2),
		width,
		height,
	);
}
function drawWrappedText(
	context: CanvasRenderingContext2D,
	text: string,
	x: number,
	y: number,
	maximumWidth: number,
	lineHeight: number,
	maximumLines: number,
) {
	const words = text.trim().split(/\s+/);
	let line = "",
		lineCount = 0;
	for (const word of words) {
		const nextLine = line ? `${line} ${word}` : word;
		if (context.measureText(nextLine).width <= maximumWidth || !line) {
			line = nextLine;
			continue;
		}
		context.fillText(line, x, y + lineCount * lineHeight);
		lineCount++;
		if (lineCount === maximumLines) return y + lineCount * lineHeight;
		line = word;
	}
	if (line && lineCount < maximumLines) {
		context.fillText(line, x, y + lineCount * lineHeight);
		lineCount++;
	}
	return y + lineCount * lineHeight;
}
function truncateText(value: string, maximumLength: number) {
	return value.length <= maximumLength
		? value
		: `${value.slice(0, Math.max(1, maximumLength - 1)).trimEnd()}…`;
}

const root = document.getElementById("root");
if (!root) throw new Error("Missing React root element.");
createRoot(root).render(<App />);
