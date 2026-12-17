using System.Text;
using System.Text.RegularExpressions;

namespace ApiPin.Core.Formatting;

/// <summary>
/// Tolerant pretty-printer for HTML and malformed XML: one tag per line, indented by nesting. Never throws; content of
/// script/style is re-indented, content of pre/textarea is kept exactly. Output is for display, not for re-sending.
/// </summary>
public static partial class MarkupFormatter
{
    private const string Indent = "  ";

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>Elements whose content is not markup.</summary>
    private static readonly HashSet<string> RawTextElements = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "pre", "textarea" };

    /// <summary>Elements whose whitespace matters, so their content is written as is.</summary>
    private static readonly HashSet<string> PreservedElements = new(StringComparer.OrdinalIgnoreCase) { "pre", "textarea" };

    /// <summary>HTML elements a second opening tag implicitly closes, e.g. &lt;li&gt;a&lt;li&gt;b.</summary>
    private static readonly HashSet<string> SelfClosingSiblings = new(StringComparer.OrdinalIgnoreCase) { "li", "p", "option", "tr", "td", "th", "dt", "dd" };

    private enum Kind { Open, Close, SelfClosing, Text, Comment, Other }

    private readonly record struct Node(Kind Kind, string Text, string Name);

    /// <summary>Indented markup, or null when the text has no tags.</summary>
    public static string? TryPretty(string text, bool html)
    {
        var nodes = Parse(text, html);
        if (!nodes.Any(n => n.Kind is Kind.Open or Kind.Close or Kind.SelfClosing)) return null;

        var sb = new StringBuilder(text.Length + text.Length / 4);
        var stack = new List<string>();
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            switch (node.Kind)
            {
                case Kind.Open:
                    if (html && SelfClosingSiblings.Contains(node.Name) && stack.Count > 0 && stack[^1].Equals(node.Name, StringComparison.OrdinalIgnoreCase))
                        stack.RemoveAt(stack.Count - 1);

                    // <tag>text</tag> and <tag></tag> stay on one line.
                    if (i + 2 < nodes.Count && nodes[i + 1].Kind == Kind.Text && IsCloseOf(nodes[i + 2], node.Name) && !nodes[i + 1].Text.Contains('\n'))
                    {
                        Line(sb, stack.Count, node.Text + nodes[i + 1].Text + nodes[i + 2].Text);
                        i += 2;
                    }
                    else if (i + 1 < nodes.Count && IsCloseOf(nodes[i + 1], node.Name))
                    {
                        Line(sb, stack.Count, node.Text + nodes[i + 1].Text);
                        i += 1;
                    }
                    else if (PreservedElements.Contains(node.Name) && i + 1 < nodes.Count && nodes[i + 1].Kind == Kind.Text)
                    {
                        // Whitespace inside <pre> is content: write it untouched, closing tag straight after.
                        var close = i + 2 < nodes.Count && IsCloseOf(nodes[i + 2], node.Name) ? nodes[i + 2].Text : "";
                        Line(sb, stack.Count, node.Text + nodes[i + 1].Text + close);
                        i += close.Length > 0 ? 2 : 1;
                    }
                    else
                    {
                        Line(sb, stack.Count, node.Text);
                        if (!(html && VoidElements.Contains(node.Name))) stack.Add(node.Name);
                    }
                    break;

                case Kind.Close:
                    var at = stack.FindLastIndex(n => n.Equals(node.Name, StringComparison.OrdinalIgnoreCase));
                    if (at >= 0) stack.RemoveRange(at, stack.Count - at);
                    Line(sb, stack.Count, node.Text);
                    break;

                case Kind.Text when i > 0 && nodes[i - 1].Kind == Kind.Open && RawTextElements.Contains(nodes[i - 1].Name):
                    foreach (var line in Dedent(node.Text)) Line(sb, line.Length == 0 ? 0 : stack.Count, line);
                    break;

                case Kind.Text:
                    Line(sb, stack.Count, node.Text);
                    break;

                default:
                    Line(sb, stack.Count, node.Text);
                    break;
            }
        }
        return sb.ToString();
    }

    private static bool IsCloseOf(Node node, string name) => node.Kind == Kind.Close && node.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static void Line(StringBuilder sb, int depth, string text)
    {
        if (sb.Length > 0) sb.Append(Environment.NewLine);
        for (var d = 0; d < depth; d++) sb.Append(Indent);
        sb.Append(text);
    }

    private static List<Node> Parse(string text, bool html)
    {
        var nodes = new List<Node>();
        var i = 0;
        var textStart = 0;

        void FlushText(int end)
        {
            if (end <= textStart) return;
            var raw = text[textStart..end];
            var collapsed = WhitespaceRegex().Replace(raw, " ").Trim();
            if (collapsed.Length > 0) nodes.Add(new(Kind.Text, collapsed, ""));
        }

        while (i < text.Length)
        {
            var lt = text.IndexOf('<', i);
            if (lt < 0 || lt + 1 >= text.Length) break;
            var next = text[lt + 1];

            if (text.AsSpan(lt).StartsWith("<!--"))
            {
                FlushText(lt);
                var end = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 3;
                nodes.Add(new(Kind.Comment, text[lt..end], ""));
                i = textStart = end;
                continue;
            }
            if (text.AsSpan(lt).StartsWith("<![CDATA["))
            {
                FlushText(lt);
                var end = text.IndexOf("]]>", lt, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 3;
                nodes.Add(new(Kind.Other, text[lt..end], ""));
                i = textStart = end;
                continue;
            }
            if (!(char.IsAsciiLetter(next) || next is '/' or '!' or '?' or '_'))
            {
                i = lt + 1; // a bare '<' in text
                continue;
            }

            FlushText(lt);
            var close = TagEnd(text, lt);
            var tag = text[lt..close];
            i = textStart = close;

            if (next is '!' or '?')
            {
                nodes.Add(new(Kind.Other, tag, ""));
                continue;
            }

            var isClose = next == '/';
            var name = TagName(tag, isClose ? 2 : 1);
            if (isClose)
            {
                nodes.Add(new(Kind.Close, tag, name));
                continue;
            }

            var selfClosing = tag.EndsWith("/>", StringComparison.Ordinal);
            nodes.Add(new(selfClosing ? Kind.SelfClosing : Kind.Open, tag, name));

            // Script, style, pre and textarea hold raw text up to their closing tag.
            if (html && !selfClosing && RawTextElements.Contains(name))
            {
                var end = text.IndexOf("</" + name, close, StringComparison.OrdinalIgnoreCase);
                if (end < 0) end = text.Length;
                var content = text[close..end];
                if (content.Trim().Length > 0)
                    nodes.Add(new(Kind.Text, PreservedElements.Contains(name) ? content : content.Trim('\r', '\n'), ""));
                i = textStart = end;
            }
        }
        FlushText(text.Length);
        return nodes;
    }

    /// <summary>Index just past the '&gt;' that ends the tag at <paramref name="start"/>, skipping quoted attribute values.</summary>
    private static int TagEnd(string text, int start)
    {
        char quote = '\0';
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }
        return text.Length;
    }

    private static string TagName(string tag, int from)
    {
        var end = from;
        while (end < tag.Length && (char.IsAsciiLetterOrDigit(tag[end]) || tag[end] is ':' or '-' or '_' or '.')) end++;
        return tag[from..end];
    }

    /// <summary>Lines of a script or style body with their common leading whitespace removed.</summary>
    private static IEnumerable<string> Dedent(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var common = lines.Where(l => l.Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        return lines.Select(l => l.Length == 0 ? l : l[common..]);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
