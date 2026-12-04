import { useMemo, useRef, useState, type ReactNode } from "react";
import {
	BasePopover,
	Button,
	Chip,
	DatePicker,
	Form,
	Heading,
	IconButton,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	PlusIcon,
	RadioGroup,
	SearchBar,
	Select,
	Table,
	TableBody,
	TableCell,
	TableColumn,
	TableHeader,
	TableRow,
	Switch,
	TrashIcon,
	UploadIcon,
	Text,
	TextArea,
	TextInput,
} from "@discord/mana";
import { ActionTooltipButton } from "./action-tooltip-button";
import { openActivityLink, openActivityUserPopout } from "./auth";
import type { PresenceEditor } from "./edit-presence";
import type { FeatureAdminController, LibraryEditorController } from "./hooks";
import {
	ImplementationLink,
	LibraryNotes,
	ViewerAvatar,
	formatDateOnly,
	isOwnLibrary,
	librarySortCollator,
	librarySortOptions,
	parseDateOnly,
	statuses,
	type Library,
	type LibrarySortOption,
	type TrackerDetails,
	type ImplementationAudit,
	LibraryLink,
} from "./functions";
import {
	AuditLogIcon,
	EditIcon,
	LibrarySortIcon,
	PublicFeatureIcon,
	PrivateFeatureIcon,
	RefreshIcon,
	getLanguageIcon,
} from "./icons";

type LibrariesTableProps = {
	tracker: TrackerDetails;
	canEditLibrary: (library: Library) => boolean;
	onEditLibrary: (library: Library) => void;
	busyEditors: Record<string, PresenceEditor>;
	openingLibraryId: string | null;
	onOpenLibraryAudit: (library: Library) => void;
	canFilterOwn: boolean;
	ownLibraryNames: string[];
	viewerId: string;
};

