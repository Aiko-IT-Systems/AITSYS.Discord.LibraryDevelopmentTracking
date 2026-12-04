import { useEffect, useRef, useState } from "react";
import {
	Anchor,
	BasePopover,
	CircleInfoIcon,
	Text,
	type RadioGroupOption,
} from "@discord/mana";
import { Chart } from "chart.js";
import { ActionTooltipButton } from "./action-tooltip-button";
import {
	openActivityLink,
	openActivityUserPopout,
	type ViewerIdentity,
} from "./auth";
export type TrackerListItem = { id: string; name: string; customId: string; isActive: boolean };
export type AminTracker = {
	id: string;
	name: string;
	databaseId?: string | null;
	dataSourceId: string;
	enabled: boolean;
	isTemplate: boolean;
};
export type FeatureVisibility = {
	id: string;
	revision?: number;
	title: string;
	description: string | null;
	discordReleaseDate: string | null;
	isActive: boolean;
	isPublic: boolean;
	references: FeatureReference[];
	media: FeatureMedia[];
};
export type FeatureReference = {
	kind:
		| "GremlinDocumentationCommit"
		| "DocumentationPullRequest"
		| "Announcement";
	url: string;
};
export type FeatureMedia = { id: string; description: string; contentType: string; sortOrder: number; url: string; isPublic: boolean };
export type ImplementationAudit = {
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
export type StatusCount = { name: string; count: number };
export type LanguageBreakdown = {
	language: string;
	statusCounts: Record<string, number>;
};
export type Library = {
	id: string;
	implementationRevision?: number;
	isLibraryActive?: boolean;
	libraryRoleName?: string | null;
	libraryRevision?: number;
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
export function isOwnLibrary(library: Library, assignedNames: readonly string[] | undefined) {
	const currentName = library.name.toLowerCase();
	const configuredName = library.libraryRoleName?.toLowerCase();
	return assignedNames?.some((name) => {
		const match = name.toLowerCase();
		return match === currentName || match === configuredName;
	}) === true;
}

export type LibraryEditField =
	| "status"
	| "pullRequestUrl"
	| "version"
	| "releaseUrl"
	| "commitUrl"
	| "notes";
export type TrackerDetails = {
	id: string;
	key: string;
	customId: string;
	title: string;
	publicPageUrl?: string | null;
	description?: string | null;
	icon?: string | null;
	url?: string | null;
	lastEditedAt?: string | null;
	isActive?: boolean;
	statusCounts: StatusCount[];
	languageBreakdown: LanguageBreakdown[];
	libraries: Library[];
	references: FeatureReference[];
	media: FeatureMedia[];
};
export type ShareImageResponse = { mediaUrl: string };
export type ChartKind = "doughnut" | "bar";

export const statuses = [
	"Not Started",
	"In Progress",
	"In Review",
	"Ready For Release",
	"Released",
];

export const librarySortCollator = new Intl.Collator(undefined, {
	sensitivity: "base",
	numeric: true,
});
export type LibrarySortOption =
	| "name-ascending"
	| "name-descending"
	| "language-ascending"
	| "language-descending"
	| "status-ascending"
	| "status-descending";
export const librarySortOptions: RadioGroupOption[] = [
	{ value: "name-ascending", name: "Library (A–Z)" },
	{ value: "name-descending", name: "Library (Z–A)" },
	{ value: "language-ascending", name: "Language (A–Z)" },
	{ value: "language-descending", name: "Language (Z–A)" },
	{ value: "status-ascending", name: "Status (Not Started first)" },
	{ value: "status-descending", name: "Status (Released first)" },
];

export const statusColors: Record<string, string> = {
	"Not Started": "#80848e",
	"In Progress": "#da8a3a",
	"In Review": "#5865f2",
	"Ready For Release": "#f0b232",
	Released: "#23a55a",
};

export function isGitHubRepositoryUrl(value: string): boolean {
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

export function parseDateOnly(value: string): Date | null {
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

export function formatDateOnly(date: Date | null): string {
	if (!date) return "";

	const year = String(date.getFullYear()).padStart(4, "0");
	const month = String(date.getMonth() + 1).padStart(2, "0");
	const day = String(date.getDate()).padStart(2, "0");
	return `${year}-${month}-${day}`;
}

export function getImplementationLinkUrl(library: Library): string | null {
	return (
		library.pullRequest?.url ??
		library.commitUrl ??
		library.implementationUrl ??
		null
	);
}

export function getImplementationLinkLabel(library: Library): string {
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

export function LibraryLink({ library }: { library: Library }) {
	const url = library.repositoryUrl;
	if (!url || !isGitHubRepositoryUrl(url)) {
		return (
			<Text
				variant="text-md/normal"
			>
				{library.name}
			</Text>
		);
	}

	return (
		<Anchor
			href={url}
			aria-label={`Open ${library.name} GitHub repository`}
			onClick={(event) => {
				if (
					event.button !== 0 ||
					event.metaKey ||
					event.ctrlKey ||
					event.shiftKey ||
					event.altKey
				)
					return;
				event.preventDefault();
				void openActivityLink(url);
			}}
		>
			{library.name}
		</Anchor>
	);
}

export function ImplementationLink({ library }: { library: Library }) {
	const url = getImplementationLinkUrl(library);
	if (!url) return <>—</>;

	const label = getImplementationLinkLabel(library);
	return (
		<Anchor
			href={url}
			aria-label={`Open implementation reference ${label}`}
			onClick={(event) => {
				if (
					event.button !== 0 ||
					event.metaKey ||
					event.ctrlKey ||
					event.shiftKey ||
					event.altKey
				)
					return;
				event.preventDefault();
				void openActivityLink(url);
			}}
		>
			{label}
		</Anchor>
	);
}

export function StatusChart({
	kind,
	tracker: tracker,
	onReady,
}: {
	kind: ChartKind;
	tracker: TrackerDetails;
	onReady: (chart: Chart | null) => void;
}) {
	const canvasRef = useRef<HTMLCanvasElement>(null);
	useEffect(() => {
		const canvas = canvasRef.current;
		if (!canvas) return;
		const labels = tracker.statusCounts.map((item) => item.name);
		const palette = labels.map((label) => statusColors[label] ?? "#747f8d");
		const chart =
			kind === "doughnut"
				? new Chart(canvas, {
						type: "doughnut",
						data: {
							labels,
							datasets: [
								{
									data: tracker.statusCounts.map(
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
							labels: tracker.languageBreakdown.map(
								(item) => item.language,
							),
							datasets: labels.map((status, index) => ({
								label: status,
								data: tracker.languageBreakdown.map(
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
	}, [kind, tracker]);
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

export function ViewerAvatar({
	viewer,
	onError,
	className = "self-actor",
	editing = false,
}: {
	viewer: Pick<ViewerIdentity, "id" | "username" | "displayName" | "avatarHash">;
	onError: (cause: unknown, title?: string) => void;
	className?: string;
	editing?: boolean;
}) {
	const [failed, setFailed] = useState(false);
	const name = viewer.displayName?.trim() || viewer.username;
	const extension = viewer.avatarHash?.startsWith("a_") ? "gif" : "webp";
	return (
		<button
			className={className}
			type="button"
			aria-label={`Open ${name || `Discord user ${viewer.id}`} profile`}
			title={editing ? `${name} is editing. Open Discord profile.` : `Open ${name}'s Discord profile`}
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

export function LibraryNotes({
	name,
	note,
}: {
	name: string;
	note?: string | null;
}) {
	const triggerRef = useRef<HTMLButtonElement>(null);
	const [open, setOpen] = useState(false);
	return (
		<>
			<ActionTooltipButton
				ref={triggerRef}
				className="note-trigger"
				size="sm"
				variant="secondary"
				icon={CircleInfoIcon}
				aria-label={`View notes for ${name}`}
				tooltip={note ? `View notes for ${name}` : "No implementation note"}
				disabled={!note}
				aria-expanded={open}
				onClick={() => setOpen((current) => !current)}
			/>
			<BasePopover
				targetElementRef={triggerRef}
				shouldShow={open && !!note}
				onRequestClose={() => setOpen(false)}
				position="top"
				align="center"
				aria-label={`Notes for ${name}`}
				className="note-popover"
			>
				<div className="note-popover-body">{note}</div>
			</BasePopover>
		</>
	);
}

export async function fileToDataUrl(file: File) {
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

export async function createChartShareImage(
	tracker: TrackerDetails,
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
		`${tracker.icon || "📄"} ${truncateText(tracker.title, 48)}`,
		100,
		190,
	);
	context.font = '400 28px "gg sans", "Noto Sans", sans-serif';
	context.fillStyle = "#b5bac1";
	const descriptionBottom = drawWrappedText(
		context,
		tracker.description || "Read-only implementation statistics.",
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
		`${tracker.id}-${chartTitle.toLowerCase().replaceAll(" ", "-")}.png`,
		{ type: "image/png" },
	);
}
export function drawImageContained(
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
export function drawWrappedText(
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
export function truncateText(value: string, maximumLength: number) {
	return value.length <= maximumLength
		? value
		: `${value.slice(0, Math.max(1, maximumLength - 1)).trimEnd()}…`;
}
