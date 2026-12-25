using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Perpetuum.ItemStatsExporter;

internal sealed record SparkyMarkdownNormalizationResult(
    string Text,
    IReadOnlyList<string> OmittedBlockKinds);

internal static class SparkyKnowledgeMarkdownNormalizer
{
    private static readonly Regex HeadingPattern = new(@"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FencePattern = new(@"^\s{0,3}(`{3,}|~{3,})(.*)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex HtmlBlockStartPattern = new(
        @"^\s*</?(?:address|article|aside|base|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|nav|ol|optgroup|option|p|section|summary|table|tbody|td|tfoot|th|thead|tr|ul)\b[^>]*>\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OpaqueHtmlElementPattern = new(
        @"<(?<tag>script|style|svg)\b[^>]*>.*?</\k<tag>\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex OpaqueHtmlOpeningPattern = new(
        @"<(?:script|style|svg)\b[^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TrailingDeveloperNotesCommentContinuationPattern = new(
        @"^[ \t]*Developer notes:[\s\S]*?-->\s*\z",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex InlineHtmlPattern = new(@"</?[A-Za-z][^>]*>", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MarkdownLinkPattern = new(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ReferenceLinkPattern = new(@"!?\[([^\]]+)\]\[[^\]]*\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TableSeparatorCellPattern = new(@"^:?-{3,}:?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static SparkyMarkdownNormalizationResult Normalize(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        if (markdown.Length > 250_000)
        {
            throw new InvalidDataException("An OPWiki Markdown article exceeds the 250,000-character normalization limit.");
        }

        string normalized = markdown.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        int firstContentLine = 0;
        while (firstContentLine < lines.Length && string.IsNullOrWhiteSpace(lines[firstContentLine]))
        {
            firstContentLine++;
        }

        bool[] removedLines = new bool[lines.Length];
        if (firstContentLine < lines.Length && lines[firstContentLine].Trim() == "---")
        {
            int end = firstContentLine + 1;
            while (end < lines.Length && lines[end].Trim() is not ("---" or "..."))
            {
                end++;
            }

            if (end == lines.Length)
            {
                throw new InvalidDataException("OPWiki Markdown front matter was not closed.");
            }

            for (int index = firstContentLine; index <= end; index++)
            {
                removedLines[index] = true;
            }
        }

        var omitted = new List<string>();
        string withoutOpaqueHtml = RemoveOpaqueHtmlElements(
            string.Join('\n', lines.Select((line, index) => removedLines[index] ? string.Empty : line)),
            omitted);
        string withoutComments = RemoveHtmlComments(withoutOpaqueHtml);
        string withoutMalformedCommentContinuation = RemoveTrailingDeveloperNotesCommentContinuation(withoutComments, omitted);
        lines = withoutMalformedCommentContinuation.Split('\n');
        var output = new List<string>();
        var headingBreadcrumbs = new string?[6];

        for (int index = 0; index < lines.Length;)
        {
            string line = lines[index];
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                AddBlank();
                index++;
                continue;
            }

            Match fence = FencePattern.Match(line);
            if (fence.Success)
            {
                string marker = fence.Groups[1].Value;
                string info = fence.Groups[2].Value.Trim();
                bool isMermaid = info.StartsWith("mermaid", StringComparison.OrdinalIgnoreCase);
                int close = index + 1;
                while (close < lines.Length && !IsClosingFence(lines[close], marker))
                {
                    close++;
                }

                if (close == lines.Length)
                {
                    throw new InvalidDataException("An OPWiki fenced code block was not closed.");
                }

                omitted.Add(isMermaid ? "mermaid" : "fenced-code");
                index = close + 1;
                AddBlank();
                continue;
            }

            if (HtmlBlockStartPattern.IsMatch(line))
            {
                int htmlEnd = index;
                while (htmlEnd + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[htmlEnd + 1]))
                {
                    htmlEnd++;
                }

                omitted.Add("html");
                index = htmlEnd + 1;
                AddBlank();
                continue;
            }

            Match heading = HeadingPattern.Match(line);
            if (heading.Success)
            {
                int level = heading.Groups[1].Length;
                string title = CleanInline(heading.Groups[2].Value);
                headingBreadcrumbs[level - 1] = title;
                for (int lower = level; lower < headingBreadcrumbs.Length; lower++)
                {
                    headingBreadcrumbs[lower] = null;
                }

                AddBlank();
                index++;
                continue;
            }

            if (IsTableRow(line) && index + 1 < lines.Length && IsTableRow(lines[index + 1]))
            {
                string[] header = ParseTableRow(lines[index]);
                string[] separator = ParseTableRow(lines[index + 1]);
                if (header.Length == separator.Length && separator.All(cell => TableSeparatorCellPattern.IsMatch(cell.Trim())))
                {
                    index += 2;
                    while (index < lines.Length && IsTableRow(lines[index]))
                    {
                        string[] values = ParseTableRow(lines[index]);
                        if (values.Length != header.Length)
                        {
                            throw new InvalidDataException("An OPWiki Markdown table row does not match its header column count.");
                        }

                        string[] fields = header.Zip(values, (name, value) => $"{CleanInline(name)}: {CleanInline(value)}")
                            .Where(field => !field.EndsWith(": ", StringComparison.Ordinal))
                            .ToArray();
                        if (fields.Length > 0)
                        {
                            AddContent(string.Join("; ", fields));
                        }

                        index++;
                    }

                    AddBlank();
                    continue;
                }
            }

            string contentLine = CleanBlockLine(line);
            if (contentLine.Length > 0)
            {
                AddContent(contentLine);
            }

            index++;
        }

        string text = Regex.Replace(string.Join('\n', output), @"\n{3,}", "\n\n", RegexOptions.CultureInvariant).Trim();
        return new SparkyMarkdownNormalizationResult(text, omitted);

        void AddContent(string value)
        {
            string breadcrumb = string.Join(" > ", headingBreadcrumbs.Where(part => !string.IsNullOrWhiteSpace(part)));
            output.Add(breadcrumb.Length == 0 ? value : $"{breadcrumb}: {value}");
        }

        void AddBlank()
        {
            if (output.Count > 0 && output[^1].Length > 0)
            {
                output.Add(string.Empty);
            }
        }
    }

    private static string RemoveHtmlComments(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            int start = text.IndexOf("<!--", index, StringComparison.Ordinal);
            if (start < 0)
            {
                result.Append(text, index, text.Length - index);
                break;
            }

            result.Append(text, index, start - index);
            int end = text.IndexOf("-->", start + 4, StringComparison.Ordinal);
            if (end < 0)
            {
                throw new InvalidDataException("An OPWiki HTML comment was not closed.");
            }

            result.Append(' ');
            index = end + 3;
        }

        return result.ToString();
    }

    private static string RemoveTrailingDeveloperNotesCommentContinuation(string text, ICollection<string> omitted)
    {
        Match continuation = TrailingDeveloperNotesCommentContinuationPattern.Match(text);
        if (!continuation.Success)
        {
            return text;
        }

        omitted.Add("malformed-developer-notes-comment");
        return text[..continuation.Index].TrimEnd();
    }

    private static string RemoveOpaqueHtmlElements(string text, ICollection<string> omitted)
    {
        string sanitized = OpaqueHtmlElementPattern.Replace(text, _ =>
        {
            omitted.Add("html");
            return " ";
        });
        if (OpaqueHtmlOpeningPattern.IsMatch(sanitized))
        {
            throw new InvalidDataException("An OPWiki script, style, or SVG element was not closed.");
        }

        return sanitized;
    }

    private static bool IsClosingFence(string line, string marker)
    {
        string trimmed = line.TrimStart();
        if (trimmed.Length < marker.Length || !trimmed.StartsWith(marker[0]) || trimmed.TakeWhile(character => character == marker[0]).Count() < marker.Length)
        {
            return false;
        }

        return trimmed.SkipWhile(character => character == marker[0]).All(char.IsWhiteSpace);
    }

    private static bool IsTableRow(string line) => line.TrimStart().StartsWith('|') && line.TrimEnd().EndsWith('|');

    private static string[] ParseTableRow(string line)
    {
        string trimmed = line.Trim();
        string body = trimmed[1..^1];
        return Regex.Split(body, @"(?<!\\)\|").Select(cell => cell.Replace("\\|", "|", StringComparison.Ordinal).Trim()).ToArray();
    }

    private static string CleanBlockLine(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('>'))
        {
            trimmed = trimmed.TrimStart('>', ' ');
        }

        Match list = Regex.Match(trimmed, @"^(?<marker>(?:[-+*]|\d+[.)]))\s+(?<text>.*)$", RegexOptions.CultureInvariant);
        return list.Success ? $"{list.Groups["marker"].Value} {CleanInline(list.Groups["text"].Value)}" : CleanInline(trimmed);
    }

    private static string CleanInline(string value)
    {
        string cleaned = MarkdownLinkPattern.Replace(value, "$1");
        cleaned = ReferenceLinkPattern.Replace(cleaned, "$1");
        cleaned = Regex.Replace(cleaned, @"!\[([^\]]*)\]\([^)]*\)", "$1", RegexOptions.CultureInvariant);
        cleaned = cleaned.Replace("\\*", "*", StringComparison.Ordinal).Replace("\\_", "_", StringComparison.Ordinal);
        cleaned = InlineHtmlPattern.Replace(cleaned, string.Empty);
        cleaned = cleaned.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("~~", string.Empty, StringComparison.Ordinal)
            .Replace("*", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);
        cleaned = WebUtility.HtmlDecode(cleaned);
        return Regex.Replace(cleaned, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
    }

}
