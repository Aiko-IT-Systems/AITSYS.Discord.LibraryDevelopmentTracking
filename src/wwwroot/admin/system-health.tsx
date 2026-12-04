import { useRef, useState } from "react";
import { Card, Chip, IconButton, Text } from "@discord/mana";
import { RefreshIcon } from "../icons";

export type SystemHealthSnapshot = {
	checkedAt: string;
	checks: { name: string; state: "Healthy" | "Degraded" | "Unavailable" | "Disabled" | "Observed"; latencyMs: number | null; detail: string }[];
	restWorkers: number;
	queuedRestRequests: number;
	impairedRestWorkers: number;
	cachedGuilds: number | null;
	reportedMembers: number | null;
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

export function SystemHealthPanel({ load, onError }: {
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

	return (
		<details className="tracker-media-details admin-access-section"
			onToggle={(event) => {
				if (event.currentTarget.open && !snapshot) void refresh();
			}}
		>
			<summary className="tracker-media-summary">
				<Text variant="text-md/semibold" tag="span">System health</Text>
				<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
			</summary>
			<div className="admin-access-content" aria-busy={loading}>
				<div className="system-health-toolbar">
					<Text variant="text-sm/normal" color="text-subtle" tag="p" role="status">
						{loading ? "Checking this instance…" : snapshot
							? <>Last checked <time dateTime={snapshot.checkedAt}>{new Date(snapshot.checkedAt).toLocaleTimeString()}</time> on this instance.</>
							: "No health snapshot yet."}
					</Text>
					<IconButton aria-label="Refresh system health" title="Refresh system health" size="md" icon={RefreshIcon}
						variant="secondary" loading={loading} onClick={() => void refresh()} />
				</div>
				{snapshot && (
					<>
						<div className="system-health-grid">
							{healthGroups.map(({ title, services }) => (
								<section className="system-health-group" key={title} aria-label={title}>
									<Text variant="text-sm/semibold" tag="h3" color="text-subtle">{title}</Text>
									{snapshot.checks.filter((check) => services.includes(check.name)).map((check) => (
										<Card key={check.name} padding={12} className="system-health-card">
											<div className="system-health-card-title">
												<Text variant="text-md/semibold" tag="strong">{check.name}</Text>
												<Chip text={check.state} variant={healthVariants[check.state]} />
											</div>
											{(check.name !== "Discord REST" || check.state !== "Observed") && (
												<Text variant="text-sm/normal" color="text-subtle" tag="p">
													{check.detail}
													{check.latencyMs !== null && <> <span className="system-health-latency">{Math.round(check.latencyMs)} ms</span></>}
												</Text>
											)}
											{check.name === "Discord REST" && (
												<HealthMetrics values={[
													["Workers", snapshot.restWorkers],
													["Queued", snapshot.queuedRestRequests],
													["Failing workers", snapshot.impairedRestWorkers],
												]} />
											)}
											{check.name === "Discord Gateway" && snapshot.cachedGuilds !== null && snapshot.reportedMembers !== null && (
												<HealthMetrics values={[
													["Cached guilds", snapshot.cachedGuilds],
													["Reported memberships", snapshot.reportedMembers],
												]} />
											)}
										</Card>
									))}
								</section>
							))}
						</div>
						<section className="system-health-history" aria-labelledby="system-health-history-title">
							<Text variant="text-md/semibold" tag="h3" id="system-health-history-title">Recent health changes</Text>
							{snapshot.recent.length > 0 ? (
								<ul className="system-health-events">
									{snapshot.recent.map((item) => (
										<li key={item.observedAt + item.name}>
											<strong>{item.name}</strong>
											<time dateTime={item.observedAt}>{new Date(item.observedAt).toLocaleString()}</time>
											<span>{item.detail}</span>
										</li>
									))}
								</ul>
							) : <Text variant="text-sm/normal" color="text-subtle" tag="p">No problems observed in health checks on this instance.</Text>}
						</section>
					</>
				)}
			</div>
		</details>
	);
}

function HealthMetrics({ values }: { values: [string, number][] }) {
	return (
		<dl className="system-health-metrics">
			{values.map(([label, value]) => (
				<div key={label}>
					<dt>{label}</dt>
					<dd>{value.toLocaleString()}</dd>
				</div>
			))}
		</dl>
	);
}
