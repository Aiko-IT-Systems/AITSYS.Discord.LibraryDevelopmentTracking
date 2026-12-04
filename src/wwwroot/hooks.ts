import { useMemo, useRef, useState, type SubmitEvent } from "react";
import { describeActivityError, HttpError } from "./auth";
import type { FeatureMedia, FeatureReference, FeatureVisibility, Library, LibraryEditField } from "./functions";

type ActivityJsonFetcher = <T>(
	input: RequestInfo | URL,
	init?: RequestInit,
) => Promise<T>;

type LibraryEditorOptions = {
	hasTracker: boolean;
	editPresence: { start: (id: string) => Promise<boolean>; stop: () => void };
	clearError: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	reloadTrackers: () => Promise<unknown>;
};

type TrackerLoader = (
	preserve?: boolean,
	targetCustomId?: string | null,
	background?: boolean,
) => Promise<boolean>;

type PendingFeatureMedia = { id: string; file: File; description: string; isPublic: boolean };

type FeatureAdminOptions = {
	fetchActivityJson: ActivityJsonFetcher;
	loadTrackers: TrackerLoader;
	showError: (cause: unknown, title?: string) => void;
	clearError: () => void;
};

export function useFeatureAdmin({
	fetchActivityJson,
	loadTrackers,
	showError,
	clearError,
}: FeatureAdminOptions) {
	const [adminStatus, setAdminStatus] = useState("");
	const [featureVisibility, setFeatureVisibility] = useState<
		FeatureVisibility[]
	>([]);
	const [adminFeatureSearch, setAdminFeatureSearch] = useState("");
	const [featureEditId, setFeatureEditId] = useState<string | null>(null);
	const featureEditRevision = useRef<number | undefined>(undefined);
	const savedFeaturePayload = useRef<string | null>(null);
	const [featureEditIsNew, setFeatureEditIsNew] = useState(false);
	const [featureEditTitle, setFeatureEditTitle] = useState("");
	const [featureEditDescription, setFeatureEditDescription] = useState("");
	const [featureEditDate, setFeatureEditDate] = useState("");
	const [featureEditIsActive, setFeatureEditIsActive] = useState(false);
	const [featureEditIsPublic, setFeatureEditIsPublic] = useState(false);
	const [featureEditGremlinDocumentationCommitUrl, setFeatureEditGremlinDocumentationCommitUrl] = useState("");
	const [featureEditDocumentationPullRequestUrl, setFeatureEditDocumentationPullRequestUrl] = useState("");
	const [featureEditAnnouncementUrl, setFeatureEditAnnouncementUrl] = useState("");
	const [featureEditMedia, setFeatureEditMedia] = useState<FeatureMedia[]>([]);
	const [featureEditPendingFiles, setFeatureEditPendingFiles] = useState<PendingFeatureMedia[]>([]);
	const [featureEditRemovedMediaIds, setFeatureEditRemovedMediaIds] = useState<string[]>([]);
	const [featureEditBusy, setFeatureEditBusy] = useState(false);
	const featureSaveInFlight = useRef(false);
	const [featureDeleteTarget, setFeatureDeleteTarget] = useState<FeatureVisibility | null>(null);
	const [featureDeleteBusy, setFeatureDeleteBusy] = useState(false);
	const [featureDeleteError, setFeatureDeleteError] = useState("");
	const featureDeleteInFlight = useRef(false);
	const featureMediaVisibilityOriginal = useRef(new Map<string, boolean>());
	const [publicationLoading, setPublicationLoading] = useState(false);
	const featureVisibilityRequestId = useRef(0);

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

	function openFeatureDelete(feature: FeatureVisibility) {
		setFeatureDeleteError("");
		setFeatureDeleteTarget(feature);
	}

	function closeFeatureDelete() {
		if (!featureDeleteInFlight.current) setFeatureDeleteTarget(null);
	}

	async function deleteFeature() {
		const target = featureDeleteTarget;
		if (featureDeleteInFlight.current || !target?.revision) return;
		featureDeleteInFlight.current = true;
		setFeatureDeleteBusy(true);
		setFeatureDeleteError("");
		setAdminStatus("");
		clearError();
		try {
			const result = await fetchActivityJson<{ attachmentCleanupFailures: number }>(
				`/api/admin/tracker/features/${encodeURIComponent(target.id)}?${new URLSearchParams({ revision: String(target.revision) })}`,
				{ method: "DELETE" },
			);
			++featureVisibilityRequestId.current;
			setFeatureVisibility((current) => current.filter((feature) => feature.id !== target.id));
			setFeatureDeleteTarget(null);
			setAdminStatus(result.attachmentCleanupFailures
				? `Tracker deleted. ${result.attachmentCleanupFailures} attachment files still need cleanup.`
				: "Tracker deleted.");
			await Promise.all([loadFeatureVisibility(), loadTrackers(true, null, false)]);
		} catch (cause) {
			setFeatureDeleteError(cause instanceof HttpError && cause.status === 405
				? "This Activity server doesn’t support tracker deletion yet (405). Reopen the Activity after the server is updated."
				: describeActivityError(cause, "Couldn't delete this tracker."));
			if (cause instanceof HttpError && (cause.status === 409 || cause.status === 404))
				await loadFeatureVisibility();
		} finally {
			featureDeleteInFlight.current = false;
			setFeatureDeleteBusy(false);
		}
	}

	function beginFeatureEdit(feature: FeatureVisibility) {
		featureEditRevision.current = feature.revision;
		savedFeaturePayload.current = null;
		setFeatureEditIsNew(false);
		setFeatureEditId(feature.id);
		setFeatureEditTitle(feature.title);
		setFeatureEditDescription(feature.description ?? "");
		setFeatureEditDate(feature.discordReleaseDate ?? "");
		setFeatureEditIsActive(feature.isActive);
		setFeatureEditIsPublic(feature.isPublic);
		setFeatureEditGremlinDocumentationCommitUrl(feature.references.find((reference) => reference.kind === "GremlinDocumentationCommit")?.url ?? "");
		setFeatureEditDocumentationPullRequestUrl(feature.references.find((reference) => reference.kind === "DocumentationPullRequest")?.url ?? "");
		setFeatureEditAnnouncementUrl(feature.references.find((reference) => reference.kind === "Announcement")?.url ?? "");
		setFeatureEditMedia(feature.media);
		featureMediaVisibilityOriginal.current = new Map(feature.media.map((media) => [media.id, media.isPublic]));
		setFeatureEditPendingFiles([]);
		setFeatureEditRemovedMediaIds([]);
	}

	function beginFeatureCreate() {
		featureEditRevision.current = undefined;
		savedFeaturePayload.current = null;
		setFeatureEditId(null);
		setFeatureEditIsNew(true);
		setFeatureEditTitle("");
		setFeatureEditDescription("");
		setFeatureEditDate("");
		setFeatureEditIsActive(false);
		setFeatureEditIsPublic(false);
		setFeatureEditGremlinDocumentationCommitUrl("");
		setFeatureEditDocumentationPullRequestUrl("");
		setFeatureEditAnnouncementUrl("");
		setFeatureEditMedia([]);
		featureMediaVisibilityOriginal.current.clear();
		setFeatureEditPendingFiles([]);
		setFeatureEditRemovedMediaIds([]);
	}

	async function saveFeatureMetadata(event: SubmitEvent<HTMLFormElement>) {
		event.preventDefault();
		if (featureSaveInFlight.current || (!featureEditIsNew && !featureEditId)) return;
		setAdminStatus("");
		clearError();
		featureSaveInFlight.current = true;
		setFeatureEditBusy(true);
		let metadataSaved = false;
		try {
			const references: FeatureReference[] = [
				...(featureEditGremlinDocumentationCommitUrl.trim() ? [{ kind: "GremlinDocumentationCommit" as const, url: featureEditGremlinDocumentationCommitUrl.trim() }] : []),
				...(featureEditDocumentationPullRequestUrl.trim() ? [{ kind: "DocumentationPullRequest" as const, url: featureEditDocumentationPullRequestUrl.trim() }] : []),
				...(featureEditAnnouncementUrl.trim() ? [{ kind: "Announcement" as const, url: featureEditAnnouncementUrl.trim() }] : []),
			];
			const payload = {
				title: featureEditTitle.trim(),
				description: featureEditDescription.trim() || null,
				discordReleaseDate: featureEditDate || null,
				isActive: featureEditIsActive,
				isPublic: featureEditIsPublic,
				references,
			};
			const payloadKey = JSON.stringify(payload);
			let targetFeatureId = featureEditId;
			if (featureEditIsNew) {
				const feature = await fetchActivityJson<{ id: string; customId: string; revision?: number }>(
					"/api/admin/tracker/features",
					{
						method: "POST",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(payload),
					},
				);
				targetFeatureId = feature.id;
				featureEditRevision.current = feature.revision;
				savedFeaturePayload.current = payloadKey;
				metadataSaved = true;
				setFeatureEditIsNew(false);
				setFeatureEditId(feature.id);
				await loadTrackers(false, feature.customId);
			} else if (savedFeaturePayload.current !== payloadKey) {
				const saved = await fetchActivityJson<{ revision?: number } | null>(
					`/api/admin/tracker/features/${encodeURIComponent(featureEditId!)}`,
					{
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify({ ...payload, revision: featureEditRevision.current }),
					},
				);
				featureEditRevision.current = saved?.revision;
				savedFeaturePayload.current = payloadKey;
				metadataSaved = true;
			} else {
				metadataSaved = true;
			}
			if (targetFeatureId && featureEditRemovedMediaIds.length > 0) {
				const removedMediaIds = [...featureEditRemovedMediaIds];
				while (removedMediaIds.length > 0) {
					const id = removedMediaIds[0];
					await fetchActivityJson(`/api/admin/tracker/features/${encodeURIComponent(targetFeatureId)}/media/${encodeURIComponent(id)}`, { method: "DELETE" });
					removedMediaIds.shift();
					setFeatureEditRemovedMediaIds([...removedMediaIds]);
					setFeatureEditMedia((current) => current.filter((media) => media.id !== id));
					featureMediaVisibilityOriginal.current.delete(id);
				}
			}
			if (targetFeatureId) {
				for (const media of featureEditMedia) {
					if (featureEditRemovedMediaIds.includes(media.id) || featureMediaVisibilityOriginal.current.get(media.id) === media.isPublic)
						continue;
					await fetchActivityJson(`/api/admin/tracker/features/${encodeURIComponent(targetFeatureId)}/media/${encodeURIComponent(media.id)}/publication`, {
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify({ isPublic: media.isPublic }),
					});
					featureMediaVisibilityOriginal.current.set(media.id, media.isPublic);
				}
			}
			if (targetFeatureId && featureEditPendingFiles.length > 0) {
				const pendingFiles = [...featureEditPendingFiles];
				while (pendingFiles.length > 0) {
					const pending = pendingFiles[0];
					const body = new FormData();
					body.append("file", pending.file);
					body.append("description", pending.description);
					body.append("isPublic", String(pending.isPublic));
					const media = await fetchActivityJson<FeatureMedia>(`/api/admin/tracker/features/${encodeURIComponent(targetFeatureId)}/media`, { method: "POST", body });
					featureMediaVisibilityOriginal.current.set(media.id, media.isPublic);
					pendingFiles.shift();
					setFeatureEditPendingFiles([...pendingFiles]);
					setFeatureEditMedia((current) => [...current, media]);
				}
			}
			setAdminStatus(featureEditIsNew ? "Feature created." : "Feature settings updated.");
			setFeatureEditId(null);
			await Promise.all([loadFeatureVisibility(), loadTrackers(true)]);
		} catch (cause) {
			showError(
				cause,
				metadataSaved
					? "Tracker saved, but some media changes failed"
					: featureEditIsNew
					? "Couldn't create this feature"
					: "Couldn't update this feature",
			);
		} finally {
			featureSaveInFlight.current = false;
			setFeatureEditBusy(false);
		}
	}

	function cancelFeatureEdit() {
		setFeatureEditId(null);
		setFeatureEditIsNew(false);
		setFeatureEditPendingFiles([]);
		setFeatureEditRemovedMediaIds([]);
	}

	function addFeatureEditFiles(files: FileList | null) {
		if (!files) return;
		const selectedFiles = Array.from(files);
		const available = Math.max(0, 8 - featureEditMedia.length + featureEditRemovedMediaIds.length - featureEditPendingFiles.length);
		const pendingFiles = selectedFiles.slice(0, available).map((file) => ({
			id: crypto.randomUUID(),
			file,
			description: file.name.replace(/\.[^.]+$/, "").slice(0, 300) || "Feature media",
			isPublic: false,
		}));
		setFeatureEditPendingFiles((current) => [...current, ...pendingFiles]);
	}

	function updatePendingFeatureMediaDescription(id: string, description: string) {
		setFeatureEditPendingFiles((current) => current.map((item) => item.id === id ? { ...item, description } : item));
	}

	function toggleFeatureMediaVisibility(mediaId: string) {
		setFeatureEditMedia((current) => current.map((media) => media.id === mediaId ? { ...media, isPublic: !media.isPublic } : media));
	}

	function togglePendingFeatureMediaVisibility(id: string) {
		setFeatureEditPendingFiles((current) => current.map((media) => media.id === id ? { ...media, isPublic: !media.isPublic } : media));
	}

	function removeFeatureEditMedia(mediaId: string) {
		setFeatureEditRemovedMediaIds((current) => current.includes(mediaId) ? current : [...current, mediaId]);
	}

	function removePendingFeatureEditFile(id: string) {
		setFeatureEditPendingFiles((current) => current.filter((item) => item.id !== id));
	}

	const visibleAdminFeatures = useMemo(
		() =>
			featureVisibility.filter((feature) =>
				feature.title
					.toLocaleLowerCase()
					.includes(adminFeatureSearch.trim().toLocaleLowerCase()),
			),
		[featureVisibility, adminFeatureSearch],
	);

	return {
		adminStatus,
		clearAdminStatus: () => setAdminStatus(""),
		setAdminStatus,
		featureVisibility,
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
		featureDeleteTarget,
		featureDeleteBusy,
		featureDeleteError,
		openFeatureDelete,
		closeFeatureDelete,
		deleteFeature,
		publicationLoading,
		loadFeatureVisibility,
		beginFeatureEdit,
		beginFeatureCreate,
		saveFeatureMetadata,
		cancelFeatureEdit,
		visibleAdminFeatures,
	};
}

export type FeatureAdminController = ReturnType<typeof useFeatureAdmin>;

export function useLibraryEditor({
	hasTracker,
	editPresence,
	clearError,
	fetchActivityJson,
	reloadTrackers,
}: LibraryEditorOptions) {
	const [editLibrary, setEditLibrary] = useState<Library | null>(null);
	const [openingLibraryId, setOpeningLibraryId] = useState<string | null>(null);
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

	async function openLibraryEditor(library: Library) {
		if (editLibrary || openingLibrary.current) return;
		openingLibrary.current = true;
		setOpeningLibraryId(library.id);
		try {
			if (!await editPresence.start(library.id)) return;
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
		if (!editLibrary || !hasTracker) return;
		setEditLibraryError(null);
		setEditLibraryFieldErrors({});
		setEditLibraryBusy(true);
		try {
			await fetchActivityJson<void>(
				`/api/tracking/implementations/${encodeURIComponent(editLibrary.id)}/edit`,
				{
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						implementationRevision: editLibrary.implementationRevision,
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
