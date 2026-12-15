import { useEffect, useEffectEvent, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import {
	Chip,
	ClipboardListIcon,
	Combobox,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	PencilIcon,
	SearchBar,
	Switch,
	Table,
	TableBody,
	TableCell,
	TableColumn,
	TableHeader,
	TableRow,
	Text,
	TextInput,
} from "@discord/mana";
import { openActivityLink } from "../activity/discord-actions";
import { ActivityPageHeading, ActivitySectionHeading, ActivitySectionStatus } from "../activity/activity-heading";
import { ActionTooltipButton } from "../action-tooltip-button";
import { getLanguageIcon, GitHubIcon } from "../icons";
import { describeActivityError, HttpError } from "../activity/http";
import { ViewerAvatar } from "../activity/viewer-avatar";
import { isGitHubRepositoryUrl } from "./field-values";
import type { PresenceEditor } from "./edit-presence";
import { useEditPresenceDemo } from "./edit-presence-demo";
import { ImplementationLink, isOwnLibrary, LibraryNotes, useOwnLibrariesFilter } from "./library-display";
import type { TrackerDetails } from "./model";

export type LibraryListing = {
	libraryId: string;
	implementationId: string;
	libraryKey: string;
	libraryName: string;
	libraryRoleName: string | null;
	language: string;
	repositoryUrl: string | null;
	featureId: string;
	featureTitle: string;
	status: string;
	pullRequestUrl: string | null;
	commitUrl: string | null;
	hasNote: boolean;
};

type CatalogLibrary = { id: string; key: string; name: string; language: string; repositoryUrl: string | null; version: number };

type LibraryListings = {
	libraries: CatalogLibrary[];
	rows: LibraryListing[];
};

// Match the Tracker's existing Pending work filter.
const pendingStatuses = new Set(["Not Started", "In Progress", "In Review"]);

const stackedListingsQuery = "(max-width: 700px)";

function subscribeToStackedListings(onChange: () => void) {
	const media = window.matchMedia(stackedListingsQuery);
	media.addEventListener("change", onChange);
	return () => media.removeEventListener("change", onChange);
}

function showStackedListings() {
	return window.matchMedia(stackedListingsQuery).matches;
}

export function LibraryFeatureListings({
	selected,
	viewer,
	ownLibraryNames,
	onSelect,
	canEdit,
	canEditMetadata,
	onMetadataSaved,
	loadingAction,
	busyEditors,
	demoPresence,
	ownEditingId,
	onAction,
	revision,
	onLinkError,
	fetchActivityJson,
	navigableIds,
	onOpenFeature,
}: {
	selected: string;
	viewer: PresenceEditor;
	ownLibraryNames: readonly string[];
	onSelect: (key: string) => void;
	canEdit: (row: LibraryListing) => boolean;
	canEditMetadata: (library: { name: string; libraryRoleName?: string | null }) => boolean;
	onMetadataSaved: () => void;
	loadingAction: string | null;
	busyEditors: Record<string, PresenceEditor>;
	demoPresence: boolean;
	ownEditingId: string | null;
	onAction: (row: LibraryListing, action: "edit" | "history") => void;
	revision: number;
	onLinkError: (cause: unknown, title?: string) => void;
	fetchActivityJson: <T>(path: string, init?: RequestInit) => Promise<T>;
	navigableIds: ReadonlySet<string>;
	onOpenFeature: (id: string) => void;
}) {
	const stacked = useSyncExternalStore(subscribeToStackedListings, showStackedListings);
	const [listings, setListings] = useState<LibraryListings>({ libraries: [], rows: [] });
	const [pendingOnly, setPendingOnly] = useState(false);
	const [search, setSearch] = useState("");
	const canFilterOwn = ownLibraryNames.length > 0;
	const [ownOnly, setOwnOnly] = useOwnLibrariesFilter(viewer.id, canFilterOwn);
	const [state, setState] = useState<"loading" | "ready" | "failed">("loading");
	const [attempt, setAttempt] = useState(0);
	const loadListings = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<LibraryListings>("/api/v1/activity/library-feature-listings", { signal }),
	);
	useEffect(() => {
		const controller = new AbortController();
		void loadListings(controller.signal).then(
			(result) => {
				if (controller.signal.aborted) return;
				setListings(result);
				setState("ready");
			},
			() => { if (!controller.signal.aborted) setState("failed"); },
		);
		return () => controller.abort();
	}, [attempt, revision]);
	const ownedRoleNames = useMemo(() => new Map(listings.rows.map((row) => [row.libraryKey, row.libraryRoleName])), [listings.rows]);
	const visibleLibraries = listings.libraries.filter((library) =>
		!ownOnly || isOwnLibrary({ name: library.name, libraryRoleName: ownedRoleNames.get(library.key) }, ownLibraryNames),
	);
	const options = visibleLibraries.map((library) => ({
		value: library.key,
		label: library.language ? `${library.name} (${library.language})` : library.name,
	}));
	const library = visibleLibraries.find((entry) => entry.key === selected);
	const featureRows = library ? listings.rows.filter((row) => row.libraryKey === library.key) : [];
	const query = search.trim().toLocaleLowerCase();
	const filteredRows = featureRows.filter((row) =>
		(!pendingOnly || pendingStatuses.has(row.status)) && (!query || row.featureTitle.toLocaleLowerCase().includes(query)),
	);
	const ownsSelection = !!library && isOwnLibrary({ name: library.name, libraryRoleName: ownedRoleNames.get(library.key) }, ownLibraryNames);
	const editors = useEditPresenceDemo(
		demoPresence && ownsSelection,
		library?.key ?? null,
		filteredRows.filter(canEdit).map((row) => row.implementationId),
		viewer,
		ownEditingId,
		busyEditors,
	);
	async function loadNote(row: LibraryListing, signal: AbortSignal) {
		const tracker = await fetchActivityJson<TrackerDetails>(`/api/v1/activity/trackers/${encodeURIComponent(row.featureId)}`, { signal });
		return tracker.isActive === false ? null : tracker.libraries.find((item) => item.libraryKey === row.libraryKey && item.isLibraryActive !== false)?.notes ?? null;
	}

	function renderRow(row: LibraryListing): ListingCells {
		const editable = canEdit(row);
		const editor = editable && ownsSelection ? editors[row.implementationId] : undefined;
		const feature = navigableIds.has(row.featureId)
			? <button type="button" className="tracker-cross-link" onClick={() => onOpenFeature(row.featureId)}>{row.featureTitle}</button>
			: row.featureTitle;
		const status = <Chip text={row.status} variant={row.status === "Released" ? "greenLight" : row.status === "In Progress" ? "orangeLight" : row.status === "In Review" ? "blurpleLight" : row.status === "Ready For Release" ? "yellowLight" : "grayMedium"} />;
		const implementation = <ImplementationLink library={{ pullRequest: row.pullRequestUrl ? { url: row.pullRequestUrl } : null, commitUrl: row.commitUrl }} onError={onLinkError} />;
		const actions = (
			<div className="library-action-group">
				{editable && <>
					<ActionTooltipButton aria-label={editor ? "Edit unavailable while someone else is editing " + row.featureTitle : "Edit " + row.featureTitle}
						tooltip={editor ? `${editor.displayName ?? editor.username} is editing this row` : "Edit library status"}
						variant="primary" size="sm" icon={PencilIcon} disabled={loadingAction !== null || !!editor}
						loading={!!editor || loadingAction === row.featureId + ":edit"} onClick={() => onAction(row, "edit")} />
					<ActionTooltipButton aria-label={"View history for " + row.featureTitle} tooltip="View implementation history"
						variant="secondary" size="sm" icon={ClipboardListIcon} disabled={loadingAction !== null}
						loading={loadingAction === row.featureId + ":history"} onClick={() => onAction(row, "history")} />
				</>}
				<LibraryNotes name={row.featureTitle} loadNote={row.hasNote ? (signal) => loadNote(row, signal) : undefined} />
				{ownsSelection && (
					<span className="library-editor-avatar-slot" aria-hidden={editor ? undefined : true}>
						{editor && <ViewerAvatar viewer={editor} editing className="library-editor-avatar" onError={onLinkError} />}
					</span>
				)}
			</div>
		);
		return { feature, status, implementation, actions };
	}

	return (
		<section aria-labelledby="libraries-heading" className="libraries-page">
			<div className="docs-preview-heading library-page-heading">
				<ActivityPageHeading id="libraries-heading" title="Libraries" description="See how each library implements tracked features." />
				{state === "ready" && listings.libraries.length > 0 && (
					<div className="docs-preview-picker library-page-picker">
						<Switch label="Show only my libraries" checked={ownOnly} disabled={!canFilterOwn} onChange={setOwnOnly} />
						<Combobox aria-label="Search and select a library" options={options} value={library?.key ?? ""} placeholder="Select a library"
							disabled={!options.length} onChange={(value) => { if (typeof value === "string") onSelect(value); }} />
					</div>
				)}
			</div>
			{state === "loading" ? <ActivitySectionStatus loading>Loading library listings…</ActivitySectionStatus> : state === "failed" ? (
				<ActivitySectionStatus error onRetry={() => { setState("loading"); setAttempt((value) => value + 1); }}>Couldn’t load library listings.</ActivitySectionStatus>
			) : listings.libraries.length === 0 ? <ActivitySectionStatus>No active libraries.</ActivitySectionStatus> : (
				<>
					{library && <LibraryOverview key={library.key} library={library} fetchActivityJson={fetchActivityJson} onLinkError={onLinkError}
						allowMetadataEdit={canEditMetadata({ name: library.name, libraryRoleName: ownedRoleNames.get(library.key) })}
						onMetadataSaved={onMetadataSaved} />}
					<section aria-label="Implementations" className="surface libraries-panel library-listing-card">
						<ActivitySectionHeading className="surface-heading" title="Implementations" actions={
							<div className="library-listing-controls">
								<Switch label="Pending work only" checked={pendingOnly} disabled={!library} onChange={setPendingOnly} />
								<SearchBar className="library-search" query={search} onChange={setSearch} onClear={() => setSearch("")}
									placeholder="Find a feature" aria-label="Find a feature" size="md" disabled={!library} />
							</div>
						} />
						{!library ? <ActivitySectionStatus>{options.length ? "Choose a library to see its feature listings." : "None of your assigned libraries are active."}</ActivitySectionStatus> : filteredRows.length === 0 ? (
							<ActivitySectionStatus>{!featureRows.length ? "No visible feature listings for this library yet." : query ? "No implementations match these filters." : "No implementations need work."}</ActivitySectionStatus>
						) : (
							<LibraryListingRows key={library.key} stacked={stacked} rows={filteredRows} renderRow={renderRow} />
						)}
					</section>
				</>
			)}
		</section>
	);
}


