import type { LibraryEditorController } from "./use-library-editor";
import {
	Modal,
	ModalHeader,
	ModalBody,
	Form,
	Text,
	Select,
	TextInput,
	TextArea,
	ModalActionBar,
} from "@discord/mana";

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
