import { InlineNotice, Text } from "@discord/mana";

type Props = {
	free: number;
	limit: number;
	slotLabel: string;
	emptyDetail?: string;
	lowDetail?: string;
	showAvailable?: boolean;
};

export function CapacityNotice({
	free,
	limit,
	slotLabel,
	emptyDetail,
	lowDetail,
	showAvailable,
}: Props) {
	if (free === 0)
		return (
			<InlineNotice type="critical">
				<strong>No {slotLabel} slots free.</strong>
				{emptyDetail && " " + emptyDetail}
			</InlineNotice>
		);
	if (free <= 5)
		return (
			<InlineNotice type="warning">
				<strong>
					Only {free} of {limit} {slotLabel} slots free.
				</strong>
				{lowDetail && " " + lowDetail}
			</InlineNotice>
		);
	return showAvailable ? (
		<Text variant="text-sm/normal" color="text-secondary">
			{free} of {limit} {slotLabel} slots free.
		</Text>
	) : null;
}
