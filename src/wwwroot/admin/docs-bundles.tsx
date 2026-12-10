import { useEffect, useRef, useState, type ReactNode } from "react";
import {
	Button,
	Combobox,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Text,
	UploadIcon,
} from "@discord/mana";
import {
	ActivitySectionHeading,
	ActivitySectionStatus,
} from "../activity/activity-heading";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { gremlinCommitSha } from "../tracker/gremlin-commit";
import type { FeatureVisibility } from "../tracker/model";

const endpoint = "/api/v1/admin/docs-bundles";
const maxUpload = 16 * 1024 * 1024;
// Discord API Docs #8124 moved the rendered pages into developers/.
const docsReworkDate = "2026-02-10";
type Commit = { sha: string; author: string; title: string; date: string };
type Import = Commit & { id: string };
type LinkStatus = "current" | "archived" | "missing";
type History = {
	tip: string | null;
	commits: Commit[];
	imports: Import[];
	links: Record<string, LinkStatus>;
	reader: { head: string | null; blocked: string[]; stale: string[] };
};

function CommitSummary({ commit }: { commit: Commit }) {
	return (
		<div className="docs-bundle-commit">
			<Text variant="text-md/semibold">{commit.title}</Text>
			<Text variant="text-sm/normal" color="text-subtle">
				{commit.author} ·{" "}
				<time dateTime={commit.date}>
					{new Date(commit.date).toLocaleDateString()}
				</time>{" "}
				· <code>{commit.sha.slice(0, 8)}</code>
			</Text>
		</div>
	);
}

function HistorySection({
	title,
	description,
	variant,
	children,
}: {
	title: string;
	description: string;
	variant: "links" | "imports" | "commits";
	children: ReactNode;
}) {
	return (
		<section className="docs-bundle-list">
			<ActivitySectionHeading title={title} description={description} />
			<div
				className="docs-bundle-scroll"
				data-variant={variant}
				role="region"
				aria-label={title}
				tabIndex={0}
			>
				{children}
			</div>
		</section>
	);
}

