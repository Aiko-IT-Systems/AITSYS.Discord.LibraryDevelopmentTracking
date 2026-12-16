import { Button, Card, Spinner, Text } from "@discord/mana";

export function ActivitySignInStatus({ failed, paused, reloadRequired, onRetry }: {
	failed: boolean;
	paused: boolean;
	reloadRequired: boolean;
	onRetry: () => void;
}) {
	const needsAction = failed || paused;
	return (
		<div className="activity-sign-in-status">
			<Card padding={12}>
				<div className="activity-sign-in-status-content">
					<div className="activity-sign-in-status-copy" role="status">
						{!needsAction && <Spinner type="spinningCircleSimple" aria-hidden="true" />}
						<Text tag="span" variant="text-sm/medium">
							{reloadRequired ? "Reopen the Activity to sign in."
								: failed ? "Couldn’t sign in to Discord."
									: paused ? "Discord sign-in paused." : "Signing in to Discord…"}
						</Text>
					</div>
					{needsAction && !reloadRequired && (
						<Button text="Retry" size="sm" minWidth={0} variant="secondary" onClick={onRetry} />
					)}
				</div>
			</Card>
		</div>
	);
}
