import { memo } from "react";
import { openActivityLink } from "../activity/discord-actions";
import { TrackerMarkdown } from "./tracker-markdown";

export const TrackerDescription = memo(function TrackerDescription({
	value,
	onLinkError,
}: {
	value: string;
	onLinkError?: (error: unknown) => void;
}) {
	return (
		<div className="tracker-description mana-text-md-normal">
			<TrackerMarkdown
				value={value}
				onOpenLink={
					onLinkError
						? (href) => {
								void openActivityLink(href).catch(onLinkError);
							}
						: undefined
				}
			/>
		</div>
	);
});