export function DocsBundlesPanel({
	readOnly,
	active,
	trackers,
	fetchActivityJson,
	onAssign,
	canAssign,
	onSuccess,
	onError,
}: {
	readOnly: boolean;
	active: boolean;
	trackers: FeatureVisibility[];
	fetchActivityJson: ActivityJsonFetcher;
	onAssign: (tracker: FeatureVisibility, sha: string) => Promise<void>;
	canAssign: boolean;
	onSuccess: (message: string) => void;
	onError: (cause: unknown, title?: string) => void;
}) {
	const [history, setHistory] = useState<History | null>(null);
	const [busy, setBusy] = useState(false);
	const [historyFailed, setHistoryFailed] = useState(false);
	const [historyAttempt, setHistoryAttempt] = useState(0);
	const [commit, setCommit] = useState<Commit | null>(null);
	const [targetId, setTargetId] = useState("");
	const [assigning, setAssigning] = useState(false);
	const assignmentInFlight = useRef(false);
	const input = useRef<HTMLInputElement>(null);
	const fetchJson = useRef(fetchActivityJson);
	fetchJson.current = fetchActivityJson;
	const links = trackers.flatMap((tracker) => {
		if (
			tracker.discordReleaseDate &&
			tracker.discordReleaseDate < docsReworkDate
		)
			return [];
		const sha = gremlinCommitSha(
			tracker.references.find(
				(reference) => reference.kind === "GremlinDocumentationCommit",
			)?.url,
		);
		return sha ? [{ tracker, sha }] : [];
	});
	const query = new URLSearchParams(
		links.map(({ sha }) => ["sha", sha]),
	).toString();
	const trackerPolicy = links
		.map(
			({ tracker, sha }) =>
				tracker.id + ":" + sha + ":" + tracker.isActive,
		)
		.join(",");
	const tracker = trackers.find((candidate) => candidate.id === targetId);
	const trackerOptions = [...trackers]
		.sort((left, right) => Number(right.isActive) - Number(left.isActive))
		.map(({ id, title, isActive }) => ({
			value: id,
			label: isActive ? title : title + " (Disabled)",
		}));
	const previousLink = tracker?.references.find(
		(reference) => reference.kind === "GremlinDocumentationCommit",
	);
	const previousSha = gremlinCommitSha(previousLink?.url);
	const showError = useRef(onError);
	showError.current = onError;
	const load = async (signal?: AbortSignal) => {
		const params = new URLSearchParams(query);
		const shas = [...new Set(params.getAll("sha"))];
		const requests = Array.from(
			{ length: Math.max(1, Math.ceil(shas.length / 100)) },
			(_, index) =>
				fetchJson.current<History>(
					endpoint +
						"?" +
						new URLSearchParams(
							shas
								.slice(index * 100, (index + 1) * 100)
								.map((sha) => ["sha", sha]),
						),
					{ signal },
				),
		);
		const [first, ...rest] = await Promise.all(requests);
		if (!signal?.aborted)
			setHistory({
				...first,
				links: Object.assign(
					{},
					first.links,
					...rest.map((part) => part.links),
				),
			});
	};
	useEffect(() => {
		if (!active) return;
		const abort = new AbortController();
		setHistoryFailed(false);
		void load(abort.signal).catch((cause) => {
			if (abort.signal.aborted) return;
			setHistoryFailed(true);
			showError.current(cause, "Could not load Docs history.");
		});
		return () => abort.abort();
	}, [active, query, trackerPolicy, historyAttempt]);

	async function assign() {
		if (
			assignmentInFlight.current ||
			tracker?.revision === undefined ||
			!commit ||
			!canAssign ||
			readOnly
		)
			return;
		assignmentInFlight.current = true;
		setAssigning(true);
		try {
			await onAssign(tracker, commit.sha);
			setCommit(null);
			onSuccess(
				"Assigned " +
					commit.sha.slice(0, 8) +
					" to " +
					tracker.title +
					".",
			);
		} catch (cause) {
			onError(cause, "Could not assign commit.");
		} finally {
			assignmentInFlight.current = false;
			setAssigning(false);
		}
	}

	async function upload(file: File) {
		if (busy || readOnly) return;
		if (!file.size || file.size > maxUpload) {
			onError(
				"Choose a bundle up to 16 MiB.",
				"Could not upload bundle.",
			);
			return;
		}
		setBusy(true);
		try {
			const result = await fetchJson.current<{ tip: string }>(endpoint, {
				method: "POST",
				headers: {
					"Content-Type": "application/octet-stream",
					"X-Tracker-Docs-Upload": "1",
				},
				body: file,
			});
			onSuccess("Bundle validated at " + result.tip.slice(0, 8) + ".");
			setHistoryAttempt((attempt) => attempt + 1);
		} catch (cause) {
			onError(cause, "Could not upload bundle.");
		} finally {
			setBusy(false);
		}
	}

	const reviewLabel = ({ tracker: item, sha }: (typeof links)[number]) => {
		if (
			item.isActive &&
			history?.reader.blocked.includes(sha.toLowerCase())
		)
			return "Follows a disabled tracker’s commit";
		if (!item.isActive && history?.reader.stale.includes(sha.toLowerCase()))
			return "Disabled tracker needs its rewritten commit linked";
		const status = history?.links[sha];
		return status === "archived"
			? "Archived"
			: status === "missing"
				? "Missing"
				: null;
	};
	const needsReview = links.filter((link) => reviewLabel(link));
	return (
		<section className="admin-content-section" aria-label="Docs bundles">
			<ActivitySectionHeading
				title="Docs bundles"
				description="Update the Docs branch and review linked tracker commits."
				actions={
					!readOnly && (
						<>
							<input
								ref={input}
								type="file"
								accept=".bundle"
								hidden
								disabled={busy}
								onChange={(event) => {
									const file = event.currentTarget.files?.[0];
									event.currentTarget.value = "";
									if (file) void upload(file);
								}}
							/>
							<Button
								text="Upload bundle"
								icon={UploadIcon}
								variant="primary"
								size="sm"
								disabled={busy}
								loading={busy}
								onClick={() => input.current?.click()}
							/>
						</>
					)
				}
			/>
			{historyFailed ? (
				<ActivitySectionStatus
					error
					onRetry={() => setHistoryAttempt((attempt) => attempt + 1)}
				>
					Could not load Docs history.
				</ActivitySectionStatus>
			) : (
				!history && (
					<ActivitySectionStatus loading>
						Loading Docs history…
					</ActivitySectionStatus>
				)
			)}
			{history && (
				<div className="docs-bundle-history">
					<Text variant="text-sm/normal" color="text-subtle">
						{history.reader.head ? (
							<>
								Reader Docs stops at{" "}
								<code>{history.reader.head.slice(0, 8)}</code>,
								the newest enabled tracker commit without a
								disabled ancestor.
							</>
						) : (
							"Reader Docs has no eligible tracker revision."
						)}
					</Text>
					{needsReview.length > 0 && (
						<HistorySection
							variant="links"
							title="Tracker links to review"
							description="Link rewritten commits before they can be used in Docs. Trackers released before the docs rework are skipped."
						>
							{needsReview.map(({ tracker: item, sha }) => (
								<div key={item.id} className="docs-bundle-row">
									<Text variant="text-md/semibold">
										{item.title}
									</Text>
									<Text
										variant="text-sm/normal"
										color="text-subtle"
									>
										<code>{sha.slice(0, 8)}</code> ·{" "}
										{reviewLabel({ tracker: item, sha })}
									</Text>
								</div>
							))}
						</HistorySection>
					)}
					<HistorySection
						variant="imports"
						title="Bundle history"
						description="Successfully imported revisions, newest first."
					>
						{!history.imports.length && (
							<Text variant="text-sm/normal" color="text-subtle">
								No bundle uploads recorded yet.
							</Text>
						)}
						{history.imports.map((item) => (
							<div key={item.id} className="docs-bundle-row">
								<CommitSummary commit={item} />
								{item.sha === history.tip && (
									<Text variant="text-sm/medium">
										Current
									</Text>
								)}
							</div>
						))}
					</HistorySection>
					<HistorySection
						variant="commits"
						title="Docs commits"
						description="Recent commits that changed the previewed pages."
					>
						{!history.commits.length && (
							<Text variant="text-sm/normal" color="text-subtle">
								No published docs commits yet.
							</Text>
						)}
						{history.commits.map((item) => (
							<div key={item.sha} className="docs-bundle-row">
								<CommitSummary commit={item} />
								{!readOnly && (
									<Button
										text="Assign to tracker"
										size="sm"
										variant="secondary"
										disabled={!canAssign}
										onClick={() => {
											setTargetId("");
											setCommit(item);
										}}
									/>
								)}
							</div>
						))}
					</HistorySection>
				</div>
			)}
			<Modal
				open={commit !== null}
				onClose={() => {
					if (!assignmentInFlight.current) setCommit(null);
				}}
				size="sm"
			>
				<ModalHeader
					title="Assign commit to tracker"
					subtitle={commit?.title}
				/>
				<ModalBody className="docs-bundle-assignment">
					<Combobox
						aria-label="Search and select a tracker"
						placeholder="Search for a tracker"
						value={targetId}
						options={trackerOptions}
						disabled={assigning}
						onChange={(value) => {
							if (typeof value === "string") setTargetId(value);
						}}
					/>
					<Text variant="text-sm/normal" color="text-subtle">
						{previousSha ? (
							<>
								Current Gremlin commit:{" "}
								<code>{previousSha.slice(0, 8)}</code>.
							</>
						) : (
							"This saves the Gremlin commit link on the selected tracker."
						)}
					</Text>
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: assigning,
							onClick: () => setCommit(null),
						},
						{
							text: "Assign commit",
							variant: "primary",
							disabled:
								tracker?.revision === undefined ||
								!commit ||
								!canAssign ||
								readOnly ||
								assigning,
							onClick: () => void assign(),
						},
					]}
				/>
			</Modal>
		</section>

	);
}
