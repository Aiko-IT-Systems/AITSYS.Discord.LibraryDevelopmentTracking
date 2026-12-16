import { Heading } from "@discord/mana";

export function ActivityStartupSkeleton() {
	return (
		<main
			className="main-content activity-startup-skeleton"
			aria-label="Loading Manage Apps"
			aria-busy="true"
		>
			<Heading level={2}>Manage Apps</Heading>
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
