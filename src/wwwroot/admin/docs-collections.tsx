import { useEffect, useEffectEvent, useRef, useState } from "react";
import {
	Button,
	IconButton,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Text,
	TextInput,
	TrashIcon,
	UploadIcon,
} from "@discord/mana";
import {
	ActivitySectionHeading,
	ActivitySectionStatus,
} from "../activity/activity-heading";
import { describeActivityError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";

export const docsCollectionsEndpoint = "/api/v1/admin/docs-collections";
export type DocsCollectionSummary = {
	id: string;
	name: string;
	pages: number;
	images: number;
};

type CollectionAction =
	| { kind: "upload" }
	| { kind: "replace" | "delete"; collection: DocsCollectionSummary };

export function DocsCollectionsPanel({
	active,
	readOnly,
	fetchActivityJson,
	onChanged,
}: {
	active: boolean;
	readOnly: boolean;
	fetchActivityJson: ActivityJsonFetcher;
	onChanged: () => void;
}) {
	const [collections, setCollections] = useState<DocsCollectionSummary[] | null>(null);
	const [action, setAction] = useState<CollectionAction | null>(null);
	const [name, setName] = useState("");
	const [file, setFile] = useState<File | null>(null);
	const [listError, setListError] = useState("");
	const [actionError, setActionError] = useState("");
	const [message, setMessage] = useState("");
	const [attempt, setAttempt] = useState(0);
	const [busy, setBusy] = useState(false);
	const input = useRef<HTMLInputElement>(null);
	const pending = useRef(false);
	const loadCollections = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<DocsCollectionSummary[]>(docsCollectionsEndpoint, { signal }));

	useEffect(() => {
		if (!active) return;
		const abort = new AbortController();
		void loadCollections(abort.signal)
			.then((items) => { if (!abort.signal.aborted) setCollections(items); })
			.catch((cause) => { if (!abort.signal.aborted) setListError(describeActivityError(cause)); });
		return () => abort.abort();
	}, [active, attempt]);

	function open(next: CollectionAction) {
		setName(next.kind === "upload" ? "" : next.collection.name);
		setFile(null);
		setActionError("");
		setMessage("");
		setAction(next);
	}

	async function submit() {
		if (!action || readOnly || pending.current) return;
		const deleting = action.kind === "delete";
		if (!deleting && (!file || !name.trim())) return;
		if (!deleting && file && (!file.name.toLowerCase().endsWith(".zip") || file.size < 1 || file.size > 16 * 1024 * 1024)) {
			setActionError("Choose a ZIP file up to 16 MiB.");
			return;
		}

		const endpoint = action.kind === "upload"
			? docsCollectionsEndpoint
			: docsCollectionsEndpoint + "/" + encodeURIComponent(action.collection.id);
		pending.current = true;
		setBusy(true);
		setActionError("");
		try {
			if (deleting) {
				await fetchActivityJson(endpoint, {
					method: "DELETE",
					headers: { "X-Tracker-Docs-Upload": "1" },
				});
				setMessage(action.collection.name + " was deleted.");
			} else {
				const saved = await fetchActivityJson<DocsCollectionSummary>(
					endpoint + "?" + new URLSearchParams({ name: name.trim() }),
					{
						method: action.kind === "upload" ? "POST" : "PUT",
						headers: { "Content-Type": "application/octet-stream", "X-Tracker-Docs-Upload": "1" },
						body: file,
					},
				);
				setMessage(action.kind === "upload"
					? saved.name + " was uploaded. Assign it under Servers → Activity."
					: saved.name + " was replaced. Its server assignments are unchanged.");
			}
			setListError("");
			setAttempt((previous) => previous + 1);
			setAction(null);
			onChanged();
		} catch (cause) {
			setActionError(describeActivityError(cause));
		} finally {
			pending.current = false;
			setBusy(false);
		}
	}

	const deleting = action?.kind === "delete";
	const replacing = action?.kind === "replace";
	const title = deleting ? "Delete collection?" : replacing ? "Replace collection" : "Upload collection";
	return (
		<section className="admin-content-section" aria-label="Docs collections">
			<ActivitySectionHeading
				title="Docs collections"
				description="Upload private documentation, then assign it under Servers → Activity."
				actions={!readOnly && (
					<Button size="sm" text="Upload new" icon={UploadIcon} onClick={() => open({ kind: "upload" })} />
				)}
			/>
			{listError && <ActivitySectionStatus error onRetry={() => {
				setListError("");
				setAttempt((previous) => previous + 1);
			}}>{listError}</ActivitySectionStatus>}
			{message && <ActivitySectionStatus>{message}</ActivitySectionStatus>}
			{collections && collections.length > 0 && (
				<div className="docs-bundle-scroll docs-collections-scroll" role="region" aria-label="Uploaded collections" tabIndex={0}>
					<ul className="docs-collections-list">
						{collections.map((collection) => (
							<li className="docs-collection-row" key={collection.id}>
								<div className="docs-collection-copy">
									<Text variant="text-md/semibold">{collection.name}</Text>
									<Text variant="text-sm/normal" color="text-subtle">{collection.pages} {collection.pages === 1 ? "page" : "pages"} · {collection.images} {collection.images === 1 ? "image" : "images"}</Text>
								</div>
								{!readOnly && (
									<div className="docs-collections-actions">
										<IconButton aria-label={"Replace " + collection.name} title="Replace collection" size="sm" variant="secondary" icon={UploadIcon} onClick={() => open({ kind: "replace", collection })} />
										<IconButton aria-label={"Delete " + collection.name} title="Delete collection" size="sm" variant="critical-secondary" icon={TrashIcon} onClick={() => open({ kind: "delete", collection })} />
									</div>
								)}
							</li>
						))}
					</ul>
				</div>
			)}
			{collections?.length === 0 && <ActivitySectionStatus>No docs collections yet.</ActivitySectionStatus>}
			{!collections && !listError && <ActivitySectionStatus loading>Loading collections…</ActivitySectionStatus>}
			<Modal open={active && !readOnly && action !== null} onClose={() => {
				if (!pending.current) setAction(null);
			}} size="sm">
				<ModalHeader title={title} subtitle={action && action.kind !== "upload" ? action.collection.name : undefined} />
				<ModalBody className="docs-collections-form">
					{action && (deleting ? (
						<Text tag="p" variant="text-sm/normal">This permanently removes the collection. A collection assigned to a server can’t be deleted.</Text>
					) : (
						<>
							<TextInput label="Collection name" value={name} onChange={setName} maxLength={100} disabled={busy} />
							<Text tag="p" variant="text-sm/normal" color="text-subtle">
								Use a ZIP with numbered pages like 01-overview.mdx and images at the root. The numbers set the page order.
							</Text>
							{replacing && <Text tag="p" variant="text-sm/normal" color="text-subtle">This replaces all pages and images without changing server assignments.</Text>}
							<input ref={input} type="file" accept=".zip,application/zip" hidden onChange={(event) => {
								setFile(event.currentTarget.files?.[0] ?? null);
								event.currentTarget.value = "";
								setActionError("");
							}} />
							<div className="docs-collections-actions">
								<Button text="Choose ZIP" icon={UploadIcon} variant="secondary" disabled={busy} onClick={() => input.current?.click()} />
								{file && <Text variant="text-sm/normal" color="text-subtle">{file.name}</Text>}
							</div>
						</>
					))}
					{actionError && <ActivitySectionStatus error>{actionError}</ActivitySectionStatus>}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setAction(null) },
					{
						text: deleting ? "Delete collection" : replacing ? "Replace collection" : "Upload collection",
						variant: deleting ? "critical-primary" : "primary",
						disabled: busy || readOnly || !action || (!deleting && (!file || !name.trim())),
						onClick: () => void submit(),
					},
				]} />
			</Modal>
		</section>
	);
}
