import { unified } from "unified";
import remarkParse from "remark-parse";
import remarkMdx from "remark-mdx";
import remarkGfm from "remark-gfm";

const parser = unified().use(remarkParse).use(remarkMdx).use(remarkGfm);
const docsOrigin = "https://docs.discord.com";
const escaped = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
const escape = (value) => String(value ?? "").replace(/[&<>"']/g, (char) => escaped[char]);
const textOf = (node) => node.value ?? node.children?.map(textOf).join("") ?? "";
const slugOf = (value) => value.toLowerCase().trim().replace(/[^\p{L}\p{N}\s-]/gu, "").replace(/\s+/g, "-");

export function renderPreviewPage(source, page, pages) {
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
			if (pages.has(slug)) return "?docsPage=" + encodeURIComponent(slug) + url.hash;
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
				const lines = node.value.split("\n").map((value, index) => '<span data-docs-line="' + (node.position.start.line + index + 1) + '">' + escape(value) + "</span>").join("\n");
				return '<pre class="docs-preview-code"' + block(node) + "><code" + (node.lang ? ' data-language="' + escape(node.lang) + '"' : "") + ">" + lines + "</code></pre>";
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
				const row = (item, tag) => "<tr" + block(item) + ">" + item.children.map((cell) => wrap(tag, cell.children.map(render).join(""))).join("") + "</tr>";
				return '<div class="docs-preview-table"><table><thead>' + row(head, "th") + "</thead><tbody>" + rows.map((item) => row(item, "td")).join("") + "</tbody></table></div>";
			}
			case "mdxJsxFlowElement":
			case "mdxJsxTextElement": {
				const name = node.name;
				const attr = (key) => node.attributes.find((part) => part.type === "mdxJsxAttribute" && part.name === key && typeof part.value === "string")?.value;
				if (skippedMedia.has(name)) return "";
				if (name === "ManualAnchor") return "<span" + anchor(node, attr("id"), null) + "></span>";
				if (name === "Accordion") return '<details class="docs-preview-accordion"><summary' + block({ position: { start: node.position.start, end: node.position.start } }, "accordion-title") + '>' + escape(attr("title") ?? "Example") + "</summary>" + (attr("description") ? wrap("p", escape(attr("description"))) : "") + children() + "</details>";
				if (name === "AccordionGroup" || name === "CardGroup") return '<div class="docs-preview-accordion-group">' + children() + "</div>";
				if (["Info", "Tip", "Warning", "Note", "Check", "Danger"].includes(name))
					return '<aside class="docs-preview-callout" data-kind="' + name.toLowerCase() + '"><strong>' + name + "</strong><div>" + children() + "</div></aside>";
				if (name === "Route") return '<div class="docs-preview-route"' + block(node, "route") + '><strong>' + escape(attr("method")) + "</strong> " + children() + "</div>";
				if (name === "Tabs") return '<div class="docs-preview-accordion-group">' + children() + "</div>";
				if (name === "Tab") return '<details open class="docs-preview-accordion"><summary>' + escape(attr("title") ?? "Example") + "</summary>" + children() + "</details>";
				if (name === "a" || name === "LinkButton" || name === "Card")
					return renderLink(attr("href"), attr("title") ? escape(attr("title")) + children() : children());
				if (name === "br" || name === "hr") return "<" + name + ">";
				if (wrappers.has(name)) return wrap(name, children());
				if (name) skippedComponents.add(name);
				return children();
			}
			case "image":
			case "imageReference":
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
