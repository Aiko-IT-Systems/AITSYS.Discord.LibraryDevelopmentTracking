import { useEffect, useEffectEvent, useRef, useState } from "react";
import { ActionTooltipButton } from "../action-tooltip-button";
import { ActivitySectionHeading } from "../activity/activity-heading";
import { Card, Chip, Text, RefreshIcon } from "@discord/mana";

export type SystemHealthSnapshot = {
	checkedAt: string;
	checks: {
		name: string;
		state: "Healthy" | "Degraded" | "Unavailable" | "Disabled" | "Observed";
		latencyMs: number | null;
		detail: string;
	}[];
	restWorkers: number;
	queuedRestRequests: number;
	impairedRestWorkers: number;
	cachedGuilds: number | null;
	reportedMembers: number | null;
	postgres?: {
		tables: number;
		databaseBytes: number;
		uptimeSeconds: number;
	} | null;
	redis?: {
		databaseKeys: number | null;
		usedMemoryBytes: number | null;
		uptimeSeconds: number | null;
	} | null;
	lastHeartbeatSecondsAgo?: number | null;
	rest?: {
		processed: number;
		retried: number;
		timedOut: number;
		cancelled: number;
	} | null;
	recent: { observedAt: string; name: string; detail: string }[];
};

const healthGroups = [
	{ title: "Storage", services: ["PostgreSQL", "Redis"] },
	{ title: "Discord", services: ["Discord Gateway", "Discord REST"] },
];

const healthVariants = {
	Healthy: "greenDark",
	Degraded: "yellowLight",
	Unavailable: "redDark",
	Disabled: "grayDark",
	Observed: "grayDark",
} as const;

