import { useMemo, useRef, useState, type SubmitEvent } from "react";
import type { FeatureVisibility, Library, LibraryEditField } from "./functions";

type ActivityJsonFetcher = <T>(
	input: RequestInfo | URL,
	init?: RequestInit,
) => Promise<T>;

type LibraryEditorOptions = {
	hasTracker: boolean;
	clearError: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	reloadTrackers: () => Promise<unknown>;
};

type TrackerLoader = (
	preserve?: boolean,
	targetCustomId?: string | null,
	background?: boolean,
) => Promise<boolean>;

type FeatureAdminOptions = {
	fetchActivityJson: ActivityJsonFetcher;
	loadTrackers: TrackerLoader;
	showError: (cause: unknown, title?: string) => void;
};

export function useFeatureAdmin({
	fetchActivityJson,
	loadTrackers,
	showError,
}: FeatureAdminOptions) {
	const [adminStatus, setAdminStatus] = useState("");
	const [featureVisibility, setFeatureVisibility] = useState<
		FeatureVisibility[]
	>([]);
	const [adminFeatureSearch, setAdminFeatureSearch] = useState("");
	const [featureEditId, setFeatureEditId] = useState<string | null>(null);
	const [featureEditIsNew, setFeatureEditIsNew] = useState(false);
	const [featureEditTitle, setFeatureEditTitle] = useState("");
	const [featureEditDescription, setFeatureEditDescription] = useState("");
	const [featureEditDate, setFeatureEditDate] = useState("");
	const [featureEditIsActive, setFeatureEditIsActive] = useState(false);
	const [featureEditIsPublic, setFeatureEditIsPublic] = useState(false);
	const [featureEditBusy, setFeatureEditBusy] = useState(false);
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

	async function saveFeatureMetadata(event: SubmitEvent<HTMLFormElement>) {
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
					loadTrackers(false, feature.customId),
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
				await Promise.all([
					loadFeatureVisibility(),
					loadTrackers(true),
				]);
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
		featureEditBusy,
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
	clearError,
	fetchActivityJson,
	reloadTrackers,
}: LibraryEditorOptions) {
	const [editLibrary, setEditLibrary] = useState<Library | null>(null);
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
	const [editRepositoryUrl, setEditRepositoryUrl] = useState("");
	const [editNotes, setEditNotes] = useState("");
	const [editReleaseUrl, setEditReleaseUrl] = useState("");

	function openLibraryEditor(library: Library) {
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
		setEditRepositoryUrl(library.repositoryUrl ?? "");
		setEditNotes(library.notes ?? "");
		setEditReleaseUrl(latestRelease?.url ?? "");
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
				repositoryUrl: "repositoryUrl",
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
		setEditLibrary,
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
		editRepositoryUrl,
		setEditRepositoryUrl,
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
