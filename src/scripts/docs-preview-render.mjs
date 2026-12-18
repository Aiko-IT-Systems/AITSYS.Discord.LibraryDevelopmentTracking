import { unified } from "unified";
import remarkParse from "remark-parse";
import remarkMdx from "remark-mdx";
import remarkGfm from "remark-gfm";
import highlighter from "highlight.js/lib/core";
import java from "highlight.js/lib/languages/java";
import javascript from "highlight.js/lib/languages/javascript";
import json from "highlight.js/lib/languages/json";
import python from "highlight.js/lib/languages/python";
import typescript from "highlight.js/lib/languages/typescript";

const parser = unified().use(remarkParse).use(remarkMdx).use(remarkGfm);
const tableParser = unified().use(remarkParse).use(remarkGfm);
for (const [name, grammar] of Object.entries({ java, javascript, json, python, typescript })) highlighter.registerLanguage(name, grammar);
highlighter.registerAliases("jsonc", { languageName: "json" });
highlighter.registerAliases("ts", { languageName: "typescript" });
const languageLabels = new Map(Object.entries({
	java: "Java", javascript: "JavaScript", js: "JavaScript", json: "JSON", jsonc: "JSONC", py: "Python", python: "Python", ts: "TypeScript", typescript: "TypeScript",
}));
const docsOrigin = "https://docs.discord.com";
const escaped = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
const escape = (value) => String(value ?? "").replace(/[&<>"']/g, (char) => escaped[char]);
const textOf = (node) => node.value ?? node.children?.map(textOf).join("") ?? "";
const slugOf = (value) => value.toLowerCase().trim().replace(/[^\p{L}\p{N}\s-]/gu, "").replace(/\s+/g, "-");
const calloutIcons = new Map([
	["Info", "M12 1a11 11 0 1 0 0 22 11 11 0 0 0 0-22Zm0 5a1.25 1.25 0 1 1 0 2.5 1.25 1.25 0 0 1 0-2.5Zm-1 4h2v8h-2v-8Z"],
	["Tip", "M12 2a7 7 0 0 0-4.9 12c.6.6.9 1.3.9 2h8c0-.7.3-1.4.9-2A7 7 0 0 0 12 2Zm-4 16h8v2H8zm2 3h4v2h-4z"],
	["Warning", "M10.3 3.2a2 2 0 0 1 3.4 0l9 15.8a2 2 0 0 1-1.7 3H3a2 2 0 0 1-1.7-3l9-15.8ZM11 8v6h2V8zm1 8a1.25 1.25 0 1 0 0 2.5 1.25 1.25 0 0 0 0-2.5Z"],
	["Note", "M5 2h10l5 5v13a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2Zm8 2v5h5ZM7 12v2h9v-2zm0 4v2h9v-2z"],
	["Check", "M12 1a11 11 0 1 0 0 22 11 11 0 0 0 0-22Zm5.7 8.7-1.4-1.4L10 14.6l-2.3-2.3-1.4 1.4 3.7 3.7 7.7-7.7Z"],
	["Danger", "M12 1a11 11 0 1 0 0 22 11 11 0 0 0 0-22Zm-1 5v8h2V6zm1 10a1.25 1.25 0 1 0 0 2.5 1.25 1.25 0 0 0 0-2.5Z"],
]);

function codeLines(value, language) {
	const plain = () => value.split("\n").map(escape);
	if (!language || !highlighter.getLanguage(language)) return plain();
	let highlighted;
	try { highlighted = highlighter.highlight(value, { language, ignoreIllegals: true }).value; }
	catch { return plain(); }

	// Highlight.js emits escaped text and token spans. Close and reopen tokens
	// at newlines so every Git source line still owns one valid DOM element.
	const open = [];
	const lines = [];
	let line = "";
	for (const part of highlighted.split(/(<span class="[^"]+">|<\/span>|\n)/g)) {
		if (part === "\n") {
			lines.push(line + "</span>".repeat(open.length));
			line = open.join("");
		} else {
			if (part.startsWith("<span ")) open.push(part);
			else if (part === "</span>") open.pop();
			line += part;
		}
	}
	lines.push(line);
	return lines;
}

export function readTableCells(line) {
	if (!line.includes("|")) return null;
	const source = "| _ |\n| - |\n" + line;
	const row = tableParser.parse(source).children[0]?.children?.[1];
	if (row?.type !== "tableRow") return null;
	return row.children.map((cell) => cell.children.length
		? source.slice(cell.children[0].position.start.offset, cell.children.at(-1).position.end.offset).trim()
		: "");
}

export function renderPreviewPage(source, page, pages, collection) {
	const frontmatter = source.replace(/^\uFEFF/, "").match(/^---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)/);
	// Replace frontmatter with blank lines so Markdown source positions still match Git.
	const body = frontmatter
		? frontmatter[0].replace(/[^\r\n]/g, "") + source.slice(frontmatter[0].length)
		: source;
	const title = frontmatter?.[1].match(/^title:\s*(.+)$/m)?.[1].trim().replace(/^["']|["']$/g, "") ?? page;
	const tree = parser.parse(body);
	const definitions = new Map(tree.children.filter((node) => node.type === "definition").map((node) => [node.identifier, node]));
	const anchors = [];
	const blocks = [];
	const headingIds = new Set();
	const skippedComponents = new Set();

	function linkTo(value) {
		if (!value) return null;
		if (value.startsWith("#")) return value;
		let url;
		try { url = new URL(value, docsOrigin + "/" + page); }
		catch { return null; }
		if (url.protocol !== "https:" && url.protocol !== "http:") return null;
		if (url.origin === docsOrigin) {
			const slug = url.pathname.replace(/^\//, "").replace(/\.mdx?$/, "").replace(/\/$/, "");
			const target = collection?.resolvePage(slug, value) ?? (pages.has(slug) ? slug : null);
			if (target) return "?docsPage=" + encodeURIComponent(target) + url.hash;
		}
		return url.href;
	}

	function anchor(node, id, label) {
		if (!id || headingIds.has(id)) return "";
		headingIds.add(id);
		anchors.push({ id, label, line: node.position.start.line });
		return ' id="' + escape(id) + '"';
	}

	function renderLink(rawUrl, content) {
		const url = linkTo(rawUrl);
		if (!url) return content;
		const external = /^https?:/.test(url);
		return '<a href="' + escape(url) + '"' + (external ? ' target="_blank" rel="noopener noreferrer"' : "") + ">" + content + "</a>";
	}

	function renderImage(rawUrl, alt) {
		const url = collection?.resolveImage(rawUrl);
		return url ? '<img class="docs-preview-collection-image" src="' + escape(url) + '" alt="' + escape(alt) + '" loading="lazy" decoding="async">' : "";
	}

	const skippedMedia = new Set(["img", "picture", "video", "audio", "iframe", "Image", "ImageCard", "Frame", "YouTube", "YouTubePlaylist", "YouTubeEmbed"]);
	const wrappers = new Set(["div", "span", "p", "strong", "em", "sup", "sub", "kbd", "code", "small", "details", "summary"]);
	const wrap = (tag, content) => "<" + tag + ">" + content + "</" + tag + ">";
	function block(node, kind = node.type) {
		const { start, end } = node.position;
		const id = blocks.length + 1;
		blocks.push({ id, start: start.line, end: end.line, kind });
		return ' data-docs-block="' + id + '"';
	}
	const render = (node) => {
		const children = () => node.children?.map(render).join("") ?? "";
		switch (node.type) {
			case "root": return children();
			case "text": return escape(node.value);
			case "paragraph": return "<p" + block(node) + ">" + children() + "</p>";
			case "heading": {
				const tag = "h" + node.depth;
				const label = textOf(node);
				const base = slugOf(label);
				let id = base;
				for (let n = 1; headingIds.has(id); n++) id = base + "-" + n;
				return "<" + tag + anchor(node, id, label) + block(node) + ">" + children() + "</" + tag + ">";
			}
			case "emphasis": return wrap("em", children());
			case "strong": return wrap("strong", children());
			case "delete": return wrap("del", children());
			case "inlineCode": return wrap("code", escape(node.value));
			case "code": {
				const language = node.lang?.toLowerCase();
				const lines = codeLines(node.value, language).map((value, index) => '<span data-docs-line="' + (node.position.start.line + index + 1) + '">' + value + "</span>").join("\n");
				const caption = '<figcaption><span>' + escape(languageLabels.get(language) ?? node.lang ?? "Code") + '</span><button type="button" class="docs-preview-copy" aria-label="Copy code">Copy</button><span class="docs-preview-copy-status" role="status"></span></figcaption>';
				return '<figure class="docs-preview-example">' + caption + '<pre class="docs-preview-code"' + block(node) + "><code"
					+ (node.lang ? ' data-language="' + escape(node.lang) + '"' : "") + ">" + lines + "</code></pre></figure>";
			}
			case "break": return "<br>";
			case "thematicBreak": return "<hr>";
			case "blockquote": return wrap("blockquote", children());
			case "list": {
				const tag = node.ordered ? "ol" : "ul";
				return "<" + tag + (node.ordered && node.start > 1 ? ' start="' + Number(node.start) + '"' : "") + ">" + children() + "</" + tag + ">";
			}
			case "listItem": return wrap("li", children());
			case "link": return renderLink(node.url, children());
			case "linkReference": return renderLink(definitions.get(node.identifier)?.url, children());
			case "table": {
				const [head, ...rows] = node.children;
				const row = (item, tag) => "<tr" + block(item) + ">" + item.children.map((cell, index) =>
					"<" + tag + ' data-docs-cell="' + index + '">' + cell.children.map(render).join("") + "</" + tag + ">").join("") + "</tr>";
				return '<div class="docs-preview-table"><table><thead>' + row(head, "th") + "</thead><tbody>" + rows.map((item) => row(item, "td")).join("") + "</tbody></table></div>";
			}
			case "mdxJsxFlowElement":
			case "mdxJsxTextElement": {
				const name = node.name;
				const attr = (key) => node.attributes.find((part) => part.type === "mdxJsxAttribute" && part.name === key && typeof part.value === "string")?.value;
				if (name === "img" || name === "Image") return renderImage(attr("src"), attr("alt"));
				if (skippedMedia.has(name)) return "";
				if (name === "ManualAnchor") return "<span" + anchor(node, attr("id"), null) + "></span>";
				if (name === "Accordion" || name === "Tab") {
					const description = attr("description");
					return '<details class="docs-preview-accordion"' + (name === "Tab" ? " open" : "") + "><summary"
						+ block({ position: { start: node.position.start, end: node.position.start } }, "accordion-title") + '><span>'
						+ escape(attr("title") ?? "Example") + (description ? '<small>' + escape(description) + '</small>' : "")
						+ '</span></summary><div class="docs-preview-accordion-body">' + children() + "</div></details>";
				}
				if (name === "AccordionGroup" || name === "CardGroup") return '<div class="docs-preview-accordion-group">' + children() + "</div>";
				if (calloutIcons.has(name)) {
					const inline = node.type === "mdxJsxTextElement";
					const tag = inline ? "span" : "aside";
					const body = inline ? "span" : "div";
					const icon = '<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24" fill="currentColor"><path fill-rule="evenodd" d="' + calloutIcons.get(name) + '"/></svg>';
					return "<" + tag + ' class="docs-preview-callout" data-kind="' + name.toLowerCase() + '" role="note" aria-label="' + name + '"' + (inline ? "" : block(node, "callout")) + ">" + icon + wrap(body, children()) + "</" + tag + ">";
				}
				if (name === "Route") return '<div class="docs-preview-route"' + block(node, "route") + '><strong>' + escape(attr("method")) + "</strong> " + children() + "</div>";
				if (name === "Tabs") return '<div class="docs-preview-accordion-group">' + children() + "</div>";
				if (name === "a" || name === "LinkButton" || name === "Card")
					return renderLink(attr("href"), attr("title") ? escape(attr("title")) + children() : children());
				if (name === "br" || name === "hr") return "<" + name + ">";
				if (wrappers.has(name)) return wrap(name, children());
				if (name) skippedComponents.add(name);
				return children();
			}
			case "image": return renderImage(node.url, node.alt);
			case "imageReference": return renderImage(definitions.get(node.identifier)?.url, node.alt);
			case "definition":
			case "html":
			case "mdxjsEsm":
			case "mdxFlowExpression":
			case "mdxTextExpression": return "";
			default: return children();
		}
	};
	return { title, html: render(tree), anchors, blocks, skippedComponents: [...skippedComponents].sort() };
}
