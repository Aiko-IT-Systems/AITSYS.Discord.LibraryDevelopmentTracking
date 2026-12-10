import type { ComponentPropsWithRef } from "react";
import { IconButton, Tooltip } from "@discord/mana";

type ActionTooltipButtonProps = Omit<
	ComponentPropsWithRef<typeof IconButton>,
	"title"
> & {
	tooltip: string;
};

export function ActionTooltipButton({
	tooltip,
	...props
}: ActionTooltipButtonProps) {
	return (
		<Tooltip
			text={tooltip}
			ariaHidden
			asContainer={!!props.disabled || !!props.loading}
		>
			<IconButton {...props} />
		</Tooltip>
	);
}
