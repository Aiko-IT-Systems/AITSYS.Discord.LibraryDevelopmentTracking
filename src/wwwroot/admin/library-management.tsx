import { ActivitySectionHeading } from "../activity/activity-heading";
import { useEffect, useEffectEvent, useState, useRef } from "react";
import { HttpError, describeActivityError } from "../activity/http";
import { ActionTooltipButton } from "../action-tooltip-button";
import {
	LibraryArchiveIcon,
	LibraryRestoreIcon,
	getLanguageIcon,
	GitHubIcon,
} from "../icons";
import {
	TrashIcon,
	Text,
	SearchBar,
	IconButton,
	Button,
	Switch,
	Card,
	Chip,
	TextInput,
	Modal,
	ModalHeader,
	ModalBody,
	ModalActionBar,
	AnalyticsIcon,
	PencilIcon,
	RefreshIcon,
} from "@discord/mana";
import { openActivityLink } from "../activity/discord-actions";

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
	trackers: {
		id: string;
		title: string;
		isActive: boolean;
		status: keyof typeof statusLabels;
	}[];
};

export type LibraryCreateRequest = { name: string; repositoryUrl: string };

export type LibraryMetadataRequest = {
	name: string;
	repositoryUrl: string | null;
	language: string;
	expectedVersion: number;
};

export type LibraryChangeRequest = {
	expectedVersion: number;
	expectedTrackedFeatureCount: number;
	expectedActiveFeatureCount: number;
};

function TrackerCount({ library }: { library: Library }) {
	return (
		<>
			{library.activeFeatureCount} active{" "}
			{library.activeFeatureCount === 1 ? "tracker" : "trackers"} ·{" "}
			{library.trackedFeatureCount} total
		</>
	);
}

function repositoryLink(value: string | null) {
	return value &&
		/^https:\/\/github\.com\/[a-z\d-]+\/[a-z\d_.-]+$/i.test(value)
		? value
		: null;
}

type LibraryAction = "archive" | "restore" | "delete";

const libraryActionLabel = {
	archive: "Archive",
	restore: "Restore",
	delete: "Delete",
};

const libraryActionSuccess = {
	archive: "was archived. Its history was kept.",
	restore: "was restored to tracking.",
	delete: "was permanently deleted from tracking.",
};

