import Markdown from "react-markdown";
import { memo } from "react";
import { openActivityLink } from "../activity/discord-actions";
import { TrackerCodeBlock } from "./tracker-code-block";
import { trackerDiscordMarkdown } from "./tracker-discord-markdown";

function allowExternalUrl(url: string) {
	try {
		const parsed = new URL(url);
		return parsed.protocol === "https:" || parsed.protocol === "http:" ? parsed.href : "";
	} catch {
		return "";
	}
}

export const TrackerDescription = memo(function TrackerDescription({
	value, onLinkError,
}: {
	value: string;
	onLinkError?: (error: unknown) => void;
}) {
	return (
		<div className="tracker-description mana-text-md-normal">
			<Markdown
				remarkPlugins={[trackerDiscordMarkdown]}
				skipHtml
				disallowedElements={["img"]}
				unwrapDisallowed
				urlTransform={allowExternalUrl}
				components={{
					pre: TrackerCodeBlock,
					a: ({ href, children }) => href ? (
						<a href={href} target="_blank" rel="noopener noreferrer" onClick={(event) => {
							if (!onLinkError || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
							event.preventDefault();
							void openActivityLink(href).catch(onLinkError);
						}}>
							{children}
						</a>
					) : <>{children}</>,
				}}
			>
				{value}
			</Markdown>
		</div>
	);
});