export function SystemHealthPanel({
	load,
	onError,
}: {
	load: () => Promise<SystemHealthSnapshot>;
	onError: (cause: unknown, title: string) => void;
}) {
	const [snapshot, setSnapshot] = useState<SystemHealthSnapshot | null>(null);
	const [loading, setLoading] = useState(false);
	const inFlight = useRef(false);

	async function refresh() {
		if (inFlight.current) return;
		inFlight.current = true;
		setLoading(true);
		try {
			setSnapshot(await load());
		} catch (cause) {
			onError(cause, "Couldn't check system health");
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
		<section className="admin-content-section" aria-label="System health">
			<ActivitySectionHeading
				title="System health"
				description="Check the services that keep the tracker running."
				actions={
					<ActionTooltipButton
						aria-label="Refresh system health"
						tooltip="Refresh system health"
						size="md"
						icon={RefreshIcon}
						variant="secondary"
						loading={loading}
						onClick={() => void refresh()}
					/>
				}
			/>
			<div className="admin-access-content" aria-busy={loading}>
				<Text
					className="system-health-status"
					variant="text-sm/normal"
					color="text-subtle"
					tag="p"
					role="status"
				>
					{loading ? (
						"Checking this instance…"
					) : snapshot ? (
						<>
							Last checked{" "}
							<time dateTime={snapshot.checkedAt}>
								{new Date(
									snapshot.checkedAt,
								).toLocaleTimeString()}
							</time>{" "}
							on this instance.
						</>
					) : (
						"No health snapshot yet."
					)}
				</Text>
				{snapshot && (
					<>
						<div className="system-health-grid">
							{healthGroups.map(({ title, services }) => (
								<section
									className="system-health-group"
									key={title}
									aria-label={title}
								>
									<Text
										variant="text-sm/semibold"
										tag="h3"
										color="text-subtle"
									>
										{title}
									</Text>
									{snapshot.checks
										.filter((check) =>
											services.includes(check.name),
										)
										.map((check) => (
											<Card
												key={check.name}
												padding={12}
												className="system-health-card"
											>
												<div className="system-health-card-title">
													<Text
														variant="text-md/semibold"
														tag="strong"
													>
														{check.name}
													</Text>
													<Chip
														text={check.state}
														variant={
															healthVariants[
																check.state
															]
														}
													/>
												</div>
												{(check.name !==
													"Discord REST" ||
													check.state !==
														"Observed") && (
													<Text
														variant="text-sm/normal"
														color="text-subtle"
														tag="p"
													>
														{check.detail}
														{check.latencyMs !==
															null && (
															<>
																{" "}
																<span className="system-health-latency">
																	{Math.round(
																		check.latencyMs,
																	)}{" "}
																	ms
																</span>
															</>
														)}
													</Text>
												)}
												{check.name === "PostgreSQL" &&
													snapshot.postgres && (
														<HealthMetrics
															values={[
																[
																	"Tables",
																	snapshot
																		.postgres
																		.tables,
																],
																[
																	"Database size",
																	formatBytes(
																		snapshot
																			.postgres
																			.databaseBytes,
																	),
																],
																[
																	"Server uptime",
																	formatDuration(
																		snapshot
																			.postgres
																			.uptimeSeconds,
																	),
																],
															]}
														/>
													)}
												{check.name === "Redis" &&
													snapshot.redis && (
														<HealthMetrics
															values={[
																[
																	"Database keys",
																	snapshot
																		.redis
																		.databaseKeys,
																],
																[
																	"Server memory",
																	formatBytes(
																		snapshot
																			.redis
																			.usedMemoryBytes,
																	),
																],
																[
																	"Server uptime",
																	formatDuration(
																		snapshot
																			.redis
																			.uptimeSeconds,
																	),
																],
															]}
														/>
													)}
												{check.name ===
													"Discord REST" && (
													<HealthMetrics
														values={[
															[
																"Workers",
																snapshot.restWorkers,
															],
															[
																"Queued",
																snapshot.queuedRestRequests,
															],
															[
																"Failing workers",
																snapshot.impairedRestWorkers,
															],
															[
																"Processed by current workers",
																snapshot.rest
																	?.processed,
															],
															[
																"Retry attempts",
																snapshot.rest
																	?.retried,
															],
															[
																"Queue timeouts",
																snapshot.rest
																	?.timedOut,
															],
															[
																"Cancelled in queue",
																snapshot.rest
																	?.cancelled,
															],
														]}
													/>
												)}
												{check.name ===
													"Discord Gateway" &&
													check.state !==
														"Disabled" && (
														<HealthMetrics
															values={[
																[
																	"Cached guilds",
																	snapshot.cachedGuilds,
																],
																[
																	"Reported memberships",
																	snapshot.reportedMembers,
																],
																[
																	"Last heartbeat",
																	snapshot.lastHeartbeatSecondsAgo ==
																	null
																		? null
																		: formatDuration(
																				snapshot.lastHeartbeatSecondsAgo,
																			) +
																			" ago",
																],
															]}
														/>
													)}
											</Card>
										))}
								</section>
							))}
						</div>
						<section
							className="system-health-history"
							aria-labelledby="system-health-history-title"
						>
							<Text
								variant="text-md/semibold"
								tag="h3"
								id="system-health-history-title"
							>
								Recent health changes
							</Text>
							{snapshot.recent.length > 0 ? (
								<ul className="system-health-events">
									{snapshot.recent.map((item) => (
										<li key={item.observedAt + item.name}>
											<strong>{item.name}</strong>
											<time dateTime={item.observedAt}>
												{new Date(
													item.observedAt,
												).toLocaleString()}
											</time>
											<span>{item.detail}</span>
										</li>
									))}
								</ul>
							) : (
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									tag="p"
								>
									No problems observed in health checks on
									this instance.
								</Text>
							)}
						</section>
					</>
				)}
			</div>
		</section>
	);
}

function formatBytes(bytes: number | null): string | null {
	if (bytes === null) return null;
	const units = ["B", "KiB", "MiB", "GiB", "TiB"];
	let index = 0;
	while (bytes >= 1024 && index < units.length - 1) {
		bytes /= 1024;
		index++;
	}
	return (
		bytes.toLocaleString(undefined, { maximumFractionDigits: 1 }) +
		" " +
		units[index]
	);
}

function formatDuration(seconds: number | null): string | null {
	if (seconds === null) return null;
	const days = Math.floor(seconds / 86400);
	const hours = Math.floor(seconds / 3600) % 24;
	const minutes = Math.floor(seconds / 60) % 60;
	return days
		? `${days}d ${hours}h`
		: hours
			? `${hours}h ${minutes}m`
			: minutes
				? `${minutes}m ${seconds % 60}s`
				: `${seconds}s`;
}

function HealthMetrics({
	values,
}: {
	values: [string, number | string | null | undefined][];
}) {
	const available = values.filter(([, value]) => value != null);
	if (!available.length) return null;

	return (
		<dl className="system-health-metrics">
			{available.map(([label, value]) => (
				<div key={label}>
					<dt>{label}</dt>
					<dd>{value?.toLocaleString()}</dd>
				</div>
			))}
		</dl>
	);
}
