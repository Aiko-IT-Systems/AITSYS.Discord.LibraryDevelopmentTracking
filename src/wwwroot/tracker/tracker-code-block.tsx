import highlighter from "highlight.js/lib/core";
import bash from "highlight.js/lib/languages/bash";
import csharp from "highlight.js/lib/languages/csharp";
import javascript from "highlight.js/lib/languages/javascript";
import json from "highlight.js/lib/languages/json";
import python from "highlight.js/lib/languages/python";
import sql from "highlight.js/lib/languages/sql";
import typescript from "highlight.js/lib/languages/typescript";
import type { ComponentProps } from "react";
import type { ExtraProps } from "react-markdown";

const languages = { bash, csharp, javascript, json, python, sql, typescript };
for (const [name, grammar] of Object.entries(languages))
	highlighter.registerLanguage(name, grammar);
const labels: Readonly<Record<string, string>> = {
	cs: "C#",
	csharp: "C#",
	js: "JavaScript",
	ts: "TypeScript",
	py: "Python",
	sh: "Shell",
	javascript: "JavaScript",
	typescript: "TypeScript",
	python: "Python",
	bash: "Bash",
	json: "JSON",
	sql: "SQL",
};

export function TrackerCodeBlock({
	node,
	children,
}: ComponentProps<"pre"> & ExtraProps) {
	const code = node?.children.find(
		(child) => child.type === "element" && child.tagName === "code",
	);
	if (!code || code.type !== "element") return <pre>{children}</pre>;

	const classes = code.properties.className;
	const language = (Array.isArray(classes) ? classes : [classes])
		.find(
			(name) => typeof name === "string" && name.startsWith("language-"),
		)
		?.toString()
		.slice(9)
		.toLowerCase();
	const value = code.children
		.map((part) => (part.type === "text" ? part.value : ""))
		.join("")
		.replace(/\n$/, "");
	let highlighted: string | undefined;
	if (language && highlighter.getLanguage(language)) {
		try {
			// Highlight.js escapes source text before emitting its own token spans.
			highlighted = highlighter.highlight(value, {
				language,
				ignoreIllegals: true,
			}).value;
		} catch {
			// A grammar failure must not stop the rest of the tracker from rendering.
		}
	}

	return (
		<figure className="tracker-code-block">
			{language && (
				<figcaption>
					{Object.hasOwn(labels, language)
						? labels[language]
						: language}
				</figcaption>
			)}
			<pre>
				{highlighted !== undefined ? (
					<code dangerouslySetInnerHTML={{ __html: highlighted }} />
				) : (
					<code>{value}</code>
				)}
			</pre>
		</figure>
	);
}
