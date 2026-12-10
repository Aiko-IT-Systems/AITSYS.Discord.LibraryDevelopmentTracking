import {
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	TextArea,
} from "@discord/mana";

export function ShareChartModal({
	shareChartDialogKind,
	shareChartBusy,
	setShareChartDialogKind,
	trackerTitle,
	shareChartContent,
	setShareChartContent,
	shareChart,
}: {
	shareChartDialogKind: "status" | "language" | null;
	shareChartBusy: string | null;
	setShareChartDialogKind: (kind: "status" | "language" | null) => void;
	trackerTitle: string;
	shareChartContent: string;
	setShareChartContent: (value: string) => void;
	shareChart: () => Promise<void>;
}) {
	return (
		<Modal
			open={shareChartDialogKind !== null}
			onClose={() => {
				if (shareChartBusy === null) setShareChartDialogKind(null);
			}}
			size="sm"
		>
			<ModalHeader
				title="Share chart"
				subtitle={`${shareChartDialogKind === "status" ? "Implementation status" : "Language support"} · ${trackerTitle}`}
			/>
			<ModalBody>
				<TextArea
					label="Comment (optional)"
					description="Leave blank for the original share dialog, or add a message to send with the image."
					rows={4}
					maxLength={2000}
					showCharacterCount
					disabled={shareChartBusy !== null}
					value={shareChartContent}
					onChange={setShareChartContent}
					placeholder="Add a comment about this chart (optional)"
				/>
			</ModalBody>
			<ModalActionBar
				actions={[
					{
						text: "Cancel",
						variant: "secondary",
						disabled: shareChartBusy !== null,
						onClick: () => setShareChartDialogKind(null),
					},
					{
						text: "Share chart",
						variant: "primary",
						loading: shareChartBusy !== null,
						disabled: shareChartBusy !== null,
						onClick: () => void shareChart(),
					},
				]}
			/>
		</Modal>
	);
}