type ListingCells = Record<"feature" | "status" | "implementation" | "actions", ReactNode>;

function LibraryListingRows({ stacked, rows, renderRow }: {
	stacked: boolean;
	rows: LibraryListing[];
	renderRow: (row: LibraryListing) => ListingCells;
}) {
	if (stacked) {
		return (
			<ul className="library-listing-stack" aria-label="Library feature listings">
				{rows.map((row) => {
					const { feature, status, implementation, actions } = renderRow(row);
					return (
						<li key={row.featureId} className="library-listing-entry">
							<h3>{feature}</h3>
							<dl>
								<div><dt>Status</dt><dd>{status}</dd></div>
								<div><dt>Implementation</dt><dd>{implementation}</dd></div>
							</dl>
							{actions}
						</li>
					);
				})}
			</ul>
		);
	}

	return (
		<Table aria-label="Library feature listings" stickyHeader containerClassName="library-listing-scroll">
			<TableHeader>
				<TableRow>
					<TableColumn>Feature</TableColumn>
					<TableColumn>Status</TableColumn>
					<TableColumn className="implementation-column">Implementation</TableColumn>
					<TableColumn>Actions</TableColumn>
				</TableRow>
			</TableHeader>
			<TableBody>
				{rows.map((row) => {
					const { feature, status, implementation, actions } = renderRow(row);
					return (
						<TableRow key={row.featureId}>
							<TableCell>{feature}</TableCell>
							<TableCell>{status}</TableCell>
							<TableCell className="implementation-column">{implementation}</TableCell>
							<TableCell>{actions}</TableCell>
						</TableRow>
					);
				})}
			</TableBody>
		</Table>
	);
}


