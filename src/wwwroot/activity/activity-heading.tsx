import { Button, Heading, Spinner, Text } from "@discord/mana";
import type { ReactNode } from "react";

export function ActivityPageHeading({
	title,
	description,
	id,
}: {
	title: string;
	description: string;
	id?: string;
}) {
	return (
		<header className="activity-page-heading">
			<Heading level={1} id={id}>
				{title}
			</Heading>
			<Text variant="text-md/normal" color="text-subtle" tag="p">
				{description}
			</Text>
		</header>
	);
}

export function ActivitySectionHeading({
	title,
	description,
	actions,
	className,
}: {
	title: string;
	description?: string;
	actions?: ReactNode;
	className?: string;
}) {
	return (
		<header
			className={
				className
					? `activity-section-heading ${className}`
					: "activity-section-heading"
			}
		>
			<div className="activity-section-copy">
				<Text variant="heading-lg/semibold" tag="h2">
					{title}
				</Text>
				{description && (
					<Text variant="text-sm/normal" color="text-subtle" tag="p">
						{description}
					</Text>
				)}
			</div>
			{actions && (
				<div className="activity-section-actions">{actions}</div>
			)}
		</header>
	);
}

export function ActivitySectionStatus({
	children,
	loading,
	error,
	onRetry,
}: {
	children: ReactNode;
	loading?: boolean;
	error?: boolean;
	onRetry?: () => void;
}) {
	return (
		<div className="activity-section-status">
			{loading && <Spinner type="pulsingEllipsis" aria-hidden="true" />}
			<Text
				variant="text-sm/normal"
				color={error ? "text-feedback-critical" : "text-subtle"}
				tag="p"
				role={error ? "alert" : "status"}
			>
				{children}
			</Text>
			{onRetry && (
				<Button
					text="Retry"
					variant="secondary"
					size="sm"
					onClick={onRetry}
				/>
			)}
		</div>
	);
}