export function LibrariesTable({
	tracker,
	canEditLibrary,
	onEditLibrary,
	busyEditors,
	openingLibraryId,
	onOpenLibraryAudit,
	canFilterOwn,
	ownLibraryNames,
	viewerId,
}: LibrariesTableProps) {
	const [librarySearch, setLibrarySearch] = useState("");
	const [librarySort, setLibrarySort] =
		useState<LibrarySortOption>("name-ascending");
	const ownLibrariesFilterStorageKey = `library-tracking:show-only-my-libraries:${viewerId}`;
	const [ownLibrariesFilter, setOwnLibrariesFilter] = useState(() => {
		if (!canFilterOwn) return false;
		try {
			return (
				window.localStorage.getItem(ownLibrariesFilterStorageKey) ===
				"true"
			);
		} catch {
			return false;
		}
	});
	const updateOwnLibrariesFilter = (enabled: boolean) => {
		if (!canFilterOwn) return;
		setOwnLibrariesFilter(enabled);
		try {
			window.localStorage.setItem(
				ownLibrariesFilterStorageKey,
				String(enabled),
			);
		} catch {
			// Keep the in-memory toggle usable when browser storage is unavailable.
		}
	};
	const [librarySortMenuOpen, setLibrarySortMenuOpen] = useState(false);
	const librarySortButtonRef = useRef<HTMLButtonElement>(null);
	const libraryQuery = librarySearch.trim().toLocaleLowerCase();
	const sortedLibraries = useMemo(
		() =>
			[...tracker.libraries]
				.filter(
					(library) =>
						(!(canFilterOwn && ownLibrariesFilter) ||
							isOwnLibrary(library, ownLibraryNames)) &&
						(!libraryQuery ||
							library.name
								.toLocaleLowerCase()
								.includes(libraryQuery) ||
							library.language
								.toLocaleLowerCase()
								.includes(libraryQuery)),
				)
				.sort((a, b) => {
					let comparison: number;
					switch (librarySort) {
						case "name-ascending":
						case "name-descending":
							comparison = librarySortCollator.compare(
								a.name,
								b.name,
							);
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
					return librarySort.endsWith("ascending")
						? comparison
						: -comparison;
				}),
		[
			tracker.libraries,
			libraryQuery,
			librarySort,
			ownLibrariesFilter,
			canFilterOwn,
			ownLibraryNames,
		],
	);
	return (
		<section className="surface libraries-panel">
			<header className="surface-heading">
				<div>
					<Heading level={2}>Libraries</Heading>
					<Text variant="text-sm/normal" color="text-subtle" tag="p">
						Implementation state for this feature
					</Text>
				</div>
				<div className="library-table-controls">
					<Switch
						label="Show only my libraries"
						checked={ownLibrariesFilter}
						onChange={updateOwnLibrariesFilter}
						disabled={!canFilterOwn}
					/>
					<SearchBar
						className="library-search"
						query={librarySearch}
						onChange={setLibrarySearch}
						onClear={() => setLibrarySearch("")}
						placeholder="Search libraries"
						aria-label="Search libraries"
						size="sm"
					/>
					<Button
						ref={librarySortButtonRef}
						className="library-sort-trigger"
						variant="secondary"
						text="Sort"
						icon={LibrarySortIcon}
						aria-label="Sort libraries"
						aria-haspopup="dialog"
						aria-expanded={librarySortMenuOpen}
						onClick={() => setLibrarySortMenuOpen((open) => !open)}
						size="sm"
					/>
					<BasePopover
						targetElementRef={librarySortButtonRef}
						shouldShow={librarySortMenuOpen}
						onRequestClose={() => setLibrarySortMenuOpen(false)}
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
								setLibrarySort(value as LibrarySortOption)
							}
						/>
					</BasePopover>
				</div>
			</header>
			<div className="table-wrap">
				<Table stickyHeader>
					<TableHeader>
						<TableRow>
							<TableColumn className="library-name-column">
								Library
							</TableColumn>
							<TableColumn>Status</TableColumn>
							<TableColumn>Version</TableColumn>
							<TableColumn className="implementation-column">
								Implementation
							</TableColumn>
							<TableColumn className="actions-column">
								Actions
							</TableColumn>
						</TableRow>
					</TableHeader>
					<TableBody>
						{sortedLibraries.length === 0 ? (
							<TableRow>
								<TableCell colSpan={5}>
									No libraries match these filters.
								</TableCell>
							</TableRow>
						) : (
							sortedLibraries.map((library) => {
								const LanguageIcon = getLanguageIcon(
									library.language,
								);
								const canEdit = canEditLibrary(library);
								const editor = canEdit && isOwnLibrary(library, ownLibraryNames) ? busyEditors[library.id] : undefined;
								const editBusy = !!editor || openingLibraryId === library.id;
								return (
									<TableRow key={library.name}>
										<TableCell className="library-name-column">
											<div className="library-cell">
												<LanguageIcon
													size={20}
													className="library-language-icon"
												/>
												<LibraryLink
													library={library}
												/>
											</div>
										</TableCell>
										<TableCell>
											<Chip
												text={library.status}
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
												{library.version || "—"}
											</div>
										</TableCell>
										<TableCell className="implementation-column">
											<ImplementationLink
												library={library}
											/>
										</TableCell>
										<TableCell className="actions-column">
											<div className="library-action-group">
												<ActionTooltipButton
														aria-label={editor ? "Edit library unavailable while someone else is editing" : "Edit library"}
														tooltip={editor ? `${editor.displayName ?? editor.username} is editing this row` : "Edit library"}
														variant="primary"
														size="sm"
														icon={EditIcon}
														disabled={!canEdit || editBusy}
														loading={editBusy}
														onClick={() => {
															if (canEdit && !editBusy)
																onEditLibrary(
																	library,
																);
													}}
												/>
												<ActionTooltipButton
														aria-label="View implementation history"
														tooltip="View implementation history"
														variant="secondary"
														size="sm"
														icon={AuditLogIcon}
														disabled={!canEdit}
														onClick={() => {
															if (canEdit)
																void onOpenLibraryAudit(
																	library,
																);
													}}
												/>
												<LibraryNotes
													name={library.name}
													note={library.notes}
												/>
												{canFilterOwn && <span className="library-editor-avatar-slot" aria-hidden={editor ? undefined : true}>
													{editor && <ViewerAvatar viewer={editor} editing className="library-editor-avatar"
														onError={(cause) => console.warn("Couldn't open the editing member's profile", cause)} />}
												</span>}
											</div>
										</TableCell>
									</TableRow>
								);
							})
						)}
					</TableBody>
				</Table>
			</div>
		</section>
	);
}