type LibraryTeam = {
	status: "notConfigured" | "preview" | "unavailable" | "ready";
	people: { id: string; username: string; displayName: string | null; avatarHash: string | null }[];
	truncated: boolean;
};

function LibraryOverview({ library, fetchActivityJson, onLinkError, allowMetadataEdit, onMetadataSaved }: {
	library: CatalogLibrary;
	fetchActivityJson: <T>(path: string, init?: RequestInit) => Promise<T>;
	onLinkError: (cause: unknown) => void;
	allowMetadataEdit: boolean;
	onMetadataSaved: () => void;
}) {
	const [editing, setEditing] = useState(false);
	const [team, setTeam] = useState<LibraryTeam | null>(null);
	const [attempt, setAttempt] = useState(0);
	const loadTeam = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<LibraryTeam>(`/api/v1/activity/libraries/${encodeURIComponent(library.key)}/team`, { signal }),
	);
	useEffect(() => {
		const controller = new AbortController();
		void loadTeam(controller.signal).then(
			(result) => { if (!controller.signal.aborted) setTeam(result); },
			() => { if (!controller.signal.aborted) setTeam({ status: "unavailable", people: [], truncated: false }); },
		);
		return () => controller.abort();
	}, [attempt, library.key]);

	const LanguageIcon = getLanguageIcon(library.language);
	const repository = library.repositoryUrl;
	return (
		<section className="surface library-overview" aria-label={library.name}>
			<div className="surface-heading library-overview-heading">
				<div className="library-overview-name">
					<LanguageIcon size={22} className="library-language-icon" />
					<ActivitySectionHeading title={library.name} />
				</div>
				<div className="activity-section-buttons">
					{allowMetadataEdit && (
						<ActionTooltipButton aria-label="Edit library settings" tooltip="Edit library settings"
							icon={PencilIcon} variant="secondary" size="md" onClick={() => setEditing(true)} />
					)}
					{repository && isGitHubRepositoryUrl(repository) && (
						<ActionTooltipButton
							aria-label="Open repository on GitHub"
							tooltip="Open repository on GitHub"
							icon={GitHubIcon}
							variant="secondary"
							size="md"
							onClick={() => void openActivityLink(repository).catch(onLinkError)}
						/>
					)}
				</div>
			</div>
			{editing && <LibraryMetadataEditor library={library} fetchActivityJson={fetchActivityJson} onClose={() => setEditing(false)}
				onSaved={() => { setEditing(false); onMetadataSaved(); }} onStale={onMetadataSaved} />}
			{team?.status !== "notConfigured" && (
				<div className="library-overview-team">
					<Text variant="heading-md/semibold" tag="h3">Library developers</Text>
					{!team ? <ActivitySectionStatus loading>Loading developers…</ActivitySectionStatus> : team.status === "preview" ? (
						<ActivitySectionStatus>Live Discord roles aren’t connected in local preview.</ActivitySectionStatus>
					) : team.status === "unavailable" ? (
						<ActivitySectionStatus onRetry={() => { setTeam(null); setAttempt((value) => value + 1); }}>The developer list is unavailable here.</ActivitySectionStatus>
					) : team.people.length === 0 ? (
						<ActivitySectionStatus>No members have both roles in this server.</ActivitySectionStatus>
					) : (
						<>
							<ul className="library-overview-people">
								{team.people.map((person) => (
									<li className="library-overview-person" key={person.id}>
										<ViewerAvatar viewer={person} onError={onLinkError} className="library-overview-avatar" />
										<Text variant="text-sm/medium">{person.displayName?.trim() || person.username}</Text>
									</li>
								))}
							</ul>
							{team.truncated && <ActivitySectionStatus>Showing the first 100 developers.</ActivitySectionStatus>}
						</>
					)}
				</div>
			)}
		</section>
	);
}


