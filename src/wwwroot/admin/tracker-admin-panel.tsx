import type { FeatureAdminController } from "./use-feature-admin";
import { type ReactNode, useState, useRef } from "react";
import {
	TextInput,
	TextArea,
	DatePicker,
	Text,
	Button,
	UploadIcon,
	IconButton,
	TrashIcon,
	Switch,
	Heading,
	SearchBar,
	Select,
	PlusIcon,
	Chip,
	Modal,
	ModalHeader,
	ModalBody,
	ModalActionBar,
} from "@discord/mana";
import { parseDateOnly, formatDateOnly } from "../tracker/field-values";
import { PublicFeatureIcon, PrivateFeatureIcon, RefreshIcon, EditIcon } from "../icons";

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
					Manage settings and access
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
							size="md"
							icon={RefreshIcon}
							title="Refresh tracker list"
							variant="secondary"
							loading={publicationLoading}
							onClick={() => void loadFeatureVisibility()}
						/>
						<Button
							text="Add tracker"
							icon={PlusIcon}
							size="md"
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
