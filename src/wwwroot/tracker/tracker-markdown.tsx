import Markdown from "react-markdown";
import { TrackerCodeBlock } from "./tracker-code-block";
import { trackerDiscordMarkdown } from "./tracker-discord-markdown";

function allowExternalUrl(url: string) {
	try {
		const parsed = new URL(url);
		return parsed.protocol === "https:" || parsed.protocol === "http:"
			? parsed.href
			: "";
	} catch {
		return "";
	}
}

export function TrackerMarkdown({
	value,
	onOpenLink,
}: {
	value: string;
	onOpenLink?: (url: string) => void;
}) {
	return (
		<Markdown
			remarkPlugins={[trackerDiscordMarkdown]}
			skipHtml
			disallowedElements={["img"]}
			unwrapDisallowed
			urlTransform={allowExternalUrl}
			components={{
				pre: TrackerCodeBlock,
				a: ({ href, children }) =>
					href ? (
						<a
							href={href}
							target="_blank"
							rel="noopener noreferrer"
							onClick={(event) => {
								if (
									!onOpenLink ||
									event.ctrlKey ||
									event.metaKey ||
									event.shiftKey ||
									event.altKey
								)
									return;
								event.preventDefault();
								onOpenLink(href);
							}}
						>
							{children}
						</a>
					) : (
						<>{children}</>
					),
			}}
		>
			{value}
		</Markdown>
	);
}
