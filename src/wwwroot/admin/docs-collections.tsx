import { useEffect, useRef, useState } from "react";
import { Button, Text, TextInput, UploadIcon } from "@discord/mana";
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

export function DocsCollectionsPanel({
	active,
	readOnly,
	fetchActivityJson,
}: {
	active: boolean;
	readOnly: boolean;
	fetchActivityJson: ActivityJsonFetcher;
}) {
	const [collections, setCollections] = useState<DocsCollectionSummary[] | null>(null);
	const [name, setName] = useState("");
	const [file, setFile] = useState<File | null>(null);
	const [error, setError] = useState("");
	const [message, setMessage] = useState("");
	const [attempt, setAttempt] = useState(0);
	const [busy, setBusy] = useState(false);
	const input = useRef<HTMLInputElement>(null);
	const request = useRef(fetchActivityJson);
	request.current = fetchActivityJson;

	useEffect(() => {
		if (!active) return;
		const abort = new AbortController();
		void request.current<DocsCollectionSummary[]>(docsCollectionsEndpoint, { signal: abort.signal })
			.then((items) => { if (!abort.signal.aborted) setCollections(items); })
			.catch((cause) => { if (!abort.signal.aborted) setError(describeActivityError(cause)); });
		return () => abort.abort();
	}, [active, attempt]);

	async function upload() {
		if (readOnly || busy || !file || !name.trim()) return;
		setError("");
		setMessage("");
		if (!file.name.toLowerCase().endsWith(".zip") || file.size < 1 || file.size > 16 * 1024 * 1024) {
			setError("Choose a ZIP file up to 16 MiB.");
			return;
		}
		setBusy(true);
		try {
			const added = await request.current<DocsCollectionSummary>(
				docsCollectionsEndpoint + "?" + new URLSearchParams({ name: name.trim() }),
				{ method: "POST", headers: { "Content-Type": "application/octet-stream", "X-Tracker-Docs-Upload": "1" }, body: file },
			);
			setFile(null);
			setName("");
			if (input.current) input.current.value = "";
			setMessage(added.name + " was saved. Choose it under Servers → Activity to make it available in that server.");
			setAttempt((previous) => previous + 1);
		} catch (cause) {
			setError(describeActivityError(cause));
		} finally {
			setBusy(false);
		}
	}

	return (
		<section className="admin-content-section docs-bundle-list" aria-label="Docs collections">
			<ActivitySectionHeading title="Docs collections" description="Upload private documentation, then select it under a server’s Activity settings." />
			{!readOnly && (
				<section className="docs-collections-upload">
					<TextInput label="Collection name" value={name} onChange={setName} maxLength={100} disabled={busy} />
					<Text tag="p" variant="text-sm/normal" color="text-subtle">
						Use a ZIP with numbered pages like 01-overview.mdx and images at the root. The numbers set the page order.
					</Text>
					<input ref={input} type="file" accept=".zip,application/zip" hidden onChange={(event) => {
						setFile(event.currentTarget.files?.[0] ?? null);
						setError("");
						setMessage("");
					}} />
					<div className="docs-collections-actions">
						<Button text="Choose ZIP" icon={UploadIcon} variant="secondary" disabled={busy} onClick={() => input.current?.click()} />
						<Button text="Save collection" disabled={busy || !file || !name.trim()} onClick={() => void upload()} />
					</div>
					{file && <Text variant="text-sm/normal" color="text-subtle">{file.name}</Text>}
				</section>
			)}
			{error && <ActivitySectionStatus>{error} <Button size="sm" text="Retry list" variant="secondary" onClick={() => {
				setError("");
				setAttempt((previous) => previous + 1);
			}} /></ActivitySectionStatus>}
			{message && <ActivitySectionStatus>{message}</ActivitySectionStatus>}
			{collections?.map((collection) => (
				<div className="docs-bundle-commit" key={collection.id}>
					<Text variant="text-md/semibold">{collection.name}</Text>
					<Text variant="text-sm/normal" color="text-subtle">{collection.pages} pages · {collection.images} images</Text>
				</div>
			))}
			{collections?.length === 0 && <ActivitySectionStatus>No docs collections yet.</ActivitySectionStatus>}
			{!collections && !error && <ActivitySectionStatus>Loading collections…</ActivitySectionStatus>}
		</section>
	);
}
