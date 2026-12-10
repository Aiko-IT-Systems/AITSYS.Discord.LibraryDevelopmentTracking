import type { Paragraph, PhrasingContent, Root, RootContent } from "mdast";

function markInline(node: RootContent | PhrasingContent, source: string) {
	if (
		node.type === "strong" &&
		node.position?.start.offset !== undefined &&
		source.startsWith("__", node.position.start.offset)
	) {
		node.data = { ...node.data, hName: "u" };
	}
	if ("children" in node) {
		for (const child of node.children) markInline(child, source);
	}
}

/** Turn Discord's line-level -# and double underscores into safe, typed elements. */
export function trackerDiscordMarkdown() {
	return (tree: Root, file: { value: unknown }) => {
		const source = String(file.value);
		const sourceLines = source.split(/\r\n|\n|\r/);
		for (const child of tree.children) markInline(child, source);

		tree.children = tree.children.flatMap((node): RootContent[] => {
			if (node.type !== "paragraph" || !node.position) return [node];
			const firstLine = node.position.start.line - 1;
			const isSubtext = (line: number) =>
				/^ {0,3}-#[ \t]+/.test(sourceLines[line] ?? "");
			if (
				!sourceLines
					.slice(firstLine, node.position.end.line)
					.some((_, index) => isSubtext(firstLine + index))
			)
				return [node];

			const lines: {
				children: PhrasingContent[];
				index: number;
				separator?: PhrasingContent;
			}[] = [{ children: [], index: firstLine }];
			let current = lines[0];
			function nextLine(separator: PhrasingContent) {
				current = { children: [], index: current.index + 1, separator };
				lines.push(current);
			}
			for (const child of node.children) {
				if (child.type === "break") {
					nextLine(child);
				} else if (child.type === "text") {
					child.value.split("\n").forEach((value, index) => {
						if (index > 0) nextLine({ type: "text", value: "\n" });
						if (value) current.children.push({ ...child, value });
					});
				} else {
					current.children.push(child);
				}
			}

			const blocks: Paragraph[] = [];
			let paragraph: Paragraph | undefined;
			for (const line of lines) {
				const first = line.children[0];
				if (
					isSubtext(line.index) &&
					first?.type === "text" &&
					/^-#[ \t]+/.test(first.value)
				) {
					first.value = first.value.replace(/^-#[ \t]+/, "");
					blocks.push({
						type: "paragraph",
						children: line.children,
						data: {
							hName: "small",
							hProperties: {
								className: ["tracker-markdown-subtext"],
							},
						},
					});
					paragraph = undefined;
				} else {
					if (!paragraph) {
						paragraph = { type: "paragraph", children: [] };
						blocks.push(paragraph);
					} else if (line.separator) {
						paragraph.children.push(line.separator);
					}
					paragraph.children.push(...line.children);
				}
			}
			return blocks;
		});
	};
}
