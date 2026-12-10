import type {
	ActivityJsonFetcher,
	TrackerLoader,
} from "../activity/request-types";
import { useState, useRef, type SubmitEvent, useMemo } from "react";
import type {
	FeatureVisibility,
	FeatureMedia,
	FeatureReference,
} from "../tracker/model";
import {
	gremlinCommitInput,
	gremlinCommitUrl,
} from "../tracker/gremlin-commit";
import { HttpError, describeActivityError } from "../activity/http";

type PendingFeatureMedia = {
	id: string;
	file: File;
	description: string;
	isPublic: boolean;
};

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
	const [featureEditGremlinCommit, setFeatureEditGremlinCommit] =
		useState("");
	const [
		featureEditDocumentationPullRequestUrl,
		setFeatureEditDocumentationPullRequestUrl,
	] = useState("");
	const [featureEditAnnouncementUrl, setFeatureEditAnnouncementUrl] =
		useState("");
	const [featureEditMedia, setFeatureEditMedia] = useState<FeatureMedia[]>(
		[],
	);
	const [featureEditPendingFiles, setFeatureEditPendingFiles] = useState<
		PendingFeatureMedia[]
	>([]);
	const [featureEditRemovedMediaIds, setFeatureEditRemovedMediaIds] =
		useState<string[]>([]);
	const [featureEditBusy, setFeatureEditBusy] = useState(false);
	const featureSaveInFlight = useRef(false);
	const [featureDeleteTarget, setFeatureDeleteTarget] =
		useState<FeatureVisibility | null>(null);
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
				"/api/v1/admin/trackers",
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
			const result = await fetchActivityJson<{
				attachmentCleanupFailures: number;
			}>(
				`/api/v1/admin/trackers/${encodeURIComponent(target.id)}?${new URLSearchParams({ revision: String(target.revision) })}`,
				{ method: "DELETE" },
			);
			++featureVisibilityRequestId.current;
			setFeatureVisibility((current) =>
				current.filter((feature) => feature.id !== target.id),
			);
			setFeatureDeleteTarget(null);
			setAdminStatus(
				result.attachmentCleanupFailures
					? `Tracker deleted. ${result.attachmentCleanupFailures} attachment files still need cleanup.`
					: "Tracker deleted.",
			);
			await Promise.all([
				loadFeatureVisibility(),
				loadTrackers(true, null, false),
			]);
		} catch (cause) {
			setFeatureDeleteError(
				cause instanceof HttpError && cause.status === 405
					? "This Activity server doesn’t support tracker deletion yet (405). Reopen the Activity after the server is updated."
					: describeActivityError(
							cause,
							"Couldn't delete this tracker.",
						),
			);
			if (
				cause instanceof HttpError &&
				(cause.status === 409 || cause.status === 404)
			)
				await loadFeatureVisibility();
		} finally {
			featureDeleteInFlight.current = false;
			setFeatureDeleteBusy(false);
		}
	}

	async function assignGremlinCommit(
		feature: FeatureVisibility,
		sha: string,
	) {
		if (feature.revision === undefined)
			throw new Error(
				"Reload the tracker list before assigning a commit.",
			);
		const link: FeatureReference = {
			kind: "GremlinDocumentationCommit",
			url: gremlinCommitUrl(sha),
		};
		const previousLink = feature.references.find(
			(reference) => reference.kind === link.kind,
		);
		if (previousLink?.url === link.url) return;
		const references = previousLink
			? feature.references.map((reference) =>
					reference.kind === link.kind ? link : reference,
				)
			: [...feature.references, link];
		try {
			const {
				id,
				title,
				description,
				discordReleaseDate,
				isActive,
				isPublic,
				revision,
			} = feature;
			await fetchActivityJson(
				`/api/v1/admin/trackers/${encodeURIComponent(id)}`,
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						title,
						description,
						discordReleaseDate,
						isActive,
						isPublic,
						references,
						revision,
					}),
				},
			);
		} catch (cause) {
			if (
				cause instanceof HttpError &&
				(cause.status === 409 || cause.status === 404)
			)
				await loadFeatureVisibility(true);
			throw cause;
		}
		await Promise.allSettled([
			loadFeatureVisibility(true),
			loadTrackers(true),
		]);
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
		setFeatureEditGremlinCommit(
			gremlinCommitInput(
				feature.references.find(
					(reference) =>
						reference.kind === "GremlinDocumentationCommit",
				)?.url,
			),
		);
		setFeatureEditDocumentationPullRequestUrl(
			feature.references.find(
				(reference) => reference.kind === "DocumentationPullRequest",
			)?.url ?? "",
		);
		setFeatureEditAnnouncementUrl(
			feature.references.find(
				(reference) => reference.kind === "Announcement",
			)?.url ?? "",
		);
		setFeatureEditMedia(feature.media);
		featureMediaVisibilityOriginal.current = new Map(
			feature.media.map((media) => [media.id, media.isPublic]),
		);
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
		setFeatureEditGremlinCommit("");
		setFeatureEditDocumentationPullRequestUrl("");
		setFeatureEditAnnouncementUrl("");
		setFeatureEditMedia([]);
		featureMediaVisibilityOriginal.current.clear();
		setFeatureEditPendingFiles([]);
		setFeatureEditRemovedMediaIds([]);
	}

	async function saveFeatureMetadata(event: SubmitEvent<HTMLFormElement>) {
		event.preventDefault();
		if (
			featureSaveInFlight.current ||
			(!featureEditIsNew && !featureEditId)
		)
			return;
		setAdminStatus("");
		clearError();
		featureSaveInFlight.current = true;
		setFeatureEditBusy(true);
		let metadataSaved = false;
		try {
			const commitUrl = gremlinCommitUrl(featureEditGremlinCommit);
			const references: FeatureReference[] = [
				...(commitUrl
					? [
							{
								kind: "GremlinDocumentationCommit" as const,
								url: commitUrl,
							},
						]
					: []),
				...(featureEditDocumentationPullRequestUrl.trim()
					? [
							{
								kind: "DocumentationPullRequest" as const,
								url: featureEditDocumentationPullRequestUrl.trim(),
							},
						]
					: []),
				...(featureEditAnnouncementUrl.trim()
					? [
							{
								kind: "Announcement" as const,
								url: featureEditAnnouncementUrl.trim(),
							},
						]
					: []),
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
				const feature = await fetchActivityJson<{
					id: string;
					customId: string;
					revision?: number;
				}>("/api/v1/admin/trackers", {
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify(payload),
				});
				targetFeatureId = feature.id;
				featureEditRevision.current = feature.revision;
				savedFeaturePayload.current = payloadKey;
				metadataSaved = true;
				setFeatureEditIsNew(false);
				setFeatureEditId(feature.id);
				await loadTrackers(false, feature.customId);
			} else if (savedFeaturePayload.current !== payloadKey) {
				const saved = await fetchActivityJson<{
					revision?: number;
				} | null>(
					`/api/v1/admin/trackers/${encodeURIComponent(featureEditId!)}`,
					{
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify({
							...payload,
							revision: featureEditRevision.current,
						}),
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
					await fetchActivityJson(
						`/api/v1/admin/trackers/${encodeURIComponent(targetFeatureId)}/media/${encodeURIComponent(id)}`,
						{ method: "DELETE" },
					);
					removedMediaIds.shift();
					setFeatureEditRemovedMediaIds([...removedMediaIds]);
					setFeatureEditMedia((current) =>
						current.filter((media) => media.id !== id),
					);
					featureMediaVisibilityOriginal.current.delete(id);
				}
			}
			if (targetFeatureId) {
				for (const media of featureEditMedia) {
					if (
						featureEditRemovedMediaIds.includes(media.id) ||
						featureMediaVisibilityOriginal.current.get(media.id) ===
							media.isPublic
					)
						continue;
					await fetchActivityJson(
						`/api/v1/admin/trackers/${encodeURIComponent(targetFeatureId)}/media/${encodeURIComponent(media.id)}/visibility`,
						{
							method: "PUT",
							headers: { "Content-Type": "application/json" },
							body: JSON.stringify({ isPublic: media.isPublic }),
						},
					);
					featureMediaVisibilityOriginal.current.set(
						media.id,
						media.isPublic,
					);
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
					const media = await fetchActivityJson<FeatureMedia>(
						`/api/v1/admin/trackers/${encodeURIComponent(targetFeatureId)}/media`,
						{ method: "POST", body },
					);
					featureMediaVisibilityOriginal.current.set(
						media.id,
						media.isPublic,
					);
					pendingFiles.shift();
					setFeatureEditPendingFiles([...pendingFiles]);
					setFeatureEditMedia((current) => [...current, media]);
				}
			}
			setAdminStatus(
				featureEditIsNew
					? "Feature created."
					: "Feature settings updated.",
			);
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
		const available = Math.max(
			0,
			8 -
				featureEditMedia.length +
				featureEditRemovedMediaIds.length -
				featureEditPendingFiles.length,
		);
		const pendingFiles = selectedFiles.slice(0, available).map((file) => ({
			id: crypto.randomUUID(),
			file,
			description:
				file.name.replace(/\.[^.]+$/, "").slice(0, 300) ||
				"Feature media",
			isPublic: false,
		}));
		setFeatureEditPendingFiles((current) => [...current, ...pendingFiles]);
	}

	function updatePendingFeatureMediaDescription(
		id: string,
		description: string,
	) {
		setFeatureEditPendingFiles((current) =>
			current.map((item) =>
				item.id === id ? { ...item, description } : item,
			),
		);
	}

	function toggleFeatureMediaVisibility(mediaId: string) {
		setFeatureEditMedia((current) =>
			current.map((media) =>
				media.id === mediaId
					? { ...media, isPublic: !media.isPublic }
					: media,
			),
		);
	}

	function togglePendingFeatureMediaVisibility(id: string) {
		setFeatureEditPendingFiles((current) =>
			current.map((media) =>
				media.id === id
					? { ...media, isPublic: !media.isPublic }
					: media,
			),
		);
	}

	function removeFeatureEditMedia(mediaId: string) {
		setFeatureEditRemovedMediaIds((current) =>
			current.includes(mediaId) ? current : [...current, mediaId],
		);
	}

	function removePendingFeatureEditFile(id: string) {
		setFeatureEditPendingFiles((current) =>
			current.filter((item) => item.id !== id),
		);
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
		featureEditGremlinCommit,
		setFeatureEditGremlinCommit,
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
		assignGremlinCommit,
		beginFeatureEdit,
		beginFeatureCreate,
		saveFeatureMetadata,
		cancelFeatureEdit,
		visibleAdminFeatures,
	};
}

export type FeatureAdminController = ReturnType<typeof useFeatureAdmin>;
