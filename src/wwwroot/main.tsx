import { useEffect, useEffectEvent, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import {
	Badge,
	BasePopover,
	Button,
	Checkbox,
	ExternalLinkIcon,
	Heading,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	NumberBadge,
	ProgressBar,
	Popover,
	RadioGroup,
	Select,
	Table,
	TableBody,
	TableCell,
	TableColumn,
	TableHeader,
	TableRow,
	TextArea,
	Text,
	TextInput,
	Tooltip as ManaTooltip,
	type IconComponent,
	type RadioGroupOption,
	IconButton,
	PencilIcon,
	XIcon,
	CheckIcon,
	ButtonGroup,
	Switch,
	DatePicker,
	Chip,
	SearchBar,
	PlusIcon,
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
	manualTracking: boolean;
	releases?: { version: string; url?: string | null; releasedAt: string }[];
	pullRequest?: {
		url: string;
		title?: string | null;
		state: string;
		isDraft: boolean;
		mergedAt?: string | null;
	} | null;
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
const languageIconUrls: Record<string, string> = {
	c: "https://cdn.discordapp.com/emojis/1403420439388094575.webp?size=32",
	"c++": "https://cdn.discordapp.com/emojis/1403420442244546732.webp?size=32",
	"c#": "https://cdn.discordapp.com/emojis/1403420442244546732.webp?size=32",
	dart: "https://cdn.discordapp.com/emojis/1403420445977350207.webp?size=32",
	elixir: "https://cdn.discordapp.com/emojis/1403420448963694602.webp?size=32",
	go: "https://cdn.discordapp.com/emojis/1403420450922696844.webp?size=32",
	java: "https://cdn.discordapp.com/emojis/1403420452843425873.webp?size=32",
	javascript:
		"https://cdn.discordapp.com/emojis/1403420455196692633.webp?size=32",
	kotlin: "https://cdn.discordapp.com/emojis/1403420457432121446.webp?size=32",
	lua: "https://cdn.discordapp.com/emojis/1407859842860847215.webp?size=32",
	php: "https://cdn.discordapp.com/emojis/1407859842860847215.webp?size=32",
	python: "https://cdn.discordapp.com/emojis/1403420466017996911.webp?size=32",
	ruby: "https://cdn.discordapp.com/emojis/1403420468773388379.webp?size=32",
	rust: "https://cdn.discordapp.com/emojis/1403420503007432795.webp?size=32",
	typescript:
		"https://cdn.discordapp.com/emojis/1577162579326017546.webp?size=32",
};
const languageImageIcons = Object.fromEntries(
	Object.entries(languageIconUrls).map(([language, src]) => [
		language,
		(({ size = 20, className }) => (
			<span className={className} aria-hidden="true">
				<img src={src} width={size} height={size} alt="" />
				<ExternalLinkIcon size={16} />
			</span>
		)) as IconComponent,
	]),
) as Record<string, IconComponent>;

const RepositoryLinkIcon: IconComponent = ({ size = 20, className }) => (
	<span className={className} aria-hidden="true">
		<span
			className="library-language-icon-placeholder"
			style={{ width: size, height: size }}
		/>
		<ExternalLinkIcon size={16} />
	</span>
);
function getLanguageIcon(language: string): IconComponent {
	return (
		languageImageIcons[language.trim().toLowerCase()] ?? RepositoryLinkIcon
	);
}
const librarySortCollator = new Intl.Collator(undefined, {
	sensitivity: "base",
	numeric: true,
});
type LibrarySortOption =
	| "name-ascending"
	| "name-descending"
	| "language-ascending"
	| "language-descending"
	| "status-ascending"
	| "status-descending";
const librarySortOptions: RadioGroupOption[] = [
	{ value: "name-ascending", name: "Library (A–Z)" },
	{ value: "name-descending", name: "Library (Z–A)" },
	{ value: "language-ascending", name: "Language (A–Z)" },
	{ value: "language-descending", name: "Language (Z–A)" },
	{ value: "status-ascending", name: "Status (Not Started first)" },
	{ value: "status-descending", name: "Status (Released first)" },
];
const LibrarySortIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		stroke={color}
		strokeWidth="2"
		strokeLinecap="round"
		strokeLinejoin="round"
		aria-hidden="true"
	>
		<path d="M8 4v16m0 0-3-3m3 3 3-3M16 20V4m0 0-3 3m3-3 3 3" />
	</svg>
);
const ShareImageIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			d="M21.7 7.3a1 1 0 0 1 0 1.4l-5 5a1 1 0 0 1-1.4-1.4L18.58 9H13a7 7 0 0 0-7 7v4a1 1 0 1 1-2 0v-4a9 9 0 0 1 9-9h5.59l-3.3-3.3a1 1 0 0 1 1.42-1.4l5 5Z"
		/>
	</svg>
);
const InviteIcon: IconComponent = ({
	size = 20,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			d="M14.5 8a3 3 0 1 0-2.7-4.3c-.2.4.06.86.44 1.12a5 5 0 0 1 2.14 3.08c.01.06.06.1.12.1ZM16.62 13.17c-.22.29-.65.37-.92.14-.34-.3-.7-.57-1.09-.82-.52-.33-.7-1.05-.47-1.63.11-.27.2-.57.26-.87.11-.54.55-1 1.1-.92 1.6.2 3.04.92 4.15 1.98.3.27-.25.95-.65.95a3 3 0 0 0-2.38 1.17ZM15.19 15.61c.13.16.02.39-.19.39a3 3 0 0 0-1.52 5.59c.2.12.26.41.02.41h-8a.5.5 0 0 1-.5-.5v-2.1c0-.25-.31-.33-.42-.1-.32.67-.67 1.58-.88 2.54a.2.2 0 0 1-.2.16A1.5 1.5 0 0 1 2 20.5a7.5 7.5 0 0 1 13.19-4.89ZM9.5 12a3 3 0 1 0 0-6 3 3 0 0 0 0 6ZM15.5 22Z"
		/>
		<path
			fill={color}
			d="M19 14a1 1 0 0 1 1 1v3h3a1 1 0 0 1 0 2h-3v3a1 1 0 0 1-2 0v-3h-3a1 1 0 1 1 0-2h3v-3a1 1 0 0 1 1-1Z"
		/>
	</svg>
);
const EditIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			d="m13.96 5.46 4.58 4.58a1 1 0 0 0 1.42 0l1.38-1.38a2 2 0 0 0 0-2.82l-3.18-3.18a2 2 0 0 0-2.82 0l-1.38 1.38a1 1 0 0 0 0 1.42ZM2.11 20.16l.73-4.22a3 3 0 0 1 .83-1.61l7.87-7.87a1 1 0 0 1 1.42 0l4.58 4.58a1 1 0 0 1 0 1.42l-7.87 7.87a3 3 0 0 1-1.6.83l-4.23.73a1.5 1.5 0 0 1-1.73-1.73Z"
		/>
	</svg>
);
const RefreshIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			d="M21 2a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-6a1 1 0 1 1 0-2h3.93A8 8 0 0 0 6.97 5.78a1 1 0 0 1-1.26-1.56A9.98 9.98 0 0 1 20 6V3a1 1 0 0 1 1-1ZM3 22a1 1 0 0 1-1-1v-6a1 1 0 0 1 1-1h6a1 1 0 1 1 0 2H5.07a8 8 0 0 0 11.96 2.22 1 1 0 1 1 1.26 1.56A9.99 9.99 0 0 1 4 18v3a1 1 0 0 1-1 1Z"
		></path>
	</svg>
);
const AuditLogIcon: IconComponent = ({
	size = 20,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			fillRule="evenodd"
			d="M4.5 5.04A3 3 0 0 0 2 8v12a3 3 0 0 0 3 3h14a3 3 0 0 0 3-3V8a3 3 0 0 0-2.5-2.96c-.27-.04-.5.18-.5.46V6a3 3 0 0 1-3 3H8a3 3 0 0 1-3-3v-.5c0-.28-.23-.5-.5-.46ZM7 14a1 1 0 0 1 1-1h8a1 1 0 1 1 0 2H8a1 1 0 0 1-1-1Zm0 4a1 1 0 0 1 1-1h5a1 1 0 1 1 0 2H8a1 1 0 0 1-1-1Z"
			clipRule="evenodd"
		/>
		<path
			fill={color}
			d="M7 5a1 1 0 0 1 1-1h1c.55 0 .98-.47 1.24-.96a2 2 0 0 1 3.52 0c.26.49.69.96 1.24.96h1a1 1 0 0 1 1 1v1a1 1 0 0 1-1 1H8a1 1 0 0 1-1-1V5Z"
		/>
	</svg>
);
const PrivateFeatureIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			fillRule="evenodd"
			d="M6 9h1V6a5 5 0 0 1 10 0v3h1a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3v-8a3 3 0 0 1 3-3Zm9-3v3H9V6a3 3 0 1 1 6 0Zm-1 8a2 2 0 0 1-1 1.73V18a1 1 0 1 1-2 0v-2.27A2 2 0 1 1 14 14Z"
			clipRule="evenodd"
		/>
	</svg>
);
const PublicFeatureIcon: IconComponent = ({
	size = 16,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		aria-hidden="true"
	>
		<path
			fill={color}
			fillRule="evenodd"
			d="M23 12a11 11 0 1 1-22 0 11 11 0 0 1 22 0Zm-4.16 5.85A9 9 0 0 0 15 3.52V4a3 3 0 0 1-3 3h-.77c-.13 0-.23.1-.23.23A2.77 2.77 0 0 1 8.23 10c-.13 0-.23.1-.23.23v1.52c0 .14.11.25.25.25H13a3 3 0 0 1 3 3v.77c0 .13.1.23.23.23 1.2 0 2.23.77 2.61 1.85ZM3.18 10.18A9 9 0 0 0 11 20.94v-2.7c0-.14-.1-.24-.23-.24h-.65A2.12 2.12 0 0 1 8 15.88c0-.56-.22-1.1-.62-1.5l-4.2-4.2Z"
			clipRule="evenodd"
		/>
	</svg>
);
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

function parseDateOnly(value: string): Date | null {
	const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
	if (!match) return null;

	const [, yearPart, monthPart, dayPart] = match;
	const year = Number(yearPart);
	const month = Number(monthPart);
	const day = Number(dayPart);
	const date = new Date(year, month - 1, day, 12);
	return date.getFullYear() === year &&
		date.getMonth() === month - 1 &&
		date.getDate() === day
		? date
		: null;
}

function formatDateOnly(date: Date | null): string {
	if (!date) return "";

	const year = String(date.getFullYear()).padStart(4, "0");
	const month = String(date.getMonth() + 1).padStart(2, "0");
	const day = String(date.getDate()).padStart(2, "0");
	return `${year}-${month}-${day}`;
}

function getImplementationLinkUrl(library: Library): string | null {
	return (
		library.pullRequest?.url ??
		library.commitUrl ??
		library.implementationUrl ??
		null
	);
}

function getImplementationLinkLabel(library: Library): string {
	const pullRequestUrl =
		library.pullRequest?.url ?? library.implementationUrl;
	if (pullRequestUrl) {
		try {
			const pullRequestNumber = new URL(pullRequestUrl).pathname.match(
				/\/pull\/(\d+)(?:\/|$)/i,
			)?.[1];
			if (pullRequestNumber) return `#${pullRequestNumber}`;
		} catch {
			// Use the generic label for references that aren't absolute URLs.
		}
	}

	const commitUrl = library.commitUrl ?? library.implementationUrl;
	if (commitUrl) {
		try {
			const pathSegments = new URL(commitUrl).pathname
				.split("/")
				.filter(Boolean);
			const commitSegmentIndex = pathSegments.findIndex((segment) =>
				["commit", "commits"].includes(segment.toLowerCase()),
			);
			const commitSha =
				commitSegmentIndex >= 0
					? pathSegments[commitSegmentIndex + 1]
					: null;
			if (commitSha && /^[a-f\d]{7,40}$/i.test(commitSha)) {
				return `${commitSha.slice(0, 7)}`;
			}
		} catch {
			// Use the generic label for references that aren't absolute URLs.
		}
	}

	return "Open";
}

function ImplementationLinkButton({ library }: { library: Library }) {
	const url = getImplementationLinkUrl(library);
	if (!url) return <>—</>;

	const label = getImplementationLinkLabel(library);
	return (
		<Button
			text={label}
			minWidth={124}
			icon={ExternalLinkIcon}
			iconPosition="end"
			variant="secondary"
			aria-label={`Open implementation reference ${label}`}
			onClick={() => void openActivityLink(url)}
		/>
	);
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
	const [librarySort, setLibrarySort] =
		useState<LibrarySortOption>("name-ascending");
	const [librarySortMenuOpen, setLibrarySortMenuOpen] = useState(false);
	const librarySortButtonRef = useRef<HTMLButtonElement>(null);
	const [loadingNotions, setLoadingNotions] = useState(false);
	const [loadingDetails, setLoadingDetails] = useState(false);
	const [refreshing, setRefreshing] = useState(false);
	const [error, setError] = useState<{
		title: string;
		message: string;
	} | null>(null);
	const [adminStatus, setAdminStatus] = useState("");
	const [importBusy, setImportBusy] = useState(false);
	const [featureVisibility, setFeatureVisibility] = useState<
		FeatureVisibility[]
	>([]);
	const [adminFeatureSearch, setAdminFeatureSearch] = useState("");
	const [featureVisibilityLoaded, setFeatureVisibilityLoaded] =
		useState(false);
	const [featureEditId, setFeatureEditId] = useState<string | null>(null);
	const [featureEditIsNew, setFeatureEditIsNew] = useState(false);
	const [featureEditTitle, setFeatureEditTitle] = useState("");
	const [featureEditDescription, setFeatureEditDescription] = useState("");
	const [featureEditDate, setFeatureEditDate] = useState("");
	const [featureEditIsActive, setFeatureEditIsActive] = useState(false);
	const [featureEditIsPublic, setFeatureEditIsPublic] = useState(false);
	const [featureEditBusy, setFeatureEditBusy] = useState(false);
	const [publicationLoading, setPublicationLoading] = useState(false);
	const [auditLibrary, setAuditLibrary] = useState<Library | null>(null);
	const [auditEntries, setAuditEntries] = useState<ImplementationAudit[]>([]);
	const [auditLoading, setAuditLoading] = useState(false);
	const [manageOpen, setManageOpen] = useState(false);
	const [editLibrary, setEditLibrary] = useState<Library | null>(null);
	const [editTrackingMode, setEditTrackingMode] = useState<"auto" | "manual">(
		"auto",
	);
	const [editLibraryBusy, setEditLibraryBusy] = useState(false);
	const [editPullRequestUrl, setEditPullRequestUrl] = useState("");
	const [editVersion, setEditVersion] = useState("");
	const [editManualStatus, setEditManualStatus] = useState("Not Started");
	const [editCommitUrl, setEditCommitUrl] = useState("");
	const [editRepositoryUrl, setEditRepositoryUrl] = useState("");
	const [editNotes, setEditNotes] = useState("");
	const [editReleaseUrl, setEditReleaseUrl] = useState("");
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

	function beginFeatureEdit(feature: FeatureVisibility) {
		setFeatureEditIsNew(false);
		setFeatureEditId(feature.id);
		setFeatureEditTitle(feature.title);
		setFeatureEditDescription(feature.description ?? "");
		setFeatureEditDate(feature.discordReleaseDate ?? "");
		setFeatureEditIsActive(feature.isActive);
		setFeatureEditIsPublic(feature.isPublic);
	}

	function beginFeatureCreate() {
		setFeatureEditId(null);
		setFeatureEditIsNew(true);
		setFeatureEditTitle("");
		setFeatureEditDescription("");
		setFeatureEditDate("");
		setFeatureEditIsActive(false);
		setFeatureEditIsPublic(false);
	}

	async function saveFeatureMetadata(event: React.FormEvent) {
		event.preventDefault();
		if (!featureEditIsNew && !featureEditId) return;
		setFeatureEditBusy(true);
		try {
			const payload = {
				title: featureEditTitle.trim(),
				description: featureEditDescription.trim() || null,
				discordReleaseDate: featureEditDate || null,
				isActive: featureEditIsActive,
				isPublic: featureEditIsPublic,
			};
			if (featureEditIsNew) {
				const feature = await fetchActivityJson<{ customId: string }>(
					"/api/admin/tracker/features",
					{
						method: "POST",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(payload),
					},
				);
				setAdminStatus(
					"Feature created with a Not Started row for each active library.",
				);
				setFeatureEditIsNew(false);
				setFeatureEditId(null);
				await Promise.all([
					loadNotions(false, feature.customId),
					loadFeatureVisibility(),
				]);
			} else {
				await fetchActivityJson(
					`/api/admin/tracker/features/${encodeURIComponent(featureEditId!)}`,
					{
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(payload),
					},
				);
				setAdminStatus("Feature settings updated.");
				setFeatureEditId(null);
				await Promise.all([loadFeatureVisibility(), loadNotions(true)]);
			}
		} catch (cause) {
			showError(
				cause,
				featureEditIsNew
					? "Couldn't create this feature"
					: "Couldn't update this feature",
			);
		} finally {
			setFeatureEditBusy(false);
		}
	}

	function cancelFeatureEdit() {
		setFeatureEditId(null);
		setFeatureEditIsNew(false);
	}

	function renderFeatureEditForm() {
		return (
			<form
				className="feature-edit-form"
				onSubmit={(event) => void saveFeatureMetadata(event)}
			>
				<TextInput
					label="Title"
					maxLength={200}
					required
					value={featureEditTitle}
					onChange={setFeatureEditTitle}
				/>
				<TextArea
					label="Description"
					rows={3}
					maxLength={5000}
					value={featureEditDescription}
					onChange={setFeatureEditDescription}
				/>
				<DatePicker
					label="Discord release date (optional)"
					description="The date when this tracker was released in Discord (optional)"
					value={parseDateOnly(featureEditDate)}
					onChange={(date) => setFeatureEditDate(formatDateOnly(date))}
				/>
				<div className="feature-edit-visibility">
					<Switch
						label="Enabled"
						description="This tracker will be available for library developers"
						checked={featureEditIsActive}
						disabled={featureEditBusy}
						onChange={setFeatureEditIsActive}
					/>
					<Switch
						label="Public"
						description="This tracker will be visible to the public"
						checked={featureEditIsPublic}
						disabled={featureEditBusy}
						onChange={setFeatureEditIsPublic}
					/>
				</div>
				<div className="feature-edit-actions">
					<Button
						text="Cancel"
						type="button"
						size="md"
						variant="secondary"
						disabled={featureEditBusy}
						onClick={cancelFeatureEdit}
					/>
					<Button
						text={featureEditIsNew ? "Create tracker" : "Save changes"}
						size="md"
						type="submit"
						loading={featureEditBusy}
						disabled={!featureEditTitle.trim()}
					/>
				</div>
			</form>
		);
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
		const latestRelease = library.releases?.[0];
		setEditTrackingMode(
			!library.manualTracking && library.pullRequest ? "auto" : "manual",
		);
		setEditPullRequestUrl(library.pullRequest?.url ?? "");
		setEditVersion(library.version ?? latestRelease?.version ?? "");
		setEditManualStatus(library.status);
		setEditCommitUrl(library.commitUrl ?? "");
		setEditRepositoryUrl(library.repositoryUrl ?? "");
		setEditNotes(library.notes ?? "");
		setEditReleaseUrl(latestRelease?.url ?? "");
	}
	async function submitLibraryEdit(event: React.FormEvent) {
		event.preventDefault();
		if (!editLibrary || !currentNotion) return;
		setEditLibraryBusy(true);
		try {
			await fetchActivityJson<void>(
				`/api/tracking/implementations/${encodeURIComponent(editLibrary.id)}/edit`,
				{
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						autoTrack: editTrackingMode === "auto",
						status: editManualStatus,
						pullRequestUrl: editPullRequestUrl.trim() || null,
						version:
							editTrackingMode === "manual" &&
							editManualStatus === "Released"
								? editVersion.trim()
								: null,
						commitUrl:
							editTrackingMode === "manual"
								? editCommitUrl.trim() || null
								: null,
						repositoryUrl: editRepositoryUrl.trim() || null,
						notes: editNotes.trim() || null,
						releaseUrl:
							editTrackingMode === "manual" &&
							editManualStatus === "Released"
								? editReleaseUrl.trim() || null
								: null,
					}),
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
	const sortedLibraries = [...(currentNotion?.libraries ?? [])].sort(
		(a, b) => {
			let comparison: number;
			switch (librarySort) {
				case "name-ascending":
				case "name-descending":
					comparison = librarySortCollator.compare(a.name, b.name);
					break;
				case "language-ascending":
				case "language-descending":
					comparison = librarySortCollator.compare(
						a.language,
						b.language,
					);
					break;
				case "status-ascending":
				case "status-descending": {
					const aStatus = statuses.indexOf(a.status);
					const bStatus = statuses.indexOf(b.status);
					comparison =
						(aStatus === -1 ? statuses.length : aStatus) -
						(bStatus === -1 ? statuses.length : bStatus);
					break;
				}
				default:
					comparison = 0;
					break;
			}

			return librarySort.endsWith("ascending") ? comparison : -comparison;
		},
	);
	const repositoryButtonNameLength = Math.max(
		0,
		...(currentNotion?.libraries ?? [])
			.filter(
				(library) =>
					library.repositoryUrl &&
					isGitHubRepositoryUrl(library.repositoryUrl),
			)
			.map((library) => Array.from(library.name).length),
	);
	const repositoryButtonWidth = `calc(${repositoryButtonNameLength}ch + 72px)`;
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
						<Text
							variant="text-sm/normal"
							color="text-subtle"
							tag="p"
							className="auth-detail"
						>
							{authDetail}
						</Text>
					)}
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
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									tag="p"
									className="muted sidebar-empty"
								>
									{notions.length
										? "No features match your search"
										: "No tracked features"}
								</Text>
							)}
						</nav>
						<footer className="viewer-card">
							<div className="viewer-identity">
								{viewer && (
									<ViewerAvatar
										viewer={viewer}
										onError={showError}
									/>
								)}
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
								<Text
									variant="text-md/normal"
									color="text-subtle"
									tag="p"
								>
									{notions.length
										? "Choose a feature from the sidebar to view its implementation progress."
										: "No features have been imported yet."}
								</Text>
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
											<Text
												variant="text-md/normal"
												color="text-subtle"
												tag="p"
											>
												{currentNotion.description ||
													"No description is available for this feature."}
											</Text>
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
											text="Public Page"
											variant="secondary"
											icon={PublicFeatureIcon}
											iconPosition="start"
											size="md"
											minWidth={140}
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
										<IconButton
											aria-label="Invite to Discord Activity"
											variant="secondary"
											icon={InviteIcon}
											size="md"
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
												<Text
													variant="text-sm/normal"
													color="text-subtle"
													tag="p"
												>
													Current progress across
													tracked libraries
												</Text>
											</div>
											<IconButton
												aria-label="Share"
												variant="secondary"
												icon={ShareImageIcon}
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
												<Text
													variant="text-sm/normal"
													color="text-subtle"
													tag="p"
												>
													Implementation status
													grouped by language
												</Text>
											</div>
											<IconButton
												aria-label="Share"
												variant="secondary"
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
											<Text
												variant="text-sm/normal"
												color="text-subtle"
												tag="p"
											>
												Implementation state for this
												feature
											</Text>
										</div>
										<div className="library-table-controls">
											<Button
												ref={librarySortButtonRef}
												className="library-sort-trigger"
												variant="secondary"
												text="Sort"
												icon={LibrarySortIcon}
												aria-label="Sort libraries"
												aria-haspopup="dialog"
												aria-expanded={
													librarySortMenuOpen
												}
												onClick={() =>
													setLibrarySortMenuOpen(
														(open) => !open,
													)
												}
											/>
											<BasePopover
												targetElementRef={
													librarySortButtonRef
												}
												shouldShow={librarySortMenuOpen}
												onRequestClose={() =>
													setLibrarySortMenuOpen(
														false,
													)
												}
												position="bottom"
												align="end"
												hideCaret
												aria-label="Sort libraries"
												className="library-sort-popover"
											>
												<RadioGroup
													label="Sort by"
													options={librarySortOptions}
													value={librarySort}
													onChange={(value) =>
														setLibrarySort(
															value as LibrarySortOption,
														)
													}
												/>
											</BasePopover>
										</div>
									</header>
									<div className="table-wrap">
										<Table stickyHeader>
											<TableHeader>
												<TableRow>
													<TableColumn>
														Library
													</TableColumn>
													<TableColumn>
														Status
													</TableColumn>
													<TableColumn>
														Version
													</TableColumn>
													<TableColumn className="implementation-column">
														Implementation
													</TableColumn>
													<TableColumn className="actions-column">
														Actions
													</TableColumn>
												</TableRow>
											</TableHeader>
											<TableBody>
												{sortedLibraries.map(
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
																		<Button
																			className="library-repository-link"
																			type="button"
																			variant="secondary"
																			size="md"
																			aria-label={`Open ${library.name} GitHub repository`}
																			style={{
																				width: repositoryButtonWidth,
																			}}
																			icon={getLanguageIcon(
																				library.language,
																			)}
																			iconPosition="start"
																			text={
																				library.name
																			}
																			onClick={() =>
																				void openActivityLink(
																					library.repositoryUrl!,
																				)
																			}
																		/>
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
																<Chip
																	text={
																		library.status
																	}
																	variant={
																		library.status ===
																		"Released"
																			? "greenLight"
																			: library.status ===
																				  "In Progress"
																				? "orangeLight"
																				: library.status ===
																					  "In Review"
																					? "blurpleLight"
																					: library.status ===
																						  "Ready For Release"
																						? "orangeLight"
																						: "grayMedium"
																	}
																/>
															</TableCell>
															<TableCell>
																<div className="version-cell">
																	{library.version ||
																		"—"}
																</div>
															</TableCell>
															<TableCell className="implementation-column">
																<ImplementationLinkButton
																	library={
																		library
																	}
																/>
															</TableCell>
															<TableCell className="actions-column">
																{canEditLibrary(
																	library,
																) ? (
																	<div className="library-action-group">
																		<IconButton
																			aria-label="Edit library"
																			variant="secondary"
																			icon={
																				EditIcon
																			}
																			onClick={() =>
																				openLibraryEditor(
																					library,
																				)
																			}
																		/>
																		<IconButton
																			aria-label="View implementation history"
																			variant="secondary"
																			icon={
																				AuditLogIcon
																			}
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
					title={
						<span className="audit-modal-title">
							<AuditLogIcon />
							Audit Log
						</span>
					}
					subtitle={auditLibrary?.name ?? ""}
				/>
				<ModalBody>
					<div className="audit-list" aria-live="polite">
						{auditLoading ? (
							<Text
								variant="text-sm/normal"
								color="text-subtle"
								tag="p"
								className="muted"
							>
								Loading history…
							</Text>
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
										<Text
											variant="text-sm/normal"
											color="text-subtle"
											tag="p"
										>
											{entry.actorName ||
												(entry.source === "github"
													? "GitHub automation"
													: "System")}
										</Text>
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
							<Text
								variant="text-sm/normal"
								color="text-subtle"
								tag="p"
								className="muted"
							>
								No changes have been recorded for this
								implementation yet.
							</Text>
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
					title="Edit implementation"
					subtitle={editLibrary?.name}
				/>
				<ModalBody>
					{editLibrary && (
						<form
							id="library-edit-form"
							onSubmit={(event) => void submitLibraryEdit(event)}
							className="form-stack"
						>
							<Text
								variant="text-md/medium"
								tag="label"
								className="tracking-status-field"
							>
								Tracking status
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									tag="span"
									className="mana-field-description"
								>
									Choose Auto to follow a pull request, or
									select a manual status.
								</Text>
								<Select
									label="Tracking status"
									fullWidth
									value={
										editTrackingMode === "auto"
											? "auto"
											: editManualStatus
									}
									onChange={(value: string) => {
										if (value === "auto") {
											setEditTrackingMode("auto");
										} else {
											setEditTrackingMode("manual");
											setEditManualStatus(value);
										}
									}}
									options={[
										{
											value: "auto",
											label: "Auto",
											description:
												"Follow the linked GitHub pull request.",
										},
										...statuses.map((status) => ({
											value: status,
											label: status,
										})),
									]}
									required={true}
								/>
							</Text>

							{editTrackingMode === "manual" &&
								editManualStatus === "Released" && (
									<TextInput
										label="Released version"
										maxLength={100}
										value={editVersion}
										onChange={setEditVersion}
										disabled={
											editManualStatus !== "Released"
										}
										required={
											editTrackingMode === "manual" &&
											editManualStatus === "Released"
										}
										clearable={true}
									/>
								)}

							{editTrackingMode === "manual" &&
								editManualStatus === "Released" && (
									<TextInput
										label="Release URL (optional)"
										type="url"
										value={editReleaseUrl}
										onChange={setEditReleaseUrl}
										clearable={true}
									/>
								)}

							<Text
								variant="text-md/medium"
								tag="label"
								htmlFor="edit-pull-request-url"
								className="tracking-status-field"
							>
								GitHub pull request URL
								{editTrackingMode === "auto"
									? " *"
									: " (optional)"}
							</Text>
							<TextInput
								id="edit-pull-request-url"
								type="url"
								value={editPullRequestUrl}
								onChange={setEditPullRequestUrl}
								placeholder="https://github.com/owner/repository/pull/123"
								required={editTrackingMode === "auto"}
								clearable={true}
							/>
							{editTrackingMode === "manual" && (
								<TextInput
									label="Commit URL (optional)"
									type="url"
									value={editCommitUrl}
									onChange={setEditCommitUrl}
									placeholder="https://github.com/owner/repository/commit/sha"
									clearable={true}
								/>
							)}
							<TextInput
								label="GitHub repository URL"
								type="url"
								value={editRepositoryUrl}
								onChange={setEditRepositoryUrl}
								placeholder="https://github.com/owner/repository"
								description="This repository URL is shared by this library across every tracked feature. Leave it empty to remove it."
								required={true}
							/>
							<TextArea
								label="Private implementation note"
								description="Visible to library developers in the Activity; not shown on the public catalogue."
								rows={4}
								maxLength={4000}
								value={editNotes}
								onChange={setEditNotes}
								showCharacterCount={true}
							/>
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
							text: "Save changes",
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
							<div className="admin-list-heading">
								<Heading level={3}>Tracker access</Heading>
								<div className="admin-list-tools">
									<SearchBar
										query={adminFeatureSearch}
										placeholder="Search features"
										aria-label="Search feature access settings"
										size="md"
										className="admin-feature-search"
										onChange={(query) =>
											setAdminFeatureSearch(query)
										}
									/>
									<IconButton
						aria-label="Add new tracker"
						aria-controls="new-tracker-draft"
						aria-expanded={featureEditIsNew}
										size="md"
										icon={PlusIcon}
						disabled={featureEditBusy || featureEditIsNew || featureEditId !== null}
						onClick={beginFeatureCreate}
									/>
									<IconButton
										aria-label="Refresh tracker list"
										size="md"
										icon={RefreshIcon}
										variant="secondary"
										loading={publicationLoading}
										onClick={() =>
											void loadFeatureVisibility()
										}
									/>
								</div>
							</div>
							<div className="publication-list">
							{featureEditIsNew && (
								<div
									id="new-tracker-draft"
									className="publication-row"
									data-active={featureEditIsActive}
									data-draft="true"
								>
									<div className="publication-title">
										<strong>{featureEditTitle || "New tracker"}</strong>
										<span>
											{featureEditDescription ||
												(featureEditTitle
													? "No description provided."
													: "Unsaved draft")}
										</span>
									</div>
									<div className="feature-access-summary">
										{featureEditIsPublic && (
											<Chip
												text="Public"
												icon={PublicFeatureIcon}
												variant="grayDark"
											/>
										)}
									</div>
									{renderFeatureEditForm()}
								</div>
							)}
							{visibleAdminFeatures.map((feature) => {
								const isEditing = featureEditId === feature.id;
								const isActive = isEditing
									? featureEditIsActive
									: feature.isActive;
								const isPublic = isEditing
									? featureEditIsPublic
									: feature.isPublic;
								const title = isEditing
									? featureEditTitle || feature.title
									: feature.title;
								const description = isEditing
									? featureEditDescription
									: feature.description ?? "";
								return (
									<div
										className="publication-row"
										data-active={isActive}
										key={feature.id}
									>
										<div className="publication-title">
											<strong>{title}</strong>
											<span>
												{description ||
													"No description provided."}
											</span>
										</div>
										<div className="feature-access-summary">
											{isPublic && (
												<Chip
													text="Public"
													icon={PublicFeatureIcon}
													variant="grayDark"
												/>
											)}
											<IconButton
												aria-label={`Edit ${feature.title}`}
												title={`Edit ${feature.title}`}
												size="sm"
												variant="secondary"
												icon={EditIcon}
												disabled={
													featureEditBusy ||
													(featureEditId !== null && !isEditing) ||
													featureEditIsNew
												}
												onClick={() => beginFeatureEdit(feature)}
											/>
										</div>
										{isEditing && renderFeatureEditForm()}
									</div>
								);
							})}
								{visibleAdminFeatures.length === 0 && !featureEditIsNew && (
									<Text
										variant="text-sm/normal"
										color="text-subtle"
										tag="p"
										className="muted"
									>
										{publicationLoading
											? "Loading features…"
											: featureVisibility.length
												? "No features match your search."
												: "No features yet."}
									</Text>
								)}
							</div>
						</section>
						{featureVisibilityLoaded &&
							featureVisibility.length === 0 && (
								<section>
									<Heading level={3}>
										Import existing tracker data
									</Heading>
									<Text
										variant="text-sm/normal"
										color="text-subtle"
										tag="p"
									>
										This one-time import copies the
										configured Notion pages into PostgreSQL.
										It only runs while the database is empty
										and commits all records together.
									</Text>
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
							<Text
								variant="text-sm/normal"
								color="text-subtle"
								tag="p"
								className="admin-status"
								role="status"
								aria-live="polite"
							>
								{adminStatus}
							</Text>
						)}
					</div>
				</ModalBody>
			</Modal>
		</div>
	);
}

function ViewerAvatar({
	viewer,
	onError,
}: {
	viewer: ViewerIdentity;
	onError: (cause: unknown, title?: string) => void;
}) {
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
			className="self-actor"
			type="button"
			aria-label={`Open ${name || `Discord user ${viewer.id}`} profile`}
			onClick={(event) => {
				const bounds = event.currentTarget.getBoundingClientRect();
				void openActivityUserPopout(
					viewer.id!,
					Math.round(bounds.left + bounds.width / 2),
					Math.round(bounds.bottom),
				).catch((cause) =>
					onError(cause, "Couldn't open this Discord profile"),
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
				<IconButton
					aria-label="Edit"
					variant="secondary"
					size="sm"
					icon={PencilIcon}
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
