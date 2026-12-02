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
	GearIcon,
	PencilIcon,
	XIcon,
	CheckIcon,
	ButtonGroup,
	Switch,
	DatePicker,
	Chip,
	Combobox,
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
const InboxIcon: IconComponent = ({
	size = 18,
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
			d="M5 2a3 3 0 0 0-3 3v14a3 3 0 0 0 3 3h14a3 3 0 0 0 3-3V5a3 3 0 0 0-3-3H5ZM4 5.5C4 4.67 4.67 4 5.5 4h13c.83 0 1.5.67 1.5 1.5v6c0 .83-.67 1.5-1.5 1.5h-2.65c-.5 0-.85.5-.85 1a3 3 0 1 1-6 0c0-.5-.35-1-.85-1H5.5A1.5 1.5 0 0 1 4 11.5v-6Z"
			clipRule="evenodd"
		/>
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
	const localPendingPreview =
		["localhost", "127.0.0.1"].includes(window.location.hostname) &&
		new URLSearchParams(window.location.search).get("previewPending") ===
			"1";
	const appIconUrl =
		"data:image/png;base64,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";
	const [authMessage, setAuthMessage] = useState("Connecting to Discord…");
	const [authProgress, setAuthProgress] = useState(8);
	const [authDetail, setAuthDetail] = useState("");
	const [authFailed, setAuthFailed] = useState(false);
	const [session, setSession] = useState<SessionResponse | null>(null);
	const [liveUpdatesReady, setLiveUpdatesReady] = useState(false);
	const [notions, setNotions] = useState<NotionListItem[]>([]);
	const [inboxOpen, setInboxOpen] = useState(false);
	const inboxTriggerRef = useRef<HTMLButtonElement>(null);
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
			if (localPendingPreview && loaded.length > 0) {
				const firstFeatureId = loaded[0].id;
				const pendingForFirstFeature = pendingWork?.[firstFeatureId] ?? [];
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
					onChange={(date) =>
						setFeatureEditDate(formatDateOnly(date))
					}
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
						text={
							featureEditIsNew ? "Create tracker" : "Save changes"
						}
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
	const trackerOptions = notions.map((notion) => ({
		value: notion.id,
		label: notion.name,
	}));
	const pendingInboxItems = notions
		.map((notion) => ({
			notion,
			libraries: getPendingLibraries(notion.id),
		}))
		.filter((item) => item.libraries.length > 0);
	const pendingInboxCount = pendingInboxItems.reduce(
		(total, item) => total + item.libraries.length,
		0,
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
						<img src={appIconUrl} alt="" />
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
						className="sidebar sticky-navigation"
						aria-label="Tracker navigation"
					>
						<div className="navigation-primary">
							<header className="sidebar-header">
								<div className="brand-mark small">
									<img
										src={appIconUrl}
										alt="Library Tracking"
									/>
								</div>
							</header>
							<Combobox
								options={trackerOptions}
								value={selectedId ?? ""}
								placeholder={
									loadingNotions
										? "Loading trackers…"
										: "Select a tracker"
								}
								aria-label="Search and select a tracker"
								className="topbar-tracker-select"
								disabled={!notions.length}
								onChange={(value) => {
									if (typeof value === "string")
										void selectNotion(value);
								}}
							/>
							<div className="sidebar-tools">
								<div className="inbox-action">
									<IconButton
										ref={inboxTriggerRef}
										aria-label={`Pending library work: ${pendingInboxCount}`}
									title="Pending library work"
										aria-haspopup="dialog"
										aria-expanded={inboxOpen}
										size="md"
										icon={InboxIcon}
										variant="secondary"
										onClick={() =>
											setInboxOpen((open) => !open)
										}
									/>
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
									<Popover
										targetElementRef={inboxTriggerRef}
										shouldShow={inboxOpen}
										onRequestClose={() =>
											setInboxOpen(false)
										}
										position="bottom"
										align="end"
										title={
										localPendingPreview
											? "Pending library work (local preview)"
											: "Pending library work"
									}
										body={
											pendingInboxItems.length ? (
												<div className="tracker-inbox-list">
													{pendingInboxItems.map(
														({
															notion,
															libraries,
														}) => (
															<Button
																key={notion.id}
																className="tracker-inbox-item"
																size="sm"
																variant="secondary"
																fullWidth
																text={
																	<span className="tracker-inbox-item-copy">
																		<Text
																			variant="text-sm/semibold"
																			tag="span"
																		>
																			{
																				notion.name
																			}
																		</Text>
																		<Text
																			variant="text-xs/normal"
																			color="text-subtle"
																			tag="span"
																		>
																			{
																				libraries.length
																			}{" "}
																			{libraries.length ===
																			1
																				? "library"
																				: "libraries"}{" "}
																			need
																			work
																		</Text>
																		<Text
																			variant="text-xs/normal"
																			color="text-subtle"
																			tag="span"
																		>
																			{libraries.join(
																				", ",
																			)}
																		</Text>
																	</span>
																}
																onClick={() => {
																	setInboxOpen(
																		false,
																	);
																	void selectNotion(
																		notion.id,
																	);
																}}
															/>
														),
													)}
												</div>
											) : (
												<Text
													variant="text-sm/normal"
													color="text-subtle"
													tag="p"
												>
													No pending library work.
												</Text>
											)
										}
										aria-label="Pending library work by tracker"
									/>
								</div>
								<IconButton
									aria-label="Refresh tracker list"
									title="Refresh tracker list"
									size="md"
									icon={RefreshIcon}
									variant="secondary"
									loading={refreshing}
									onClick={() =>
										void loadNotions(true, undefined, false)
									}
								/>
								{canManageNotions && (
									<IconButton
										aria-label="Open tracker administration"
										title="Tracker administration"
										size="md"
										icon={GearIcon}
										variant="secondary"
										onClick={() => setManageOpen(true)}
									/>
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
										title="Add new tracker"
										icon={PlusIcon}
										disabled={
											featureEditBusy ||
											featureEditIsNew ||
											featureEditId !== null
										}
										onClick={beginFeatureCreate}
									/>
									<IconButton
										aria-label="Refresh tracker list"
										size="md"
										icon={RefreshIcon}
										title="Refresh tracker list"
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
											<strong>
												{featureEditTitle ||
													"New tracker"}
											</strong>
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
									const isEditing =
										featureEditId === feature.id;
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
										: (feature.description ?? "");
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
													size="md"
													variant="secondary"
													icon={EditIcon}
													disabled={
														featureEditBusy ||
														(featureEditId !==
															null &&
															!isEditing) ||
														featureEditIsNew
													}
													onClick={() =>
														beginFeatureEdit(
															feature,
														)
													}
												/>
											</div>
											{isEditing &&
												renderFeatureEditForm()}
										</div>
									);
								})}
								{visibleAdminFeatures.length === 0 &&
									!featureEditIsNew && (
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
	const extension = viewer.avatarHash?.startsWith("a_") ? "gif" : "webp";
	return (
		<button
			className="self-actor"
			type="button"
			aria-label={`Open ${name || `Discord user ${viewer.id}`} profile`}
			title={`Open ${name}'s Discord profile`}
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
			{!viewer.avatarHash || failed ? (
				<span className="avatar avatar-fallback" aria-hidden="true">
					{Array.from(name)[0]?.toUpperCase() || "?"}
				</span>
			) : (
				<img
					className="avatar"
					src={`https://cdn.discordapp.com/avatars/${encodeURIComponent(viewer.id)}/${viewer.avatarHash}.${extension}?size=128`}
					alt=""
					onError={() => setFailed(true)}
				/>
			)}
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
