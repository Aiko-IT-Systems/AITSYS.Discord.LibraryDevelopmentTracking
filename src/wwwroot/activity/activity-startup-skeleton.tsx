import { Heading } from "@discord/mana";

export function ActivityStartupSkeleton({ manageApps }: { manageApps: boolean }) {
	return (
		<main
			className="main-content activity-startup-skeleton"
			aria-label={manageApps ? "Loading Manage Apps" : "Loading Activity"}
			aria-busy="true"
		>
			{manageApps ? <Heading level={2}>Manage Apps</Heading> : (
				<span className="skeleton-block skeleton-title" aria-hidden="true" />
			)}
			<div className="activity-startup-skeleton-body" aria-hidden="true">
				<span className="skeleton-block skeleton-description" />
				<div className="activity-startup-skeleton-list">
					{[0, 1, 2].map((row) => (
						<div className="activity-startup-skeleton-row" key={row}>
							<span className="skeleton-block" />
							<span className="skeleton-block" />
						</div>
					))}
				</div>
			</div>
		</main>
	);
}
