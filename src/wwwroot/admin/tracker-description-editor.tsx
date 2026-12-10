import {
	AngleBracketsIcon,
	BoldIcon,
	Button,
	EmbedIcon,
	HashmarkIcon,
	IconButton,
	ItalicIcon,
	LinkIcon,
	ListBulletsIcon,
	ListNumberedIcon,
	Menu,
	MenuItem,
	QuoteIcon,
	TextArea,
	UnderlineIcon,
} from "@discord/mana";
import { useId, useRef, useState } from "react";
import { ActionTooltipButton } from "../action-tooltip-button";
import { TrackerDescription } from "../tracker/tracker-description";

const maxDescriptionLength = 5000;

const inlineTools = [
	{
		label: "Bold",
		icon: BoldIcon,
		start: "**",
		end: "**",
		placeholder: "bold text",
	},
	{
		label: "Italic",
		icon: ItalicIcon,
		start: "*",
		end: "*",
		placeholder: "italic text",
	},
	{
		label: "Underline",
		icon: UnderlineIcon,
		start: "__",
		end: "__",
		placeholder: "underlined text",
	},
	{
		label: "Inline code",
		icon: AngleBracketsIcon,
		start: "`",
		end: "`",
		placeholder: "code",
	},
];

export function TrackerDescriptionEditor({
	value,
	onChange,
	disabled,
}: {
	value: string;
	onChange: (value: string) => void;
	disabled: boolean;
}) {
	const area = useRef<HTMLTextAreaElement>(null);
	const inputId = useId();
	const previewId = useId();
	const [preview, setPreview] = useState(false);

	function replaceRange(
		start: number,
		end: number,
		replacement: string,
		selectionStart: number,
		selectionEnd: number,
	) {
		const input = area.current;
		if (
			!input ||
			input.value.length - (end - start) + replacement.length >
				maxDescriptionLength
		)
			return;
		input.focus();
		input.setSelectionRange(start, end);
		// Native text insertion preserves Ctrl+Z in Discord's Chromium client.
		if (!document.execCommand("insertText", false, replacement)) {
			input.setRangeText(replacement, start, end);
			onChange(input.value);
		}
		input.setSelectionRange(selectionStart, selectionEnd);
	}

	function formatInline(
		startMarker: string,
		endMarker: string,
		placeholder: string,
	) {
		const input = area.current;
		if (!input) return;
		const { selectionStart: start, selectionEnd: end } = input;
		const selected = input.value.slice(start, end) || placeholder;
		replaceRange(
			start,
			end,
			startMarker + selected + endMarker,
			start + startMarker.length,
			start + startMarker.length + selected.length,
		);
	}

	function insertLink() {
		const input = area.current;
		if (!input) return;
		const { selectionStart: start, selectionEnd: end } = input;
		const label = (
			input.value.slice(start, end).replace(/\s+/g, " ").trim() ||
			"link text"
		).replace(/[\\\[\]]/g, "\\$&");
		const url = "https://example.com";
		const link = `[${label}](${url})`;
		const urlStart = start + label.length + 3;
		replaceRange(start, end, link, urlStart, urlStart + url.length);
	}

	function formatLines(
		prefix: string,
		placeholder: string,
		existingPrefix: RegExp,
	) {
		const input = area.current;
		if (!input) return;
		const { selectionStart, selectionEnd } = input;
		const start =
			selectionStart === 0
				? 0
				: input.value.lastIndexOf("\n", selectionStart - 1) + 1;
		const lastSelected =
			selectionEnd > selectionStart &&
			input.value[selectionEnd - 1] === "\n"
				? selectionEnd - 1
				: selectionEnd;
		const nextBreak = input.value.indexOf("\n", lastSelected);
		const end = nextBreak === -1 ? input.value.length : nextBreak;
		const lines = input.value.slice(start, end);
		const replacement = lines
			? lines
					.split("\n")
					.map((line) =>
						!line.trim() || existingPrefix.test(line)
							? line
							: prefix + line,
					)
					.join("\n")
			: prefix + placeholder;
		replaceRange(
			start,
			end,
			replacement,
			lines ? start : start + prefix.length,
			start + replacement.length,
		);
	}

	function formatBlock(prefix: string, placeholder: string) {
		const input = area.current;
		if (!input) return;
		const { selectionStart: start, selectionEnd: end } = input;
		const text =
			input.value.slice(start, end).replace(/\s+/g, " ").trim() ||
			placeholder;
		const before =
			start > 0 && !input.value.slice(0, start).endsWith("\n\n")
				? input.value[start - 1] === "\n"
					? "\n"
					: "\n\n"
				: "";
		const after =
			end < input.value.length &&
			!input.value.slice(end).startsWith("\n\n")
				? input.value[end] === "\n"
					? "\n"
					: "\n\n"
				: "";
		const textStart = start + before.length + prefix.length;
		replaceRange(
			start,
			end,
			before + prefix + text + after,
			textStart,
			textStart + text.length,
		);
	}

	function insertCodeBlock(language: string) {
		const input = area.current;
		if (!input) return;
		const { selectionStart: start, selectionEnd: end } = input;
		const selected = input.value.slice(start, end);
		const code = selected || "// Your code";
		const fenceChar = String.fromCharCode(96);
		const fence = fenceChar.repeat(
			Math.max(
				3,
				...[...code.matchAll(new RegExp(fenceChar + "+", "g"))].map(
					(match) => match[0].length + 1,
				),
			),
		);
		const before =
			start === 0 || input.value[start - 1] === "\n" ? "" : "\n";
		const after =
			end === input.value.length || input.value[end] === "\n" ? "" : "\n";
		const opener = before + fence + language + "\n";
		const closer = (code.endsWith("\n") ? "" : "\n") + fence + after;
		const codeStart = start + opener.length;
		replaceRange(
			start,
			end,
			opener + code + closer,
			codeStart,
			codeStart + code.length,
		);
	}

	function afterMenu(action: () => void) {
		requestAnimationFrame(() => action());
	}

	return (
		<section
			className="tracker-description-editor"
			aria-label="Description editor"
		>
			<div
				className="tracker-description-tools"
				role="group"
				aria-label="Description formatting"
			>
				{inlineTools.map((tool) => (
					<ActionTooltipButton
						key={tool.label}
						tooltip={tool.label}
						aria-label={tool.label}
						icon={tool.icon}
						variant="icon-only"
						size="sm"
						disabled={preview || disabled}
						onClick={() =>
							formatInline(tool.start, tool.end, tool.placeholder)
						}
					/>
				))}
				<ActionTooltipButton
					tooltip="Bulleted list"
					aria-label="Bulleted list"
					icon={ListBulletsIcon}
					variant="icon-only"
					size="sm"
					disabled={preview || disabled}
					onClick={() => formatLines("- ", "List item", /^[-+*] /)}
				/>
				<Menu
					aria-label="Headings and subtext"
					trigger={
						<IconButton
							aria-label="Headings and subtext"
							icon={HashmarkIcon}
							variant="icon-only"
							size="sm"
							disabled={preview || disabled}
						/>
					}
				>
					{[1, 2, 3].map((level) => (
						<MenuItem
							key={level}
							label={"Heading " + level}
							onAction={() =>
								afterMenu(() =>
									formatBlock(
										"#".repeat(level) + " ",
										"Heading",
									),
								)
							}
						/>
					))}
					<MenuItem
						label="Subtext"
						onAction={() =>
							afterMenu(() => formatBlock("-# ", "Subtext"))
						}
					/>
				</Menu>
				<ActionTooltipButton
					tooltip="Quote"
					aria-label="Quote"
					icon={QuoteIcon}
					variant="icon-only"
					size="sm"
					disabled={preview || disabled}
					onClick={() => formatLines("> ", "Quote", /^> ?/)}
				/>
				<ActionTooltipButton
					tooltip="Numbered list"
					aria-label="Numbered list"
					icon={ListNumberedIcon}
					variant="icon-only"
					size="sm"
					disabled={preview || disabled}
					onClick={() => formatLines("1. ", "List item", /^\d+\. /)}
				/>
				<Menu
					aria-label="Code block language"
					trigger={
						<IconButton
							aria-label="Code block"
							icon={EmbedIcon}
							variant="icon-only"
							size="sm"
							disabled={preview || disabled}
						/>
					}
				>
					{[
						["Plain text", ""],
						["C#", "csharp"],
						["JavaScript", "javascript"],
						["TypeScript", "typescript"],
						["Python", "python"],
						["JSON", "json"],
						["Bash", "bash"],
						["SQL", "sql"],
					].map(([label, language]) => (
						<MenuItem
							key={label}
							label={label}
							onAction={() =>
								afterMenu(() => insertCodeBlock(language))
							}
						/>
					))}
				</Menu>
				<ActionTooltipButton
					tooltip="Link"
					aria-label="Link"
					icon={LinkIcon}
					variant="icon-only"
					size="sm"
					disabled={preview || disabled}
					onClick={insertLink}
				/>
				<Button
					type="button"
					size="sm"
					text={preview ? "Edit Markdown" : "Preview"}
					variant="secondary"
					aria-controls={preview ? inputId : previewId}
					onClick={() => setPreview(!preview)}
				/>
			</div>
			<div hidden={preview}>
				<TextArea
					id={inputId}
					ref={area}
					label="Description"
					description="Markdown supported. The public API returns plain text."
					rows={10}
					maxLength={maxDescriptionLength}
					value={value}
					onChange={onChange}
					disabled={disabled}
				/>
			</div>
			<div
				id={previewId}
				className="tracker-description-preview"
				hidden={!preview}
			>
				{preview && (
					<TrackerDescription
						value={value || "No description provided."}
					/>
				)}
			</div>
		</section>
	);
}
