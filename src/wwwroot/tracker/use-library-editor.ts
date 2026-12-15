import type { ActivityJsonFetcher } from "../activity/request-types";
import { useState, useRef, type SubmitEvent } from "react";
import type { Library, LibraryEditField } from "./model";

type LibraryEditorOptions = {
	editPresence: {
		start: (id: string, featureId?: string, signal?: AbortSignal, onBusy?: () => void) => Promise<boolean>;
		stop: () => void;
	};
	clearError: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	reloadTrackers: () => Promise<unknown>;
};

export function useLibraryEditor({
	editPresence,
	clearError,
	fetchActivityJson,
	reloadTrackers,
}: LibraryEditorOptions) {
	const [editLibrary, setEditLibrary] = useState<Library | null>(null);
	const [openingLibraryId, setOpeningLibraryId] = useState<string | null>(
		null,
	);
	const openingLibrary = useRef(false);
	const [editLibraryError, setEditLibraryError] = useState<string | null>(
		null,
	);
	const [editLibraryFieldErrors, setEditLibraryFieldErrors] = useState<
		Partial<Record<LibraryEditField, string>>
	>({});
	const [editTrackingMode, setEditTrackingMode] = useState<"auto" | "manual">(
		"auto",
	);
	const [editLibraryBusy, setEditLibraryBusy] = useState(false);
	const [editPullRequestUrl, setEditPullRequestUrl] = useState("");
	const [editVersion, setEditVersion] = useState("");
	const [editManualStatus, setEditManualStatus] = useState("Not Started");
	const [editCommitUrl, setEditCommitUrl] = useState("");
	const [editNotes, setEditNotes] = useState("");
	const [editReleaseUrl, setEditReleaseUrl] = useState("");

	async function openLibraryEditor(library: Library, featureId?: string, signal?: AbortSignal, onBusy?: () => void) {
		if (editLibrary || openingLibrary.current) return;
		openingLibrary.current = true;
		setOpeningLibraryId(library.id);
		try {
			if (!(await editPresence.start(library.id, featureId, signal, onBusy))) return;
		} finally {
			openingLibrary.current = false;
			setOpeningLibraryId(null);
		}
		clearError();
		setEditLibrary(library);
		setEditLibraryError(null);
		setEditLibraryFieldErrors({});
		const latestRelease = library.releases?.[0];
		setEditTrackingMode(
			!library.manualTracking && library.pullRequest ? "auto" : "manual",
		);
		setEditPullRequestUrl(library.pullRequest?.url ?? "");
		setEditVersion(library.version ?? latestRelease?.version ?? "");
		setEditManualStatus(library.status);
		setEditCommitUrl(library.commitUrl ?? "");
		setEditNotes(library.notes ?? "");
		setEditReleaseUrl(latestRelease?.url ?? "");
	}

	function closeLibraryEditor() {
		editPresence.stop();
		setEditLibrary(null);
	}

	function clearLibraryEditError(field: LibraryEditField) {
		setEditLibraryError(null);
		setEditLibraryFieldErrors((current) => {
			if (!current[field]) return current;
			const next = { ...current };
			delete next[field];
			return next;
		});
	}

	async function submitLibraryEdit(event: SubmitEvent<HTMLFormElement>) {
		event.preventDefault();
		if (!editLibrary) return;
		setEditLibraryError(null);
		setEditLibraryFieldErrors({});
		setEditLibraryBusy(true);
		try {
			await fetchActivityJson<void>(
				`/api/v1/activity/implementations/${encodeURIComponent(editLibrary.id)}`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						implementationRevision:

							editLibrary.implementationRevision,
						libraryRevision: editLibrary.libraryRevision,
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
						notes: editNotes.trim() || null,
						releaseUrl:
							editTrackingMode === "manual" &&
							editManualStatus === "Released"
								? editReleaseUrl.trim() || null
								: null,
					}),
				},
			);
			closeLibraryEditor();
			await reloadTrackers();
		} catch (cause) {
			const message =
				cause instanceof Error ? cause.message : String(cause);
			const parameter = /\(Parameter ['"]([^'"]+)['"]\)/i.exec(
				message,
			)?.[1];
			const fieldByParameter: Record<string, LibraryEditField> = {
				status: "status",
				pullRequestUrl: "pullRequestUrl",
				version: "version",
				releaseUrl: "releaseUrl",
				commitUrl: "commitUrl",
				notes: "notes",
			};
			const field = parameter
				? fieldByParameter[parameter]
				: /select a valid implementation status/i.test(message)
					? "status"
					: undefined;
			const fieldMessage = message
				.replace(/\s*\(Parameter ['"][^'"]+['"]\)\.?$/i, "")
				.trim();
			if (field) {
				setEditLibraryFieldErrors({ [field]: fieldMessage });
			} else {
				setEditLibraryError(message);
			}
		} finally {
			setEditLibraryBusy(false);
		}
	}

	return {
		editLibrary,
		closeLibraryEditor,
		openingLibraryId,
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
		openLibraryEditor,
		clearLibraryEditError,
		submitLibraryEdit,
	};
}

export type LibraryEditorController = ReturnType<typeof useLibraryEditor>;
