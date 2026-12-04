import { useRef, useState } from "react";
import { Card, Chip, IconButton, SearchBar, Text } from "@discord/mana";
import { RefreshIcon } from "./icons";

const outcomes = {
	Checked: "PR checked",
	TokenMissing: "Token missing",
	RateLimited: "Rate limited",
	NotVisible: "PR not visible",
	RequestFailed: "PR check failed",
	WaitingForRelease: "Waiting for a matching release",
	ReleaseCheckFailed: "Release check incomplete",
	ReleaseFound: "Matching release found",
	ReleaseMetadataMissing: "Merge metadata missing",
} as const;

export type GitHubSyncSnapshot = {
	mode: "Enabled" | "PreviewDisabled" | "TokenMissing";
	checkedAt: string;
	tracked: number;
	due: number;
	waitingForRelease: number;
	latestSuccess: string | null;
	rows: {
		id: string;
		tracker: string;
		library: string;
		repository: string;
		number: number;
		state: "Open" | "Merged" | "Closed";
		lastAttempt: string | null;
		lastSuccess: string | null;
		outcome: keyof typeof outcomes | null;
		eligibleAt: string | null;
	}[];
};

function formatTime(value: string | null) {
	return value ? new Date(value).toLocaleString() : "Not recorded";
}

export function GitHubSyncPanel({ load, onError }: {
	load: (search: string) => Promise<GitHubSyncSnapshot>;
	onError: (cause: unknown, title: string) => void;
}) {
	const [snapshot, setSnapshot] = useState<GitHubSyncSnapshot | null>(null);
	const [search, setSearch] = useState("");
	const [appliedSearch, setAppliedSearch] = useState("");
	const [loading, setLoading] = useState(false);
	const inFlight = useRef(false);

	async function refresh() {
		if (inFlight.current) return;
		inFlight.current = true;
		setLoading(true);
		try {
			const query = search.trim();
			setSnapshot(await load(query));
			setAppliedSearch(query);
		} catch (cause) {
			onError(cause, "Couldn't load GitHub Sync");
		} finally {
			inFlight.current = false;
			setLoading(false);
		}
	}

	return (
		<details className="tracker-media-details admin-access-section" onToggle={(event) => {
			if (event.currentTarget.open && !snapshot) void refresh();
		}}>
			<summary className="tracker-media-summary">
				<Text variant="text-md/semibold" tag="span">GitHub Sync</Text>
				<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
			</summary>
			<div className="admin-access-content" aria-busy={loading}>
				<form className="admin-list-tools" onSubmit={(event) => { event.preventDefault(); void refresh(); }}>
					<div className="admin-feature-search">
						<SearchBar query={search} size="sm" placeholder="Search trackers, libraries or repositories"
							aria-label="Search GitHub Sync" onChange={setSearch} />
					</div>
					<IconButton aria-label="Apply search or refresh GitHub Sync" title="Apply search or refresh GitHub Sync"
						type="submit" size="sm" icon={RefreshIcon} variant="secondary" loading={loading} />
				</form>
				{snapshot && (
					<>
						<p role="status" className="muted">
							{snapshot.mode === "PreviewDisabled" ? "Polling disabled in design preview." : snapshot.mode === "TokenMissing" ? "Polling disabled: GitHub token not configured." : "Polling enabled."}
							{" "}Last successful check: {formatTime(snapshot.latestSuccess)}.
						</p>
						<Card padding={12}>
							<Text variant="text-sm/semibold" tag="p">
								{snapshot.tracked.toLocaleString()} tracked · {snapshot.due.toLocaleString()} eligible now · {snapshot.waitingForRelease.toLocaleString()} merged
							</Text>
						</Card>
						<p role="status" className="muted">
							{snapshot.rows.length} of {snapshot.tracked} shown{appliedSearch ? ` for “${appliedSearch}”` : ""}.
							{snapshot.mode === "Enabled" ? " Eligibility is the earliest retry time, not an exact schedule." : ""}
						</p>
						<div className="publication-list" role="region" aria-label="Tracked pull request checks" tabIndex={0}>
							{snapshot.rows.map((row) => (
								<Card padding={12} key={row.id} className="github-sync-row">
									<div className="system-health-card-title">
										<Text variant="text-md/semibold" tag="strong">{row.tracker} · {row.library}</Text>
										<Chip text={row.state} variant={row.state === "Merged" ? "blurpleDark" : "grayDark"} />
									</div>
									<Text variant="text-sm/normal" color="text-subtle" tag="p">
										{row.repository} #{row.number} · {row.outcome ? outcomes[row.outcome] : "No outcome recorded yet"}
									</Text>
									<dl className="github-sync-times">
										<div><dt>Last attempt</dt><dd>{formatTime(row.lastAttempt)}</dd></div>
										<div><dt>Last success</dt><dd>{formatTime(row.lastSuccess)}</dd></div>
										<div><dt>Next eligibility</dt><dd>{snapshot.mode === "Enabled" ? row.eligibleAt ? formatTime(row.eligibleAt) : "Next poll" : "Polling disabled"}</dd></div>
									</dl>
								</Card>
							))}
						</div>
					</>
				)}
			</div>
		</details>
	);
}
