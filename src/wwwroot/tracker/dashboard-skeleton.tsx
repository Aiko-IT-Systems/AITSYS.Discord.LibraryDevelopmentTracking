export function DashboardSkeleton() {
	return (
		<section
			className="dashboard-skeleton"
			role="status"
			aria-label="Loading tracker details"
		>
			<header className="dashboard-skeleton-header">
				<div className="dashboard-skeleton-title">
					<span className="skeleton-block skeleton-title" />
					<span className="skeleton-block skeleton-description" />
				</div>
				<div className="dashboard-skeleton-actions">
					<span className="skeleton-block dashboard-skeleton-sync" />
					<span className="skeleton-block" />
					<span className="skeleton-block" />
				</div>
			</header>
			<div className="dashboard-skeleton-metrics">
				{Array.from({ length: 5 }, (_, index) => (
					<div
						className="dashboard-skeleton-metric"
						key={index}
					>
						<span className="skeleton-block" />
						<span className="skeleton-block" />
						<span className="skeleton-block" />
					</div>
				))}
			</div>
			<div className="dashboard-skeleton-chart">
				<div className="dashboard-skeleton-surface dashboard-skeleton-language-chart">
					<div className="dashboard-skeleton-surface-heading">
						<span className="skeleton-block" />
						<span className="skeleton-block" />
					</div>
					<div className="dashboard-skeleton-bars">
						{[
							20, 42, 32, 18, 24, 38, 30, 34,
							20, 22, 38, 74, 20, 28, 94,
						].map((height, index) => (
							<span
								className="dashboard-skeleton-language-column"
								key={index}
							>
								<span
									className="skeleton-block"
									style={{
										height: `${height}%`,
									}}
								/>
								<span className="skeleton-block" />
							</span>
						))}
					</div>
					<div className="dashboard-skeleton-language-legend">
						{Array.from(
							{ length: 5 },
							(_, index) => (
								<span key={index}>
									<i className="skeleton-block" />
									<i className="skeleton-block" />
								</span>
							),
						)}
					</div>
				</div>
			</div>
			<div className="dashboard-skeleton-surface dashboard-skeleton-table">
				<div className="dashboard-skeleton-surface-heading">
					<div className="dashboard-skeleton-table-title">
						<span className="skeleton-block" />
						<span className="skeleton-block" />
					</div>
					<div className="dashboard-skeleton-table-controls">
						<span className="skeleton-block" />
						<span className="skeleton-block" />
					</div>
				</div>
				<div className="dashboard-skeleton-table-heading">
					{Array.from(
						{ length: 5 },
						(_, index) => (
							<span
								className="skeleton-block"
								key={index}
							/>
						),
					)}
				</div>
				{Array.from({ length: 5 }, (_, row) => (
					<div
						className="dashboard-skeleton-table-row"
						key={row}
					>
						<span className="dashboard-skeleton-library">
							<i className="skeleton-block" />
							<i className="skeleton-block" />
						</span>
						<span className="dashboard-skeleton-status">
							<i className="skeleton-block" />
						</span>
						<span className="skeleton-block dashboard-skeleton-version" />
						<span className="dashboard-skeleton-implementation">
							<i className="skeleton-block" />
						</span>
						<span className="dashboard-skeleton-row-actions">
							<i className="skeleton-block" />
							<i className="skeleton-block" />
							<i className="skeleton-block" />
							<i className="skeleton-block" />
						</span>
					</div>
				))}
			</div>
		</section>
	);
}
