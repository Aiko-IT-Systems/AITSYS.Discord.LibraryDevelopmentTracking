import {
	Button,
	Card,
	Heading,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	ProgressBar,
	Text,
} from "@discord/mana";
import { AppBrandingIcon } from "../icons";

export function ActivityFeedbackDialog({
	title,
	message,
	isError,
	onAcknowledge,
}: {
	title: string;
	message?: string;
	isError: boolean;
	onAcknowledge: () => void;
}) {
	return (
		<Modal
			open={!!title}
			onClose={onAcknowledge}
			role={isError ? "alertdialog" : "dialog"}
			size="sm"
		>
			<ModalHeader title={title} />
			{message && (
				<ModalBody>
					<Text
						variant="text-md/normal"
						color={isError ? "text-feedback-critical" : undefined}
						tag="p"
						selectable
						style={{ overflowWrap: "anywhere" }}
					>
						{message}
					</Text>
				</ModalBody>
			)}
			<ModalActionBar
				actions={[
					{
						text: "Okay",
						variant: "secondary",
						autoFocus: true,
						onClick: onAcknowledge,
					},
				]}
			/>
		</Modal>
	);
}

export function ActivityAuthCard({
	authMessage,
	authProgress,
	authDetail,
	authFailed,
	onRetry,
}: {
	authMessage: string;
	authProgress: number;
	authDetail: string;
	authFailed: boolean;
	onRetry?: () => void;
}) {
	return (
		<Card className="auth-card" padding={16}>
			<div className="auth-card-header">
				<AppBrandingIcon />
				<Heading level={3}>Library Development Tracking</Heading>
			</div>
			<Text variant="text-md/normal" color="text-subtle" tag="p">
				{authMessage}
			</Text>
			{!onRetry && (
				<ProgressBar
					value={authProgress}
					aria-label="Activity authentication"
				/>
			)}
			{authDetail && (
				<Text
					variant="text-sm/normal"
					color={authFailed ? "text-feedback-critical" : undefined}
					tag="p"
					role={authFailed ? "alert" : undefined}
					className="auth-card-detail"
					selectable
				>
					{authDetail}
				</Text>
			)}
			{onRetry && <Button text="Retry" variant="primary" onClick={onRetry} />}
		</Card>
	);
}