function LibraryMetadataEditor({ library, fetchActivityJson, onClose, onSaved, onStale }: {
	library: CatalogLibrary;
	fetchActivityJson: <T>(path: string, init?: RequestInit) => Promise<T>;
	onClose: () => void;
	onSaved: () => void;
	onStale: () => void;
}) {
	const [original] = useState(library);
	const [name, setName] = useState(original.name);
	const [language, setLanguage] = useState(original.language);
	const [repositoryUrl, setRepositoryUrl] = useState(original.repositoryUrl ?? "");
	const [saving, setSaving] = useState(false);
	const [reloadRequired, setReloadRequired] = useState(false);
	const [error, setError] = useState("");
	const form = useRef<HTMLFormElement>(null);
	const inFlight = useRef(false);
	const stale = library.version !== original.version;
	const changed = name.trim() !== original.name || language.trim() !== original.language || repositoryUrl.trim() !== (original.repositoryUrl ?? "");

	async function save() {
		if (inFlight.current || stale || reloadRequired || !changed || !name.trim() || !language.trim()) return;
		inFlight.current = true;
		setSaving(true);
		setError("");
		try {
			await fetchActivityJson(`/api/v1/activity/libraries/${original.id}/metadata`, {
				method: "PUT",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ name: name.trim(), language: language.trim(), repositoryUrl: repositoryUrl.trim() || null, expectedVersion: original.version }),
			});
		} catch (cause) {
			const message = describeActivityError(cause, "Couldn’t save library settings.");
			if (cause instanceof HttpError && (cause.status === 403 || cause.status === 404 || message.startsWith("Library settings changed."))) {
				setReloadRequired(true);
				onStale();
			}
			setError(message);
			inFlight.current = false;
			setSaving(false);
			return;
		}
		inFlight.current = false;
		onSaved();
	}

	const close = () => { if (!inFlight.current) onClose(); };
	return (
		<Modal open onClose={close} dismissable={!saving} size="sm">
			<ModalHeader title="Edit library" subtitle={original.name} />
			<ModalBody>
				<form className="form-stack" ref={form} onSubmit={(event) => { event.preventDefault(); void save(); }}>
					<TextInput label="Library name" required maxLength={160} value={name} onChange={setName} disabled={saving} />
					<TextInput label="Language" required maxLength={80} value={language} onChange={setLanguage} disabled={saving} />
					<TextInput label="GitHub repository" type="url" maxLength={250} value={repositoryUrl} onChange={setRepositoryUrl} disabled={saving} />
					{(error || stale) && (
						<Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">
							{stale ? "This library changed. Close this dialog and reopen it before editing." : error}
						</Text>
					)}
				</form>
			</ModalBody>
			<ModalActionBar actions={[
				{ text: "Cancel", variant: "secondary", disabled: saving, onClick: close },
				{ text: "Save changes", variant: "primary", loading: saving, disabled: stale || reloadRequired || !changed || !name.trim() || !language.trim(),
					onClick: () => form.current?.requestSubmit() },
			]} />
		</Modal>
	);
}
