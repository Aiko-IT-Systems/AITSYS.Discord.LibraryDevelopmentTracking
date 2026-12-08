// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Markdig;
using Markdig.Helpers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class PublicDescriptionText
{
	private static readonly MarkdownPipeline s_pipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();

	internal static string? FromMarkdown(string? description)
	{
		if (description is null)
			return null;

		var document = Markdown.Parse(description, s_pipeline);
		foreach (var paragraph in document.OfType<ParagraphBlock>())
		{
			if (paragraph.Inline is null)
				continue;

			foreach (var literal in paragraph.Inline.OfType<LiteralInline>())
			{
				if (literal.PreviousSibling is not null and not LineBreakInline)
					continue;

				var offset = literal.Span.Start;
				if ((uint)offset >= (uint)description.Length || !description.AsSpan(offset).StartsWith("-#", StringComparison.Ordinal))
					continue;
				var indent = 0;
				while (offset > indent && description[offset - indent - 1] is ' ')
					++indent;
				if (indent > 3 || (offset > indent && description[offset - indent - 1] is not ('\n' or '\r')))
					continue;

				var content = literal.Content.AsSpan();
				if (content.Length < 3 || !content.StartsWith("-#", StringComparison.Ordinal) || content[2] is not (' ' or '\t'))
					continue;

				literal.Content = new StringSlice(content[2..].TrimStart(" \t").ToString());
			}
		}

		using var writer = new StringWriter { NewLine = "\n" };
		var renderer = new HtmlRenderer(writer)
		{
			EnableHtmlForBlock = false,
			EnableHtmlForInline = false,
			EnableHtmlEscape = false
		};
		renderer.Render(document);
		return writer.ToString().Trim();
	}
}
