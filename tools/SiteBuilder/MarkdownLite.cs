using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SiteBuilder;

/// <summary>
/// Zero-dependency Markdown -> HTML renderer supporting:
/// - ATX headings (# .. ######)
/// - Fenced code blocks (```lang)
/// - GFM pipe tables
/// - Ordered & unordered lists (including nested indented sub-items)
/// - Obsidian callouts (> [!type] Title) & regular blockquotes
/// - Raw HTML blocks (<details>, <summary>, <div>, etc.)
/// - Inline code, bold, italic, strikethrough, images, links, already-resolved wikilink <a> tags
/// </summary>
public static class MarkdownLite
{
    public static string ToHtml(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        int i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            // Blank line
            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            // HTML comment or raw block tag passthrough (<details>, </details>, <summary>, <!-- ... -->)
            if (trimmed.StartsWith("<!--") ||
                trimmed.StartsWith("<details", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("</details>", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("<summary", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("</summary>", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("<div", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("</div>", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine(line);
                i++;
                continue;
            }

            // Fenced code block (``` or ~~~)
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                var fence = trimmed.StartsWith("```") ? "```" : "~~~";
                var lang = trimmed[3..].Trim();
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith(fence))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // consume closing fence

                var cls = string.IsNullOrEmpty(lang) ? "" : $" class=\"language-{WebUtility.HtmlEncode(lang)}\"";
                sb.Append("<pre><code").Append(cls).Append('>')
                  .Append(WebUtility.HtmlEncode(string.Join("\n", codeLines)))
                  .AppendLine("</code></pre>");
                continue;
            }

            // Horizontal rule
            if (Regex.IsMatch(trimmed, @"^([-*_])(\s*\1){2,}$"))
            {
                sb.AppendLine("<hr>");
                i++;
                continue;
            }

            // ATX Heading
            var hm = Regex.Match(trimmed, @"^(#{1,6})\s+(.+?)\s*#*$");
            if (hm.Success)
            {
                int lvl = hm.Groups[1].Value.Length;
                sb.Append($"<h{lvl}>").Append(RenderInline(hm.Groups[2].Value)).AppendLine($"</h{lvl}>");
                i++;
                continue;
            }

            // Blockquote / Obsidian Callout
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var q = lines[i].TrimStart()[1..];
                    if (q.StartsWith(' ')) q = q[1..];
                    quoteLines.Add(q);
                    i++;
                }
                RenderBlockquoteOrCallout(quoteLines, sb);
                continue;
            }

            // GFM Pipe Table
            if (trimmed.Contains('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
            {
                var headerCells = SplitTableRow(trimmed);
                i += 2; // skip header + separator
                var rows = new List<List<string>>();
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|'))
                {
                    rows.Add(SplitTableRow(lines[i].Trim()));
                    i++;
                }

                sb.AppendLine("<div class=\"table-wrap\"><table>");
                sb.Append("<thead><tr>");
                foreach (var h in headerCells)
                    sb.Append("<th>").Append(RenderInline(h)).Append("</th>");
                sb.AppendLine("</tr></thead>");
                sb.AppendLine("<tbody>");
                foreach (var r in rows)
                {
                    sb.Append("<tr>");
                    for (int c = 0; c < headerCells.Count; c++)
                    {
                        var val = c < r.Count ? r[c] : "";
                        sb.Append("<td>").Append(RenderInline(val)).Append("</td>");
                    }
                    sb.AppendLine("</tr>");
                }
                sb.AppendLine("</tbody></table></div>");
                continue;
            }

            // Lists (unordered: -, *, + or ordered: 1.)
            if (IsListItem(line, out var ordered, out _, out _))
            {
                RenderList(lines, ref i, ordered, sb);
                continue;
            }

            // Paragraph
            var para = new List<string>();
            while (i < lines.Length)
            {
                var cur = lines[i];
                var ct = cur.Trim();
                if (string.IsNullOrEmpty(ct)
                    || ct.StartsWith('#')
                    || ct.StartsWith("```")
                    || ct.StartsWith("~~~")
                    || ct.StartsWith('>')
                    || ct.StartsWith("<details", StringComparison.OrdinalIgnoreCase)
                    || ct.StartsWith("</details>", StringComparison.OrdinalIgnoreCase)
                    || ct.StartsWith("<!--")
                    || Regex.IsMatch(ct, @"^([-*_])(\s*\1){2,}$")
                    || IsListItem(cur, out _, out _, out _)
                    || (ct.Contains('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1])))
                {
                    break;
                }
                para.Add(ct);
                i++;
            }
            sb.Append("<p>").Append(RenderInline(string.Join(" ", para))).AppendLine("</p>");
        }

        return sb.ToString();
    }

    private static void RenderBlockquoteOrCallout(List<string> quoteLines, StringBuilder sb)
    {
        if (quoteLines.Count > 0)
        {
            var cm = Regex.Match(quoteLines[0].Trim(), @"^\[!([a-zA-Z]+)\]\s*(.*)$");
            if (cm.Success)
            {
                var type = cm.Groups[1].Value.ToLowerInvariant();
                var customTitle = cm.Groups[2].Value.Trim();
                var defaultTitle = type switch
                {
                    "problem" or "danger" => "Проблема в продакшене",
                    "warning" or "pitfall" => "Частые ошибки",
                    "practice" or "example" => "Практическая задача",
                    "tip" => "Практическая рекомендация",
                    _ => "Примечание"
                };
                var title = string.IsNullOrEmpty(customTitle) ? defaultTitle : customTitle;
                var innerMd = string.Join("\n", quoteLines.Skip(1));
                var innerHtml = ToHtml(innerMd);
                sb.Append($"<fieldset class=\"callout callout-{WebUtility.HtmlEncode(type)}\">")
                  .Append($"<legend class=\"callout-title\">{RenderInline(title)}</legend>")
                  .Append(innerHtml)
                  .AppendLine("</fieldset>");
                return;
            }
        }

        sb.Append("<blockquote>").Append(ToHtml(string.Join("\n", quoteLines))).AppendLine("</blockquote>");
    }

    private static bool IsListItem(string line, out bool ordered, out int indent, out string content)
    {
        ordered = false;
        indent = 0;
        content = "";
        var mUn = Regex.Match(line, @"^(\s*)[-*+]\s+(.+)$");
        if (mUn.Success)
        {
            indent = mUn.Groups[1].Value.Length;
            content = mUn.Groups[2].Value;
            return true;
        }
        var mOrd = Regex.Match(line, @"^(\s*)\d+\.\s+(.+)$");
        if (mOrd.Success)
        {
            ordered = true;
            indent = mOrd.Groups[1].Value.Length;
            content = mOrd.Groups[2].Value;
            return true;
        }
        return false;
    }

    private static void RenderList(string[] lines, ref int i, bool ordered, StringBuilder sb)
    {
        var tag = ordered ? "ol" : "ul";
        IsListItem(lines[i], out _, out var baseIndent, out _);
        sb.AppendLine($"<{tag}>");

        while (i < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                // Peek if list continues after blank line
                if (i + 1 < lines.Length && IsListItem(lines[i + 1], out var nextOrd, out var nextInd, out _) && nextOrd == ordered && nextInd == baseIndent)
                {
                    i++;
                    continue;
                }
                break;
            }

            if (!IsListItem(lines[i], out var itemOrd, out var itemInd, out var itemText))
                break;
            if (itemInd < baseIndent || (itemInd == baseIndent && itemOrd != ordered))
                break;

            if (itemInd > baseIndent)
            {
                // Nested sub-list
                RenderList(lines, ref i, itemOrd, sb);
                continue;
            }

            i++;
            // Collect continuation indented lines
            var textBuf = new StringBuilder(itemText);
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !IsListItem(lines[i], out _, out _, out _))
            {
                var leadSpaces = lines[i].Length - lines[i].TrimStart().Length;
                if (leadSpaces >= baseIndent + 2)
                {
                    textBuf.Append(' ').Append(lines[i].Trim());
                    i++;
                }
                else break;
            }

            // Task list checkbox support: [ ] or [x] in crisp ASCII
            var rendered = textBuf.ToString();
            if (rendered.StartsWith("[ ] "))
                rendered = "<span class=\"task-mark\">[ ]</span> " + RenderInline(rendered[4..]);
            else if (rendered.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                rendered = "<span class=\"task-mark is-done\">[x]</span> " + RenderInline(rendered[4..]);
            else
                rendered = RenderInline(rendered);

            sb.Append("<li>").Append(rendered);

            // Check for nested list directly inside this <li>
            if (i < lines.Length && IsListItem(lines[i], out var childOrd, out var childInd, out _) && childInd > baseIndent)
            {
                sb.AppendLine();
                RenderList(lines, ref i, childOrd, sb);
            }

            sb.AppendLine("</li>");
        }

        sb.AppendLine($"</{tag}>");
    }

    private static bool IsTableSeparator(string line)
    {
        var t = line.Trim();
        return t.Contains('|') && Regex.IsMatch(t, @"^\|?(\s*:?-{3,}:?\s*\|)+\s*:?-{3,}:?\s*\|?$");
    }

    private static List<string> SplitTableRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|')) t = t[..^1];
        return t.Split('|').Select(c => c.Trim()).ToList();
    }

    public static string RenderInline(string text)
    {
        // Protect inline code spans and already-generated HTML <a> / <span> tags from escaping
        var tokens = new List<string>();
        string Stash(string html)
        {
            var idx = tokens.Count;
            tokens.Add(html);
            return $"\u0000T{idx}\u0000";
        }

        // 1. Inline code `...`
        text = Regex.Replace(text, @"`([^`\n]+)`", m =>
            Stash($"<code>{WebUtility.HtmlEncode(m.Groups[1].Value)}</code>"));

        // 2. Preserve pre-resolved wikilink <a> tags & <span class="broken-link">
        text = Regex.Replace(text, @"<a\s+href=""[^""]+""\s+class=""wikilink"">[^<]+</a>", m => Stash(m.Value));
        text = Regex.Replace(text, @"<span\s+class=""broken-link"">[^<]+</span>", m => Stash(m.Value));

        // 3. Images ![alt](src)
        text = Regex.Replace(text, @"!\[([^\]]*)\]\(([^)\s]+)\)", m =>
            Stash($"<img src=\"{WebUtility.HtmlEncode(m.Groups[2].Value)}\" alt=\"{WebUtility.HtmlEncode(m.Groups[1].Value)}\">"));

        // 4. Markdown links [text](url)
        text = Regex.Replace(text, @"\[([^\]]+)\]\(([^)\s]+)\)", m =>
        {
            var url = m.Groups[2].Value;
            var ext = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            var attrs = ext ? " target=\"_blank\" rel=\"noopener\"" : "";
            return Stash($"<a href=\"{WebUtility.HtmlEncode(url)}\"{attrs}>{RenderFormatting(WebUtility.HtmlEncode(m.Groups[1].Value))}</a>");
        });

        // 5. HTML-escape remaining plain text & apply formatting
        text = WebUtility.HtmlEncode(text);
        text = RenderFormatting(text);

        // 6. Restore stashed HTML tokens
        text = Regex.Replace(text, @"\u0000T(\d+)\u0000", m => tokens[int.Parse(m.Groups[1].Value)]);
        return text;
    }

    private static string RenderFormatting(string escaped)
    {
        escaped = Regex.Replace(escaped, @"\*\*(.+?)\*\*", "<strong>$1</strong>");
        escaped = Regex.Replace(escaped, @"__(.+?)__", "<strong>$1</strong>");
        escaped = Regex.Replace(escaped, @"~~(.+?)~~", "<del>$1</del>");
        escaped = Regex.Replace(escaped, @"(?<!\*)\*([^*\n]+)\*(?!\*)", "<em>$1</em>");
        return escaped;
    }
}