type TrackerAdminPanelProps = {
	controller: FeatureAdminController;
	children?: ReactNode;
};

const adminTrackerFilters = [
	{ value: "all", label: "All trackers" },
	{ value: "active", label: "Active" },
	{ value: "inactive", label: "Inactive" },
	{ value: "public", label: "Public" },
	{ value: "private", label: "Private" },
] as const;

type AdminTrackerFilter = (typeof adminTrackerFilters)[number]["value"];

export function TrackerAdminPanel({ controller, children }: TrackerAdminPanelProps) {
	const [trackerFilter, setTrackerFilter] = useState<AdminTrackerFilter>("all");
	const featureMediaInputRef = useRef<HTMLInputElement>(null);
	const {
		featureVisibility,
		featureDeleteTarget,
		featureDeleteBusy,
		featureDeleteError,
		openFeatureDelete,
		closeFeatureDelete,
		deleteFeature,
		adminFeatureSearch,
		setAdminFeatureSearch,
		featureEditId,
		featureEditIsNew,
		featureEditTitle,
		setFeatureEditTitle,
		featureEditDescription,
		setFeatureEditDescription,
		featureEditDate,
		setFeatureEditDate,
		featureEditIsActive,
		setFeatureEditIsActive,
		featureEditIsPublic,
		setFeatureEditIsPublic,
		featureEditGremlinDocumentationCommitUrl,
		setFeatureEditGremlinDocumentationCommitUrl,
		featureEditDocumentationPullRequestUrl,
		setFeatureEditDocumentationPullRequestUrl,
		featureEditAnnouncementUrl,
		setFeatureEditAnnouncementUrl,
		featureEditMedia,
		featureEditPendingFiles,
		featureEditRemovedMediaIds,
		addFeatureEditFiles,
		updatePendingFeatureMediaDescription,
		toggleFeatureMediaVisibility,
		togglePendingFeatureMediaVisibility,
		removeFeatureEditMedia,
		removePendingFeatureEditFile,
		featureEditBusy,
		publicationLoading,
		loadFeatureVisibility,
		beginFeatureEdit,
		beginFeatureCreate,
		saveFeatureMetadata,
		cancelFeatureEdit,
		visibleAdminFeatures,
	} = controller;

	const editing = featureEditIsNew || featureEditId !== null;
	const filteredFeatures = visibleAdminFeatures.filter((feature) => {
		switch (trackerFilter) {
			case "active": return feature.isActive;
			case "inactive": return !feature.isActive;
			case "public": return feature.isPublic;
			case "private": return !feature.isPublic;
			default: return true;
		}
	});
	const editingFeature = featureVisibility.find((feature) => feature.id === featureEditId);
	const editingOutsideFilter = editingFeature && !filteredFeatures.some((feature) => feature.id === featureEditId);
	const displayedFeatures = editingOutsideFilter ? [editingFeature, ...filteredFeatures] : filteredFeatures;

	function renderFeatureEditForm() {
		const featureMediaCount =
			featureEditMedia.length -
			featureEditRemovedMediaIds.length +
			featureEditPendingFiles.length;
		const canAddFeatureMedia = !featureEditBusy && featureMediaCount < 8;

		return (
			<form
				className="feature-edit-form"
				id="tracker-edit-form"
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
				<TextInput
					label="Gremlin documentation commit URL (optional)"
					maxLength={500}
					value={featureEditGremlinDocumentationCommitUrl}
					onChange={setFeatureEditGremlinDocumentationCommitUrl}
				/>
				<TextInput
					label="Documentation pull request URL (optional)"
					maxLength={500}
					value={featureEditDocumentationPullRequestUrl}
					onChange={setFeatureEditDocumentationPullRequestUrl}
				/>
				<TextInput
					label="Original Discord announcement or channel URL"
					maxLength={500}
					value={featureEditAnnouncementUrl}
					onChange={setFeatureEditAnnouncementUrl}
				/>
				<section className="feature-media-editor">
					<Text variant="text-md/medium" tag="h3">
						Attachments
					</Text>
					<Text variant="text-sm/normal" color="text-subtle" tag="p">
						Add up to eight images or videos. Images and GIFs can be
						50 MB; videos can be 500 MB.
					</Text>
					<div className="feature-media-upload-controls">
						<Button
							text="Add attachments"
							type="button"
							size="md"
							variant="secondary"
							icon={UploadIcon}
							disabled={!canAddFeatureMedia}
							onClick={() => featureMediaInputRef.current?.click()}
						/>
						<Text
							variant="text-sm/normal"
							color="text-subtle"
							tag="span"
						>
							{featureMediaCount} / 8 attachments
						</Text>
					</div>
					<input
						ref={featureMediaInputRef}
						type="file"
						hidden
						accept="image/png,image/jpeg,image/webp,image/gif,video/mp4,video/webm"
						multiple
						disabled={!canAddFeatureMedia}
						onChange={(event) => {
							addFeatureEditFiles(event.currentTarget.files);
							event.currentTarget.value = "";
						}}
					/>
					<div className="feature-media-grid">
						{featureEditMedia
							.filter(
								(media) =>
									!featureEditRemovedMediaIds.includes(
										media.id,
									),
							)
							.map((media) => (
								<figure
									key={media.id}
									className="feature-media-item"
								>
									{media.contentType.startsWith("video/") ? (
										<video
											src={media.url}
											controls
											preload="metadata"
										/>
									) : (
										<img
											src={media.url}
											alt={media.description}
										/>
									)}
									<figcaption>
										<Text
											variant="text-sm/normal"
											tag="span"
										>
											{media.description}
										</Text>
										<div className="feature-media-actions">
											<IconButton
												aria-label={media.isPublic ? "Make attachment private" : "Make attachment public"}
												title={media.isPublic ? "Public attachment" : "Private attachment"}
												size="sm"
												variant={media.isPublic ? "primary" : "secondary"}
												icon={media.isPublic ? PublicFeatureIcon : PrivateFeatureIcon}
												disabled={featureEditBusy}
												onClick={() => toggleFeatureMediaVisibility(media.id)}
											/>
											<IconButton
												aria-label="Remove attachment"
												title="Remove attachment"
												size="sm"
												variant="critical-secondary"
												icon={TrashIcon}
												disabled={featureEditBusy}
												onClick={() => removeFeatureEditMedia(media.id)}
											/>
										</div>
									</figcaption>
								</figure>
							))}
						{featureEditPendingFiles.map(
							({ id, file, description, isPublic }) => (
								<div className="feature-media-pending" key={id}>
									<Text variant="text-sm/normal" tag="span">
										{file.name}
									</Text>
									<TextInput
										label="Description"
										required
										maxLength={300}
										value={description}
										onChange={(value) =>
											updatePendingFeatureMediaDescription(
												id,
												value,
											)
										}
									/>
									<div className="feature-media-actions">
										<IconButton
											aria-label={isPublic ? "Make attachment private" : "Make attachment public"}
											title={isPublic ? "Public attachment" : "Private attachment"}
											size="sm"
											variant="secondary"
											icon={isPublic ? PublicFeatureIcon : PrivateFeatureIcon}
											disabled={featureEditBusy}
											onClick={() => togglePendingFeatureMediaVisibility(id)}
										/>
										<IconButton
											aria-label="Remove attachment"
											title="Remove attachment"
											size="sm"
											variant="critical-secondary"
											icon={TrashIcon}
											disabled={featureEditBusy}
											onClick={() => removePendingFeatureEditFile(id)}
										/>
									</div>
								</div>
							),
						)}
					</div>
				</section>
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
						size="sm"
						variant="secondary"
						disabled={featureEditBusy}
						onClick={cancelFeatureEdit}
					/>
					<Button
						text={
							featureEditIsNew ? "Create tracker" : "Save changes"
						}
						size="sm"
						variant="primary"
						type="submit"
						loading={featureEditBusy}
						disabled={featureEditBusy || !featureEditTitle.trim()}
					/>
				</div>
			</form>
		);
	}

	return (
		<section className="admin-page" aria-labelledby="admin-page-heading">
			<header className="admin-page-header">
				<Heading level={1} id="admin-page-heading">Administration</Heading>
				<Text variant="text-md/normal" color="text-subtle" tag="p">
					Manage settings and access for this Activity.
				</Text>
			</header>
			<details className="tracker-media-details admin-access-section">
				<summary className="tracker-media-summary">
					<span className="tracker-media-summary-copy">
						<Text variant="text-md/semibold" tag="span">Tracker access</Text>
						<Text variant="text-sm/normal" color="text-subtle" tag="span" aria-live="polite">
							{publicationLoading ? "Refreshing trackers…" : `${filteredFeatures.length} of ${featureVisibility.length} trackers`}
						</Text>
					</span>
					<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
				</summary>
				<div className="admin-access-content">
					<div className="admin-list-tools">
						<div className="admin-feature-search">
							<SearchBar
								query={adminFeatureSearch}
								placeholder="Search features"
								aria-label="Search feature access settings"
								size="md"
								onChange={(query) =>
									setAdminFeatureSearch(query)
								}
							/>
						</div>
						<Select<AdminTrackerFilter>
							label="Filter trackers"
							options={[...adminTrackerFilters]}
							value={trackerFilter}
							onChange={setTrackerFilter}
							className="admin-feature-filter"
						/>
						<IconButton
							aria-label="Refresh tracker list"
							size="sm"
							icon={RefreshIcon}
							title="Refresh tracker list"
							variant="secondary"
							loading={publicationLoading}
							onClick={() => void loadFeatureVisibility()}
						/>
						<Button
							text="Add tracker"
							icon={PlusIcon}
							size="sm"
							variant={editing ? "secondary" : "primary"}
							disabled={featureEditBusy || editing}
							onClick={beginFeatureCreate}
						/>
					</div>
					<div className="publication-list" role="region" aria-label="Tracker list" aria-busy={publicationLoading} tabIndex={0}>
						{featureEditIsNew && (
							<div
								id="new-tracker-draft"
								className="publication-row"
								data-active={featureEditIsActive}
								data-draft="true"
							>
								<div className="publication-title">
									<strong>
										{featureEditTitle || "New tracker"}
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
						{displayedFeatures.map((feature) => {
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
								: (feature.description ?? "");
							return (
								<div
									className="publication-row"
									data-active={isActive}
									data-editing={isEditing}
									key={feature.id}
								>
									<div className="publication-title">
										<strong>{title}</strong>
										{isEditing && editingOutsideFilter && <span>Editing a tracker outside the current filter.</span>}
										<span>
											{description ||
												"No description provided."}
										</span>
									</div>
									<div className="feature-access-summary">
										<Chip text={isActive ? "Active" : "Inactive"} variant={isActive ? "greenDark" : "grayDark"} />
										<Chip
											text={isPublic ? "Public" : "Private"}
											icon={isPublic ? PublicFeatureIcon : undefined}
											variant="grayDark"
										/>
										<IconButton
											aria-label={`Edit ${feature.title}`}
											aria-expanded={isEditing}
											aria-controls={isEditing ? "tracker-edit-form" : undefined}
											title={`Edit ${feature.title}`}
											size="sm"
											variant="secondary"
											icon={EditIcon}
											disabled={
												featureEditBusy ||
												editing
											}
											onClick={() =>
												beginFeatureEdit(feature)
											}
										/>
										<IconButton
											aria-label={`Delete ${feature.title}`}
											title={`Delete ${feature.title}`}
											size="sm"
											variant="critical-primary"
											icon={TrashIcon}
											disabled={editing || featureDeleteBusy || !feature.revision}
											onClick={() => openFeatureDelete(feature)}
										/>
									</div>
									{isEditing && renderFeatureEditForm()}
								</div>
							);
						})}
						{displayedFeatures.length === 0 &&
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
											? "No trackers match your search or filter."
											: "No trackers yet."}
								</Text>
							)}
					</div>
				</div>
			</details>
			{children}
			<Modal open={featureDeleteTarget !== null} onClose={closeFeatureDelete} dismissable={!featureDeleteBusy} role="alertdialog" size="sm">
				<ModalHeader title="Permanently delete tracker?" subtitle={featureDeleteTarget?.title} />
				<ModalBody>
					<Text variant="text-md/normal" tag="p">
						This deletes the tracker, its references and attachments, and all its library implementation records, PRs, releases, and history. The libraries themselves stay. This cannot be undone.
					</Text>
					{featureDeleteError && (
						<Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{featureDeleteError}</Text>
					)}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: featureDeleteBusy, onClick: closeFeatureDelete },
					{ text: "Delete tracker", variant: "critical-primary", loading: featureDeleteBusy, disabled: !!featureDeleteError, onClick: () => void deleteFeature() },
				]} />
			</Modal>
		</section>
	);
}

