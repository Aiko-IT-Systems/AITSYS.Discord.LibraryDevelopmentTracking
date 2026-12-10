import { ActivitySectionHeading } from "../activity/activity-heading";
import { useEffect, useEffectEvent, useRef, useState } from "react";
import {
	Card,
	Chip,
	IconButton,
	SearchBar,
	Text,
	RefreshIcon,
} from "@discord/mana";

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

const timeFormat = new Intl.DateTimeFormat(undefined, {
	dateStyle: "medium",
	timeStyle: "short",
});

function SyncTime({ value }: { value: string }) {
	return <time dateTime={value}>{timeFormat.format(new Date(value))}</time>;
}

export function GitHubSyncPanel({
	load,
	onError,
}: {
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

	const loadInitial = useEffectEvent(refresh);
	useEffect(() => {
		void loadInitial();
	}, []);

	return (
		<section className="admin-content-section" aria-label="GitHub Sync">
			<ActivitySectionHeading
				title="GitHub Sync"
				description="Review tracked pull requests and release sync."
			/>
			<div
				className="admin-access-content github-sync"
				aria-busy={loading}
			>
				{snapshot && (
					<Card padding={12}>
						<div className="github-sync-overview">
							<div className="github-sync-polling">
								<Chip
									text={
										snapshot.mode === "Enabled"
											? "Polling enabled"
											: "Polling paused"
									}
									variant={
										snapshot.mode === "Enabled"
											? "greenLight"
											: snapshot.mode === "TokenMissing"
												? "yellowLight"
												: "grayLight"
									}
								/>
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									tag="p"
								>
									{snapshot.mode === "PreviewDisabled" ? (
										"Design preview"
									) : snapshot.mode === "TokenMissing" ? (
										"GitHub token not configured"
									) : snapshot.latestSuccess ? (
										<>
											Last successful check:{" "}
											<SyncTime
												value={snapshot.latestSuccess}
											/>
										</>
									) : (
										"No successful checks yet"
									)}
								</Text>
								{snapshot.mode !== "Enabled" &&
									snapshot.latestSuccess && (
										<Text
											variant="text-sm/normal"
											color="text-subtle"
											tag="p"
										>
											Last successful check:{" "}
											<SyncTime
												value={snapshot.latestSuccess}
											/>
										</Text>
									)}
							</div>
							<dl
								className="github-sync-metrics"
								aria-label={
									appliedSearch
										? "Search summary"
										: "Sync summary"
								}
							>
								<div>
									<dt>Tracked PRs</dt>
									<dd>{snapshot.tracked.toLocaleString()}</dd>
								</div>
								{snapshot.mode === "Enabled" && (
									<div>
										<dt>Eligible now</dt>
										<dd>{snapshot.due.toLocaleString()}</dd>
									</div>
								)}
								<div>
									<dt>Awaiting release</dt>
									<dd>
										{snapshot.waitingForRelease.toLocaleString()}
									</dd>
								</div>
							</dl>
						</div>
					</Card>
				)}
				<form
					className="admin-list-tools"
					onSubmit={(event) => {
						event.preventDefault();
						void refresh();
					}}
				>
					<div className="admin-feature-search">
						<SearchBar
							query={search}
							size="md"
							placeholder="Search pull requests"
							aria-label="Search GitHub Sync by tracker, library or repository"
							onChange={setSearch}
						/>
					</div>
					<IconButton
						aria-label="Apply search or refresh GitHub Sync"
						title="Apply search or refresh GitHub Sync"
						type="submit"
						size="md"
						icon={RefreshIcon}
						variant="secondary"
						loading={loading}
					/>
				</form>
				{snapshot && (
					<div className="github-sync-results">
						<div className="github-sync-list-heading">
							<Text variant="text-sm/semibold" tag="h3">
								Pull request checks
							</Text>
							<Text
								variant="text-sm/normal"
								color="text-subtle"
								tag="span"
								role="status"
							>
								{snapshot.rows.length.toLocaleString()} of{" "}
								{snapshot.tracked.toLocaleString()} shown
								{appliedSearch ? ` for “${appliedSearch}”` : ""}
							</Text>
						</div>
						{snapshot.rows.length ? (
							<div
								className="publication-list github-sync-scroll"
								role="region"
								aria-label="Tracked pull request checks"
								tabIndex={0}
							>
								<ul className="github-sync-list">
									{snapshot.rows.map((row) => (
										<li
											key={row.id}
											className="github-sync-entry"
										>
											<div className="github-sync-identity">
												<Text
													variant="text-md/semibold"
													tag="strong"
												>
													{row.tracker}
												</Text>
												<Text
													variant="text-sm/normal"
													color="text-subtle"
													tag="p"
												>
													{row.library} ·{" "}
													{row.repository} #
													{row.number}
												</Text>
											</div>
											<Chip
												text={row.state}
												variant={
													row.state === "Merged"
														? "blurpleDark"
														: row.state === "Open"
															? "greenLight"
															: "grayDark"
												}
											/>
											{(row.outcome ||
												row.lastAttempt ||
												row.lastSuccess ||
												(snapshot.mode === "Enabled" &&
													row.eligibleAt)) && (
												<div className="github-sync-diagnostics">
													{row.outcome && (
														<Text
															variant="text-sm/medium"
															tag="span"
														>
															{
																outcomes[
																	row.outcome
																]
															}
														</Text>
													)}
													{(row.lastAttempt ||
														row.lastSuccess ||
														(snapshot.mode ===
															"Enabled" &&
															row.eligibleAt)) && (
														<dl className="github-sync-timestamps">
															{row.lastAttempt && (
																<div>
																	<dt>
																		Last
																		attempt
																	</dt>
																	<dd>
																		<SyncTime
																			value={
																				row.lastAttempt
																			}
																		/>
																	</dd>
																</div>
															)}
															{row.lastSuccess && (
																<div>
																	<dt>
																		Last
																		success
																	</dt>
																	<dd>
																		<SyncTime
																			value={
																				row.lastSuccess
																			}
																		/>
																	</dd>
																</div>
															)}
															{snapshot.mode ===
																"Enabled" &&
																row.eligibleAt && (
																	<div>
																		<dt>
																			Next
																			check
																			after
																		</dt>
																		<dd>
																			<SyncTime
																				value={
																					row.eligibleAt
																				}
																			/>
																		</dd>
																	</div>
																)}
														</dl>
													)}
												</div>
											)}
										</li>
									))}
								</ul>
							</div>
						) : (
							<Text
								variant="text-sm/normal"
								color="text-subtle"
								tag="p"
								className="github-sync-empty"
							>
								{appliedSearch
									? "No pull requests match this search."
									: "No pull requests are being tracked for automatic sync."}
							</Text>
						)}
						{snapshot.mode === "Enabled" &&
							snapshot.rows.length > 0 && (
								<Text
									variant="text-xs/normal"
									color="text-subtle"
									tag="p"
								>
									Eligibility is the earliest retry time, not
									an exact schedule.
								</Text>
							)}
					</div>
				)}
			</div>
		</section>
	);
}