export function LibraryManagementPanel({
	readOnly,
	load,
	loadUsage,
	createLibrary,
	changeLibrary,
	editLibrary,
	onError,
	onSuccess,
}: {
	readOnly: boolean;
	load: (search: string, active: boolean) => Promise<LibraryCatalog>;
	loadUsage: (id: string) => Promise<LibraryUsage>;
	createLibrary: (request: LibraryCreateRequest) => Promise<unknown>;
	editLibrary: (
		id: string,
		request: LibraryMetadataRequest,
	) => Promise<Library>;
	changeLibrary: (
		id: string,
		action: LibraryAction,
		request: LibraryChangeRequest,
	) => Promise<{ featureCount: number }>;
	onError: (cause: unknown, title: string) => void;
	onSuccess: (message: string) => void;
}) {
	const [catalog, setCatalog] = useState<LibraryCatalog | null>(null);
	const [search, setSearch] = useState("");
	const [showArchived, setShowArchived] = useState(false);
	const [usage, setUsage] = useState<LibraryUsage | null>(null);
	const [mode, setMode] = useState<"list" | "usage" | "create">("list");
	const [changePreview, setChangePreview] = useState<{
		library: Library;
		action: LibraryAction;
	} | null>(null);
	const [changeError, setChangeError] = useState("");
	const [metadata, setMetadata] = useState<
		(LibraryMetadataRequest & { id: string; originalName: string }) | null
	>(null);
	const [metadataError, setMetadataError] = useState("");
	const [metadataStale, setMetadataStale] = useState(false);
	const metadataForm = useRef<HTMLFormElement>(null);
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
		return run("Couldn't load libraries", async () =>
			setCatalog(await load(search.trim(), !showArchived)),
		);
	}

	function changeArchiveFilter(archived: boolean) {
		return run("Couldn't load libraries", async () => {
			setShowArchived(archived);
			setCatalog(null);
			setCatalog(await load(search.trim(), !archived));
		});
	}

	function showUsage(id: string) {
		return run("Couldn't load library usage", async () => {
			setUsage(await loadUsage(id));
			setMode("usage");
		});
	}

	function openMetadata(id: string) {
		return run("Couldn't load library settings", async () => {
			const { library } = await loadUsage(id);
			setMetadata({
				id: library.id,
				originalName: library.name,
				expectedVersion: library.version,
				name: library.name,
				repositoryUrl: library.repositoryUrl,
				language: library.language,
			});
			setMetadataError("");
			setMetadataStale(false);
		});
	}

	function closeMetadata() {
		if (!inFlight.current) setMetadata(null);
	}

	function updateMetadata(
		field: "name" | "repositoryUrl" | "language",
		value: string,
	) {
		setMetadata((current) => current && { ...current, [field]: value });
		if (!metadataStale) setMetadataError("");
	}

	function saveMetadata() {
		if (
			!metadata ||
			!metadata.name.trim() ||
			!metadata.language.trim() ||
			metadataStale
		)
			return;
		return run("Couldn't update library settings", async () => {
			try {
				const updated = await editLibrary(metadata.id, {
					name: metadata.name.trim(),
					repositoryUrl: metadata.repositoryUrl?.trim() || null,
					language: metadata.language.trim(),
					expectedVersion: metadata.expectedVersion,
				});
				updateLibrary(updated);
				setMetadata(null);
				onSuccess(updated.name + " was updated.");
			} catch (cause) {
				if (
					cause instanceof HttpError &&
					(cause.status === 409 || cause.status === 404)
				)
					setMetadataStale(true);
				setMetadataError(
					describeActivityError(
						cause,
						"Couldn't update this library.",
					),
				);
			}
		});
	}

	function renderEditButton(library: Library) {
		return (
			<ActionTooltipButton
				type="button"
				size="sm"
				variant="secondary"
				icon={PencilIcon}
				disabled={readOnly || pending}
				tooltip="Edit library"
				aria-label={"Edit " + library.name}
				onClick={() => void openMetadata(library.id)}
			/>
		);
	}

	function previewChange(id: string, action: LibraryAction) {
		return run("Couldn't load library confirmation", async () => {
			const { library } = await loadUsage(id);
			if (library.isActive !== (action === "archive")) {
				updateLibrary(library);
				onError(
					library.isActive
						? "This library is still active."
						: "This library is already archived.",
					"Library state changed",
				);
				return;
			}

			setChangeError("");
			setChangePreview({ library, action });
		});
	}

	function updateLibrary(library: Library) {
		setUsage((current) =>
			current?.library.id === library.id
				? { ...current, library }
				: current,
		);
		setCatalog((current) =>
			current
				? {
						...current,
						libraries:
							library.isActive === !showArchived
								? current.libraries.map((item) =>
										item.id === library.id ? library : item,
									)
								: current.libraries.filter(
										(item) => item.id !== library.id,
									),
					}
				: current,
		);
	}

	function closeChange() {
		if (!inFlight.current) setChangePreview(null);
	}

	function create() {
		return run("Couldn't add library", async () => {
			const cleanName = name.trim();
			await createLibrary({
				name: cleanName,
				repositoryUrl: repositoryUrl.trim(),
			});
			setName("");
			setRepositoryUrl("");
			setSearch("");
			setShowArchived(false);
			setCatalog(null);
			setMode("list");
			onSuccess(cleanName + " was added to tracking.");
			try {
				setCatalog(await load("", true));
			} catch (cause) {
				onError(cause, "Library added, but the list couldn't refresh");
			}
		});
	}

	function confirmChange() {
		if (!changePreview || changeError) return;
		const { action, library } = changePreview;
		const { id, name, version, trackedFeatureCount, activeFeatureCount } =
			library;
		return run("Couldn't change this library", async () => {
			let result: { featureCount: number };
			try {
				result = await changeLibrary(id, action, {
					expectedVersion: version,
					expectedTrackedFeatureCount: trackedFeatureCount,
					expectedActiveFeatureCount: activeFeatureCount,
				});
			} catch (cause) {
				setChangeError(
					describeActivityError(
						cause,
						"Couldn't change this library.",
					) + " Close this dialog and preview again.",
				);
				return;
			}

			if (action === "delete") {
				setCatalog((current) =>
					current
						? {
								...current,
								libraries: current.libraries.filter(
									(item) => item.id !== id,
								),
							}
						: current,
				);
				if (mode === "usage") {
					setUsage(null);
					setMode("list");
				}
			} else {
				updateLibrary({
					...library,
					isActive: action === "restore",
					trackedFeatureCount: result.featureCount,
				});
			}
			setChangePreview(null);
			onSuccess(name + " " + libraryActionSuccess[action]);
			try {
				const [updatedCatalog, updatedUsage] = await Promise.all([
					load(search.trim(), !showArchived),
					action !== "delete" && mode === "usage"
						? loadUsage(id)
						: null,
				]);
				setCatalog(updatedCatalog);
				if (updatedUsage) setUsage(updatedUsage);
			} catch (cause) {
				onError(
					cause,
					"Library changed, but the list couldn't refresh",
				);
			}
		});
	}

	function renderLifecycleActions(library: Library) {
		if (library.isActive)
			return (
				<ActionTooltipButton
					type="button"
					size="sm"
					variant="secondary"
					icon={LibraryArchiveIcon}
					disabled={readOnly || pending}
					tooltip="Archive library"
					aria-label={"Archive " + library.name}
					onClick={() => void previewChange(library.id, "archive")}
				/>
			);

		return (
			<>
				<ActionTooltipButton
					type="button"
					size="sm"
					variant="secondary"
					icon={LibraryRestoreIcon}
					disabled={readOnly || pending}
					tooltip="Restore library"
					aria-label={"Restore " + library.name}
					onClick={() => void previewChange(library.id, "restore")}
				/>
				<ActionTooltipButton
					type="button"
					size="sm"
					variant="critical-primary"
					icon={TrashIcon}
					disabled={readOnly || pending}
					tooltip="Permanently delete"
					aria-label={"Permanently delete " + library.name}
					onClick={() => void previewChange(library.id, "delete")}
				/>
			</>
		);
	}

	const selected = usage?.library;

	const loadInitial = useEffectEvent(refresh);
	useEffect(() => {
		void loadInitial();
	}, []);

	return (
		<section
			className="admin-content-section"
			aria-label="Library Management"
		>
			<ActivitySectionHeading
				title="Library Management"
				description="Browse and manage the libraries shown in the tracker."
			/>
			<div
				className="admin-access-content library-management"
				aria-busy={pending}
			>
				{mode === "list" && (
					<>
						<form
							className="admin-list-tools"
							onSubmit={(event) => {
								event.preventDefault();
								void refresh();
							}}
						>
							<div className="admin-feature-search">
								<SearchBar
									query={search}
									size="md"
									placeholder="Search libraries, languages or repositories"
									aria-label="Search libraries"
									onChange={setSearch}
								/>
							</div>
							<IconButton
								aria-label="Apply search or reload libraries"
								title="Apply search or reload libraries"
								type="submit"
								icon={RefreshIcon}
								variant="secondary"
								loading={pending}
								size="md"
							/>
							<Button
								type="button"
								variant="primary"
								text="Add library"
								disabled={readOnly || pending}
								onClick={() => setMode("create")}
								size="md"
							/>
						</form>
						<Switch
							label="Show archived libraries"
							checked={showArchived}
							disabled={pending}
							onChange={(archived) =>
								void changeArchiveFilter(archived)
							}
						/>
						{catalog && (
							<>
								{catalog.truncated && (
									<p className="muted" role="status">
										Showing the first 100 matches. Refine
										your search to see others.
									</p>
								)}
								{catalog.libraries.length === 0 && (
									<p className="muted" role="status">
										No{" "}
										{showArchived ? "archived" : "active"}{" "}
										libraries found.
									</p>
								)}
								<div
									className="publication-list"
									role="region"
									aria-label="Libraries"
									tabIndex={0}
								>
									{catalog.libraries.map((library) => {
										const url = repositoryLink(
											library.repositoryUrl,
										);
										const LanguageIcon = getLanguageIcon(
											library.language,
										);
										return (
											<Card
												key={library.id}
												padding={12}
												className="library-management-row"
											>
												<div className="library-management-identity">
													<div className="library-cell library-management-name">
														<span
															role="img"
															aria-label={
																library.language
															}
															title={
																library.language
															}
														>
															<LanguageIcon
																size={20}
																className="library-language-icon"
															/>
														</span>
														<Text
															variant="text-md/semibold"
															tag="strong"
														>
															{library.name}
														</Text>
													</div>
													<Text
														variant="text-sm/normal"
														color="text-subtle"
														tag="p"
													>
														<TrackerCount
															library={library}
														/>
													</Text>
												</div>
												<div className="library-management-actions">
													<Chip
														text={
															library.isActive
																? "Active"
																: "Archived"
														}
														variant={
															library.isActive
																? "blurpleDark"
																: "grayDark"
														}
													/>
													{url && (
														<ActionTooltipButton
															type="button"
															size="sm"
															variant="secondary"
															icon={GitHubIcon}
															tooltip="Open repository"
															aria-label={
																"Open repository for " +
																library.name
															}
															onClick={() =>
																void openActivityLink(
																	url,
																).catch(
																	(cause) =>
																		onError(
																			cause,
																			"Couldn't open repository",
																		),
																)
															}
														/>
													)}
													<ActionTooltipButton
														type="button"
														size="sm"
														variant="secondary"
														icon={AnalyticsIcon}
														disabled={pending}
														tooltip="View usage"
														aria-label={
															"View usage for " +
															library.name
														}
														onClick={() =>
															void showUsage(
																library.id,
															)
														}
													/>
													{renderEditButton(library)}
													{renderLifecycleActions(
														library,
													)}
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
						<form
							onSubmit={(event) => {
								event.preventDefault();
								if (name.trim() && repositoryUrl.trim())
									void create();
							}}
						>
							<Text variant="text-md/semibold" tag="p">
								Add a library
							</Text>
							<p className="muted">
								Use a GitHub repository URL. The new library
								starts as Not started in each tracker.
							</p>
							<TextInput
								label="Library name"
								required={true}
								maxLength={160}
								value={name}
								onChange={setName}
								disabled={pending}
							/>
							<TextInput
								label="GitHub repository"
								required={true}
								type="url"
								maxLength={250}
								value={repositoryUrl}
								onChange={setRepositoryUrl}
								disabled={pending}
							/>
							<div className="library-management-actions">
								<Button
									type="submit"
									size="sm"
									variant="primary"
									text="Add library"
									loading={pending}
									disabled={
										!name.trim() || !repositoryUrl.trim()
									}
								/>
								<Button
									type="button"
									size="sm"
									variant="secondary"
									text="Cancel"
									disabled={pending}
									onClick={() => setMode("list")}
								/>
							</div>
						</form>
					</Card>
				)}
				{selected && usage && mode === "usage" && (
					<Card padding={16} className="library-management-detail">
						<Text variant="text-md/semibold" tag="p">
							{selected.name} · Tracker usage
						</Text>
						<p className="muted">
							<TrackerCount library={selected} />
							{!selected.isActive && " · Archived"}
						</p>
						{usage.trackers.length <
							selected.trackedFeatureCount && (
							<p className="muted">
								Showing the first 100 trackers.
							</p>
						)}
						{usage.trackers.length > 0 && (
							<ul
								className="publication-list library-management-usage"
								aria-label={"Trackers using " + selected.name}
								tabIndex={0}
							>
								{usage.trackers.map((tracker) => (
									<li key={tracker.id}>
										{tracker.title} ·{" "}
										{statusLabels[tracker.status]}
										{!tracker.isActive &&
											" · Inactive tracker"}
									</li>
								))}
							</ul>
						)}
						<div className="library-management-actions">
							{renderEditButton(selected)}
							{renderLifecycleActions(selected)}
							<Button
								type="button"
								size="sm"
								variant="primary"
								text="Back to libraries"
								disabled={pending}
								onClick={() => setMode("list")}
							/>
						</div>
					</Card>
				)}
				<Modal
					open={metadata !== null}
					onClose={closeMetadata}
					dismissable={!pending}
					size="sm"
				>
					<ModalHeader
						title="Edit library"
						subtitle={metadata?.originalName}
					/>
					<ModalBody>
						{metadata && (
							<form
								className="form-stack"
								ref={metadataForm}
								onSubmit={(event) => {
									event.preventDefault();
									void saveMetadata();
								}}
							>
								<TextInput
									label="Library name"
									required
									maxLength={160}
									value={metadata.name}
									onChange={(value) =>
										updateMetadata("name", value)
									}
									disabled={pending}
								/>
								<TextInput
									label="GitHub repository"
									type="url"
									maxLength={250}
									value={metadata.repositoryUrl ?? ""}
									description="Leave blank to remove the repository URL."
									onChange={(value) =>
										updateMetadata("repositoryUrl", value)
									}
									disabled={pending}
								/>
								<TextInput
									label="Language"
									required
									maxLength={80}
									value={metadata.language}
									onChange={(value) =>
										updateMetadata("language", value)
									}
									disabled={pending}
								/>
								{metadataError && (
									<Text
										variant="text-sm/medium"
										color="none"
										tag="p"
										role="alert"
										className="activity-dialog-error"
									>
										{metadataError}
									</Text>
								)}
							</form>
						)}
					</ModalBody>
					<ModalActionBar
						actions={[
							{
								text: "Cancel",
								variant: "secondary",
								disabled: pending,
								onClick: closeMetadata,
							},
							{
								text: "Save changes",
								variant: "primary",
								loading: pending,
								disabled:
									metadataStale ||
									!metadata?.name.trim() ||
									!metadata?.language.trim(),
								onClick: () =>
									metadataForm.current?.requestSubmit(),
							},
						]}
					/>
				</Modal>
				<Modal
					open={changePreview !== null}
					onClose={closeChange}
					dismissable={!pending}
					role="alertdialog"
					size="sm"
				>
					<ModalHeader
						title={
							changePreview?.action === "delete"
								? "Permanently delete library?"
								: changePreview?.action === "restore"
									? "Restore library?"
									: "Archive library?"
						}
						subtitle={changePreview?.library.name}
					/>
					<ModalBody>
						{changePreview && (
							<Text variant="text-md/normal" tag="p">
								{changePreview.action === "archive"
									? `This removes the library from active tracking in ${changePreview.library.activeFeatureCount} ${changePreview.library.activeFeatureCount === 1 ? "tracker" : "trackers"}. Existing tracker entries and history are kept.`
									: changePreview.action === "restore"
										? "This brings the library back into active tracking and keeps its history. Trackers added since archiving get a Not Started entry."
										: `This permanently deletes the library and its ${changePreview.library.trackedFeatureCount} tracker ${changePreview.library.trackedFeatureCount === 1 ? "entry" : "entries"}, including PRs, releases, and history. Trackers and bots stay, but linked bots will no longer point to this library. This cannot be undone.`}
							</Text>
						)}
						{changeError && (
							<Text
								variant="text-sm/medium"
								color="none"
								tag="p"
								role="alert"
								className="activity-dialog-error"
							>
								{changeError}
							</Text>
						)}
					</ModalBody>
					<ModalActionBar
						actions={[
							{
								text: "Cancel",
								variant: "secondary",
								disabled: pending,
								onClick: closeChange,
							},
							{
								text: changePreview
									? libraryActionLabel[changePreview.action] +
										" library"
									: "Confirm",
								variant:
									changePreview?.action === "restore"
										? "primary"
										: "critical-primary",
								loading: pending,
								disabled: !!changeError,
								onClick: () => void confirmChange(),
							},
						]}
					/>
				</Modal>
			</div>
		</section>
	);
}
