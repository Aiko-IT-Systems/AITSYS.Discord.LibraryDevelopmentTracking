import { useRef, useState } from "react";
import { Button, Card, Chip, ExternalLinkIcon, IconButton, SearchBar, Text, TextInput } from "@discord/mana";
import { openActivityLink } from "./auth";
import { getLanguageIcon, RefreshIcon } from "./icons";

type Library = {
	id: string;
	key: string;
	name: string;
	language: string;
	repositoryUrl: string | null;
	isActive: boolean;
	version: number;
	trackedFeatureCount: number;
	activeFeatureCount: number;
};

const statusLabels = {
	NotStarted: "Not started",
	InProgress: "In progress",
	InReview: "In review",
	ReadyForRelease: "Ready for release",
	Released: "Released",
};

export type LibraryCatalog = { libraries: Library[]; truncated: boolean };
export type LibraryUsage = {
	library: Library;
	trackers: { id: string; title: string; isActive: boolean; status: keyof typeof statusLabels }[];
};
export type LibraryCreateRequest = { name: string; repositoryUrl: string };
export type LibraryArchiveRequest = {
	expectedVersion: number;
	expectedTrackedFeatureCount: number;
	expectedActiveFeatureCount: number;
};

function TrackerCount({ library }: { library: Library }) {
	return <>{library.activeFeatureCount} active {library.activeFeatureCount === 1 ? "tracker" : "trackers"} · {library.trackedFeatureCount} total</>;
}

function repositoryLink(value: string | null) {
	return value && /^https:\/\/github\.com\/[a-z\d-]+\/[a-z\d_.-]+$/i.test(value) ? value : null;
}