type LibraryEditorModalProps = {
	controller: LibraryEditorController;
	statuses: string[];
};

export function LibraryEditorModal({
	controller,
	statuses,
}: LibraryEditorModalProps) {
	const {
		editLibrary,
		closeLibraryEditor,
		editLibraryError,
		editLibraryFieldErrors,
		editTrackingMode,
		setEditTrackingMode,
		editLibraryBusy,
		editPullRequestUrl,
		setEditPullRequestUrl,
		editVersion,
		setEditVersion,
		editManualStatus,
		setEditManualStatus,
		editCommitUrl,
		setEditCommitUrl,
		editNotes,
		setEditNotes,
		editReleaseUrl,
		setEditReleaseUrl,
		clearLibraryEditError,
		submitLibraryEdit,
	} = controller;
	return (
		<Modal
			open={!!editLibrary}
			onClose={() => !editLibraryBusy && closeLibraryEditor()}
			size="md"
		>
			<ModalHeader
				title="Edit implementation"
				subtitle={editLibrary?.name}
			/>
			<ModalBody>
				{editLibrary && (
					<Form
						id="library-edit-form"
						onSubmit={(event) => void submitLibraryEdit(event)}
						className="form-stack"
					>
						{editLibraryError && (
							<Text
								variant="text-sm/normal"
								color="text-feedback-critical"
								tag="p"
								role="alert"
							>
								{editLibraryError}
							</Text>
						)}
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
								Choose Auto to follow a pull request, or select
								a manual status.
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
									clearLibraryEditError("status");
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
								error={!!editLibraryFieldErrors.status}
								required={true}
							/>
							{editLibraryFieldErrors.status && (
								<Text
									variant="text-sm/normal"
									color="text-feedback-critical"
									tag="span"
									role="alert"
								>
									{editLibraryFieldErrors.status}
								</Text>
							)}
						</Text>

						{editTrackingMode === "manual" &&
							editManualStatus === "Released" && (
								<TextInput
									label="Released version"
									maxLength={100}
									value={editVersion}
									onChange={(value) => {
										setEditVersion(value);
										clearLibraryEditError("version");
									}}
									error={editLibraryFieldErrors.version}
									disabled={editManualStatus !== "Released"}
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
									onChange={(value) => {
										setEditReleaseUrl(value);
										clearLibraryEditError("releaseUrl");
									}}
									error={editLibraryFieldErrors.releaseUrl}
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
							{editTrackingMode === "auto" ? " *" : " (optional)"}
						</Text>
						<TextInput
							id="edit-pull-request-url"
							type="url"
							value={editPullRequestUrl}
							onChange={(value) => {
								setEditPullRequestUrl(value);
								clearLibraryEditError("pullRequestUrl");
							}}
							error={editLibraryFieldErrors.pullRequestUrl}
							placeholder="https://github.com/owner/repository/pull/123"
							required={editTrackingMode === "auto"}
							clearable={true}
						/>
						{editTrackingMode === "manual" && (
							<TextInput
								label="Commit URL (optional)"
								type="url"
								value={editCommitUrl}
								onChange={(value) => {
									setEditCommitUrl(value);
									clearLibraryEditError("commitUrl");
								}}
								error={editLibraryFieldErrors.commitUrl}
								placeholder="https://github.com/owner/repository/commit/sha"
								clearable={true}
							/>
						)}
						<TextArea
							label="Private implementation note"
							description="Visible to library developers in the Activity; not shown on the public catalogue."
							rows={4}
							maxLength={4000}
							value={editNotes}
							onChange={(value) => {
								setEditNotes(value);
								clearLibraryEditError("notes");
							}}
							error={editLibraryFieldErrors.notes}
							showCharacterCount={true}
						/>
					</Form>
				)}
			</ModalBody>
			<ModalActionBar
				actions={[
					{
						text: "Cancel",
						variant: "secondary",
						disabled: editLibraryBusy,
						onClick: closeLibraryEditor,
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
	);
}

type AuditLogModalProps = {
	library: Library | null;
	entries: ImplementationAudit[];
	loading: boolean;
	onClose: () => void;
	onError: (cause: unknown, title?: string) => void;
};

export function AuditLogModal({
	library,
	entries,
	loading,
	onClose,
	onError,
}: AuditLogModalProps) {
	return (
		<Modal open={library !== null} onClose={onClose} size="lg">
			<ModalHeader
				title={
					<span className="audit-modal-title">
						<AuditLogIcon />
						Audit Log
					</span>
				}
				subtitle={library?.name ?? ""}
			/>
			<ModalBody>
				<div className="audit-list" aria-live="polite">
					{loading ? (
						<Text
							variant="text-sm/normal"
							color="text-subtle"
							tag="p"
							className="muted"
						>
							Loading history…
						</Text>
					) : entries.length ? (
						entries.map((entry, index) => {
							const actorName = entry.actorName || (entry.source === "github" ? "GitHub automation" : "System");
							const hasValues = Boolean(entry.previousValue || entry.newValue);
							const rowContent = (
								<div className="audit-entry-copy">
									<div className="audit-entry-line">
										<Text variant="text-md/medium" color="text-default" tag="strong">{actorName}</Text>
										<Text variant="text-md/normal" color="text-subtle" tag="span">{entry.summary}</Text>
									</div>
									<Text variant="text-sm/normal" color="text-subtle" tag="span">
										<time dateTime={entry.occurredAt}>{new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" }).format(new Date(entry.occurredAt))}</time>
									</Text>
								</div>
							);
							return (
								<article className="audit-entry" key={`${entry.occurredAt}-${index}`}>
									{entry.actorDiscordUserId ? (
										<button
											className="audit-actor"
											type="button"
											aria-label={`Open ${actorName} Discord profile`}
											title={`Open ${actorName} Discord profile`}
											onClick={(event) => {
												const bounds = event.currentTarget.getBoundingClientRect();
												void openActivityUserPopout(entry.actorDiscordUserId!, Math.round(bounds.left + bounds.width / 2), Math.round(bounds.bottom))
													.catch((cause) => onError(cause, "Couldn't open this Discord profile"));
											}}
										>
											{entry.actorAvatarUrl ? <img src={entry.actorAvatarUrl} alt="" className="audit-actor-avatar" /> : <span className="audit-actor-avatar-fallback" aria-hidden="true">{actorName.slice(0, 1).toUpperCase()}</span>}
										</button>
									) : (
										<span className="audit-source-icon" aria-hidden="true"><AuditLogIcon size={16} /></span>
									)}
									{hasValues ? (
										<details className="audit-entry-details">
											<summary className="audit-entry-summary">
												{rowContent}
												<svg className="audit-entry-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m9 6 6 6-6 6" /></svg>
											</summary>
											<div className="audit-values">
												<span>{entry.previousValue || "—"}</span>
												<span aria-hidden="true">→</span>
												<span>{entry.newValue || "—"}</span>
											</div>
										</details>
									) : (
										<div className="audit-entry-summary">{rowContent}</div>
									)}
								</article>
							);
						})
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
	);
}