export function LibraryManagementPanel({ load, loadUsage, createLibrary, archiveLibrary, onError, onSuccess }: {
	load: (search: string) => Promise<LibraryCatalog>;
	loadUsage: (id: string) => Promise<LibraryUsage>;
	createLibrary: (request: LibraryCreateRequest) => Promise<unknown>;
	archiveLibrary: (id: string, request: LibraryArchiveRequest) => Promise<unknown>;
	onError: (cause: unknown, title: string) => void;
	onSuccess: (message: string) => void;
}) {
	const [catalog, setCatalog] = useState<LibraryCatalog | null>(null);
	const [search, setSearch] = useState("");
	const [usage, setUsage] = useState<LibraryUsage | null>(null);
	const [mode, setMode] = useState<"list" | "usage" | "create" | "archive">("list");
	const [name, setName] = useState("");
	const [repositoryUrl, setRepositoryUrl] = useState("");
	const [pending, setPending] = useState(false);
	const inFlight = useRef(false);

	async function run(title: string, work: () => Promise<void>) {
		if (inFlight.current) return;
		inFlight.current = true;
		setPending(true);
		try {
			await work();
		} catch (cause) {
			onError(cause, title);
		} finally {
			inFlight.current = false;
			setPending(false);
		}
	}

	function refresh() {
		return run("Couldn't load libraries", async () => setCatalog(await load(search.trim())));
	}

	function showUsage(id: string) {
		return run("Couldn't load library usage", async () => {
			setUsage(await loadUsage(id));
			setMode("usage");
		});
	}

	function previewArchive(id: string) {
		return run("Couldn't preview library archive", async () => {
			const latest = await loadUsage(id);
			setUsage(latest);
			setMode(latest.library.isActive ? "archive" : "usage");
		});
	}

	function create() {
		return run("Couldn't add library", async () => {
			const cleanName = name.trim();
			await createLibrary({ name: cleanName, repositoryUrl: repositoryUrl.trim() });
			setName("");
			setRepositoryUrl("");
			setSearch("");
			setCatalog(null);
			setMode("list");
			onSuccess(cleanName + " was added to tracking.");
			try {
				setCatalog(await load(""));
			} catch (cause) {
				onError(cause, "Library added, but the list couldn't refresh");
			}
		});
	}

	function archive() {
		if (!usage?.library.isActive) return;
		const { id, name, version, trackedFeatureCount, activeFeatureCount } = usage.library;
		return run("Couldn't archive library. Open its usage again to get a fresh preview.", async () => {
			// A stale or interrupted request should never let us reapply the same preview.
			setUsage(null);
			setMode("list");
			setCatalog(null);
			await archiveLibrary(id, {
				expectedVersion: version,
				expectedTrackedFeatureCount: trackedFeatureCount,
				expectedActiveFeatureCount: activeFeatureCount,
			});
			onSuccess(name + " was archived. Its history was kept.");
			try {
				setCatalog(await load(search.trim()));
			} catch (cause) {
				onError(cause, "Library archived, but the list couldn't refresh");
			}
		});
	}

	const selected = usage?.library;

	return (
		<details className="tracker-media-details admin-access-section" onToggle={(event) => {
			if (event.currentTarget.open && !catalog) void refresh();
		}}>
			<summary className="tracker-media-summary">
				<Text variant="text-md/semibold" tag="span">Library Management</Text>
				<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
			</summary>
			<div className="admin-access-content library-management" aria-busy={pending}>
				{mode === "list" && (
					<>
						<form className="admin-list-tools" onSubmit={(event) => { event.preventDefault(); void refresh(); }}>
							<div className="admin-feature-search">
								<SearchBar query={search} size="sm" placeholder="Search libraries, languages or repositories"
									aria-label="Search libraries" onChange={setSearch} />
							</div>
							<IconButton aria-label="Apply search or reload libraries" title="Apply search or reload libraries"
								type="submit" size="sm" icon={RefreshIcon} variant="secondary" loading={pending} />
							<Button type="button" size="sm" variant="primary" text="Add library" disabled={pending} onClick={() => setMode("create")} />
						</form>
						{catalog && (
							<>
								{catalog.truncated && <p className="muted" role="status">Showing the first 100 matches. Refine your search to see others.</p>}
								{catalog.libraries.length === 0 && <p className="muted" role="status">No libraries found.</p>}
								<div className="publication-list" role="region" aria-label="Libraries" tabIndex={0}>
									{catalog.libraries.map((library) => {
										const url = repositoryLink(library.repositoryUrl);
										const LanguageIcon = getLanguageIcon(library.language);
										return (
											<Card key={library.id} padding={16} className="library-management-row">
												<div className="system-health-card-title">
													<div className="library-cell library-management-name">
														<span role="img" aria-label={library.language} title={library.language}>
															<LanguageIcon size={20} className="library-language-icon" />
														</span>
														<Text variant="text-md/semibold" tag="strong">{library.name}</Text>
													</div>
													<Chip text={library.isActive ? "Active" : "Archived"} variant={library.isActive ? "blurpleDark" : "grayDark"} />
												</div>
												<Text variant="text-sm/normal" color="text-subtle" tag="p">
													<TrackerCount library={library} />
												</Text>
												<div className="library-management-actions">
													{url && <Button type="button" size="sm" variant="secondary" text="Repository" icon={ExternalLinkIcon} iconPosition="end"
														aria-label={"Open repository for " + library.name}
														onClick={() => void openActivityLink(url).catch((cause) => onError(cause, "Couldn't open repository"))} />}
													<Button type="button" size="sm" variant="secondary" text="View usage" disabled={pending}
														aria-label={"View usage for " + library.name} onClick={() => void showUsage(library.id)} />
												</div>
											</Card>
										);
									})}
								</div>
							</>
						)}
					</>
				)}
				{mode === "create" && (
					<Card padding={16} className="library-management-form">
						<form onSubmit={(event) => { event.preventDefault(); if (name.trim() && repositoryUrl.trim()) void create(); }}>
							<Text variant="text-md/semibold" tag="p">Add a library</Text>
							<p className="muted">Use a GitHub repository URL. The new library starts as Not started in each tracker.</p>
							<TextInput label="Library name" required={true} maxLength={160} value={name} onChange={setName} disabled={pending} />
							<TextInput label="GitHub repository" required={true} type="url" maxLength={250} value={repositoryUrl} onChange={setRepositoryUrl} disabled={pending} />
							<div className="library-management-actions">
								<Button type="submit" size="sm" variant="primary" text="Add library" loading={pending} disabled={!name.trim() || !repositoryUrl.trim()} />
								<Button type="button" size="sm" variant="secondary" text="Cancel" disabled={pending} onClick={() => setMode("list")} />
							</div>
						</form>
					</Card>
				)}
				{selected && usage && mode === "usage" && (
					<Card padding={16} className="library-management-detail">
						<Text variant="text-md/semibold" tag="p">{selected.name} · Tracker usage</Text>
						<p className="muted"><TrackerCount library={selected} />{!selected.isActive && " · Archived"}</p>
						{usage.trackers.length < selected.trackedFeatureCount && <p className="muted">Showing the first 100 trackers.</p>}
						{usage.trackers.length > 0 && (
							<ul className="publication-list library-management-usage" aria-label={"Trackers using " + selected.name} tabIndex={0}>
								{usage.trackers.map((tracker) => (
									<li key={tracker.id}>
										{tracker.title} · {statusLabels[tracker.status]}{!tracker.isActive && " · Inactive tracker"}
									</li>
								))}
							</ul>
						)}
						<div className="library-management-actions">
							{selected.isActive && <Button type="button" size="sm" variant="primary" text="Preview archive" loading={pending}
								onClick={() => void previewArchive(selected.id)} />}
							<Button type="button" size="sm" variant="secondary" text="Back to libraries" disabled={pending} onClick={() => setMode("list")} />
						</div>
					</Card>
				)}
				{selected && mode === "archive" && (
					<Card padding={16} className="library-management-detail">
						<Text variant="text-md/semibold" tag="p">Archive {selected.name}?</Text>
						<p className="muted">
							This removes the library from active tracking in {selected.activeFeatureCount} {selected.activeFeatureCount === 1 ? "tracker" : "trackers"}.
							{" "}All {selected.trackedFeatureCount} {selected.trackedFeatureCount === 1 ? "tracker entry and its history are" : "tracker entries and their history are"} kept.
						</p>
						<div className="library-management-actions">
							<Button type="button" size="sm" variant="critical-primary" text="Archive library" loading={pending} onClick={() => void archive()} />
							<Button type="button" size="sm" variant="secondary" text="Cancel" disabled={pending} onClick={() => setMode("usage")} />
						</div>
					</Card>
				)}
			</div>
		</details>
	);
}
