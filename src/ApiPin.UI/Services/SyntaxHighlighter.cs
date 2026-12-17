using System.Text;
using System.Text.RegularExpressions;
using ApiPin.Core.Formatting;

namespace ApiPin.UI.Services;

/// <summary>Languages the highlighter can colour.</summary>
public enum SyntaxKind { None, Json, Markup, JavaScript, GraphQl }

/// <summary>Turns body text into HTML with token spans (tk-*) or search marks. Output is always HTML-escaped.</summary>
public static partial class SyntaxHighlighter
{
    /// <summary>Above this size the body is shown as plain text, to keep rendering fast.</summary>
    public const int MaxHighlightChars = 400_000;

    public const int MaxSearchMarks = 2_000;

    /// <summary>A coloured run of the source text.</summary>
    public readonly record struct Token(int Start, int Length, string Class);

    /// <summary>
    /// A run that sits on top of the syntax colours, e.g. a {{variable}} reference. With <paramref name="Match"/> set it is
    /// search hit number Match, drawn as &lt;mark data-m="Match"&gt; (possibly in pieces, where it crosses a token edge).
    /// </summary>
    public readonly record struct Overlay(int Start, int Length, string Class, int Match = -1);

    public static SyntaxKind KindOf(BodyKind kind) => kind switch
    {
        BodyKind.Json => SyntaxKind.Json,
        BodyKind.Xml or BodyKind.Html => SyntaxKind.Markup,
        BodyKind.JavaScript => SyntaxKind.JavaScript,
        _ => SyntaxKind.None,
    };

    /// <summary>
    /// A body as a code view: syntax colours, one <c>span.ln</c> per line (numbered by <c>data-n</c>), and on lines that open
    /// an indented block a fold toggle with <c>data-end</c> = index of the last line the fold hides. Search hits (case-insensitive)
    /// are numbered marks that keep the colours underneath.
    /// </summary>
    public static (string Html, int Matches) RenderCode(string text, SyntaxKind kind, string search)
    {
        var large = text.Length > MaxHighlightChars;
        var tokens = kind == SyntaxKind.None || large ? [] : Tokenize(text, kind);
        var marks = new List<Overlay>();
        if (search.Length > 0)
        {
            var pos = 0;
            while (marks.Count < MaxSearchMarks)
            {
                var hit = text.IndexOf(search, pos, StringComparison.OrdinalIgnoreCase);
                if (hit < 0) break;
                marks.Add(new(hit, search.Length, "", marks.Count));
                pos = hit + search.Length;
            }
        }
        return (Render(text, tokens, marks, Folds(text, foldable: !large)), marks.Count);
    }

    /// <summary>Fold range of a line: <see cref="End"/> is the last hidden line (-1: not foldable), <see cref="Close"/> the closing line's text shown when folded.</summary>
    private readonly record struct LineFold(int End, string? Close);

    /// <summary>Indentation-based folds: a line followed by deeper-indented lines folds them, plus a closing }, ] or &lt;/tag&gt; line at its own depth.</summary>
    private static LineFold[] Folds(string text, bool foldable)
    {
        var starts = new List<int> { 0 };
        for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) starts.Add(i + 1);
        var count = starts.Count;
        var folds = new LineFold[count];
        Array.Fill(folds, new LineFold(-1, null));
        if (!foldable) return folds;

        var indent = new int[count];
        for (var l = 0; l < count; l++)
        {
            var end = l + 1 < count ? starts[l + 1] - 1 : text.Length;
            var p = starts[l];
            while (p < end && text[p] is ' ' or '\t') p++;
            indent[l] = p >= end || (p == end - 1 && text[p] == '\r') ? -1 : p - starts[l];
        }

        for (var l = 0; l < count; l++)
        {
            if (indent[l] < 0 || !IsOpener(LineText(text, starts, l))) continue;
            var next = l + 1;
            while (next < count && indent[next] < 0) next++;
            if (next >= count || indent[next] <= indent[l]) continue;

            var j = next + 1;
            while (j < count && (indent[j] < 0 || indent[j] > indent[l])) j++;
            if (j < count && indent[j] == indent[l] && LineText(text, starts, j) is var closing && IsCloser(closing))
            {
                folds[l] = new(j, closing);
            }
            else
            {
                var last = j - 1;
                while (last > l && indent[last] < 0) last--;
                folds[l] = new(last, null);
            }
        }
        return folds;
    }

    private static string LineText(string text, List<int> starts, int line)
    {
        var end = line + 1 < starts.Count ? starts[line + 1] - 1 : text.Length;
        return text[starts[line]..end].Trim();
    }

    /// <summary>
    /// A line that can start a block: ends with {, [, ( or : (JSON, JS, YAML-like text), or is an opening tag. This keeps
    /// verbatim text such as the inside of a &lt;pre&gt;, which has its own indentation, from getting fold toggles.
    /// </summary>
    private static bool IsOpener(string line) =>
        line.EndsWith('{') || line.EndsWith('[') || line.EndsWith('(') || line.EndsWith(':')
        || (line.StartsWith('<') && !line.StartsWith("</") && line.EndsWith('>') && !line.EndsWith("/>") && !line.Contains("</"));

    private static bool IsCloser(string line) => line.StartsWith('}') || line.StartsWith(']') || line.StartsWith(')') || line.StartsWith("</");

    /// <summary>
    /// Syntax-coloured HTML with overlay spans (sorted, non-overlapping) wrapped around their runs. Overlay text is masked
    /// before tokenizing so e.g. an unquoted <c>{{id}}</c> in JSON doesn't turn into stray number or keyword tokens.
    /// </summary>
    public static string Highlight(string text, SyntaxKind kind, IReadOnlyList<Overlay> overlays)
    {
        if (kind == SyntaxKind.None || text.Length > MaxHighlightChars)
            return Render(text, [], overlays);

        var source = text;
        if (overlays.Count > 0)
        {
            var chars = text.ToCharArray();
            foreach (var o in overlays) chars.AsSpan(o.Start, o.Length).Fill('x');
            source = new string(chars);
        }
        return Render(text, Tokenize(source, kind), overlays);
    }

    private static List<Token> Tokenize(string text, SyntaxKind kind) => kind switch
    {
        SyntaxKind.Json => Json(text),
        SyntaxKind.Markup => Markup(text),
        SyntaxKind.JavaScript => JavaScript(text),
        SyntaxKind.GraphQl => GraphQl(text),
        _ => [],
    };

    private static readonly HashSet<string> JsKeywords =
    [
        "async", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else",
        "export", "extends", "finally", "for", "from", "function", "if", "import", "in", "instanceof", "let", "new", "of", "return",
        "static", "super", "switch", "this", "throw", "try", "typeof", "var", "void", "while", "with", "yield",
    ];

    private static readonly HashSet<string> GraphQlKeywords =
    [
        "query", "mutation", "subscription", "fragment", "on", "type", "input", "enum", "interface", "union", "scalar", "schema",
        "extend", "directive", "implements", "repeatable",
    ];

    private static List<Token> JavaScript(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var start = i;
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                i = LineEnd(text, i);
                tokens.Add(new(start, i - start, "tk-comment"));
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                tokens.Add(new(start, i - start, "tk-comment"));
            }
            else if (c is '"' or '\'' or '`')
            {
                i = StringEnd(text, i, multiline: c == '`');
                tokens.Add(new(start, i - start, "tk-str"));
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                i = NumberEnd(text, i);
                tokens.Add(new(start, i - start, "tk-num"));
            }
            else if (IsIdentStart(c))
            {
                i = IdentEnd(text, i);
                var word = text[start..i];
                var cls = word switch
                {
                    "true" or "false" => "tk-bool",
                    "null" or "undefined" or "NaN" => "tk-null",
                    _ when JsKeywords.Contains(word) => "tk-kw",
                    _ when NextNonSpace(text, i) == '(' => "tk-fn",
                    _ => null,
                };
                if (cls is not null) tokens.Add(new(start, i - start, cls));
            }
            else
            {
                i++;
            }
        }
        return tokens;
    }

    private static List<Token> GraphQl(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var start = i;
            if (c == '#')
            {
                i = LineEnd(text, i);
                tokens.Add(new(start, i - start, "tk-comment"));
            }
            else if (c == '"' && text.AsSpan(i).StartsWith("\"\"\""))
            {
                var end = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 3;
                tokens.Add(new(start, i - start, "tk-str"));
            }
            else if (c == '"')
            {
                i = StringEnd(text, i, multiline: false);
                tokens.Add(new(start, i - start, "tk-str"));
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                i = NumberEnd(text, i + 1);
                tokens.Add(new(start, i - start, "tk-num"));
            }
            else if ((c is '$' or '@') && i + 1 < text.Length && IsIdentStart(text[i + 1]))
            {
                i = IdentEnd(text, i + 1);
                tokens.Add(new(start, i - start, c == '$' ? "tk-key" : "tk-attr"));
            }
            else if (IsIdentStart(c))
            {
                i = IdentEnd(text, i);
                var word = text[start..i];
                var cls = word switch
                {
                    "true" or "false" => "tk-bool",
                    "null" => "tk-null",
                    _ when GraphQlKeywords.Contains(word) => "tk-kw",
                    _ when NextNonSpace(text, i) == ':' => "tk-attr",
                    _ when char.IsAsciiLetterUpper(word[0]) => "tk-tag",
                    _ => null,
                };
                if (cls is not null) tokens.Add(new(start, i - start, cls));
            }
            else
            {
                i++;
            }
        }
        return tokens;
    }

    private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c is '_' or '$';

    private static int IdentEnd(string text, int i)
    {
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '$')) i++;
        return i;
    }

    private static int NumberEnd(string text, int i)
    {
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '.' or '_'
               || (text[i] is '+' or '-' && text[i - 1] is 'e' or 'E'))) i++;
        return i;
    }

    private static int LineEnd(string text, int i)
    {
        var end = text.IndexOf('\n', i);
        return end < 0 ? text.Length : end;
    }

    /// <summary>End of a quoted string starting at <paramref name="i"/>; an unclosed one stops at the line end unless multi-line.</summary>
    private static int StringEnd(string text, int i, bool multiline)
    {
        var quote = text[i++];
        while (i < text.Length && text[i] != quote && (multiline || text[i] != '\n')) i += text[i] == '\\' ? 2 : 1;
        return Math.Min(i < text.Length && text[i] == quote ? i + 1 : i, text.Length);
    }

    private static char NextNonSpace(string text, int i)
    {
        while (i < text.Length && text[i] is ' ' or '\t') i++;
        return i < text.Length ? text[i] : '\0';
    }

    /// <summary>
    /// Escaped text with token spans; overlays nest inside tokens and are split at token edges if they straddle one.
    /// With <paramref name="lines"/>, each line is wrapped in its own span (see <see cref="RenderCode"/>).
    /// </summary>
    private static string Render(string text, List<Token> tokens, IReadOnlyList<Overlay> overlays, LineFold[]? lines = null)
    {
        var w = new Writer(text, lines);
        var oi = 0;
        var pos = 0;
        foreach (var t in tokens)
        {
            WriteWithOverlays(w, pos, t.Start, overlays, ref oi);
            w.Open("<span class=\"" + t.Class + "\">", "</span>");
            WriteWithOverlays(w, t.Start, t.Start + t.Length, overlays, ref oi);
            w.Close();
            pos = t.Start + t.Length;
        }
        WriteWithOverlays(w, pos, text.Length, overlays, ref oi);
        return w.Finish();
    }

    private static void WriteWithOverlays(Writer w, int from, int to, IReadOnlyList<Overlay> overlays, ref int oi)
    {
        var pos = from;
        while (pos < to)
        {
            while (oi < overlays.Count && overlays[oi].Start + overlays[oi].Length <= pos) oi++;
            if (oi >= overlays.Count || overlays[oi].Start >= to)
            {
                w.Text(pos, to);
                return;
            }

            var o = overlays[oi];
            var start = Math.Max(o.Start, pos);
            var end = Math.Min(o.Start + o.Length, to);
            w.Text(pos, start);
            if (o.Match >= 0) w.Open("<mark data-m=\"" + o.Match + "\">", "</mark>");
            else w.Open("<span class=\"" + o.Class + "\">", "</span>");
            w.Text(start, end);
            w.Close();
            pos = end;
        }
    }

    /// <summary>
    /// Builds the HTML. In line mode a newline closes every open span, ends the line's span and reopens them on the next
    /// line, so each line is a self-contained element that can be hidden when folded.
    /// </summary>
    private sealed class Writer(string text, LineFold[]? lines)
    {
        private readonly StringBuilder _sb = new(text.Length * 2 + (lines?.Length ?? 0) * 40);
        private readonly List<(string Open, string Close)> _open = [];
        private int _line = -1;

        public void Open(string open, string close)
        {
            if (lines is not null && _line < 0) StartLine();
            _sb.Append(open);
            _open.Add((open, close));
        }

        public void Close()
        {
            _sb.Append(_open[^1].Close);
            _open.RemoveAt(_open.Count - 1);
        }

        public void Text(int from, int to)
        {
            if (to <= from) return;
            if (lines is null)
            {
                Append(_sb, text.AsSpan(from, to - from));
                return;
            }

            if (_line < 0) StartLine();
            var pos = from;
            while (pos < to)
            {
                var nl = text.IndexOf('\n', pos, to - pos);
                var end = nl < 0 ? to : nl;
                foreach (var c in text.AsSpan(pos, end - pos))
                    if (c != '\r') AppendChar(_sb, c); // CR LF: the HTML parser would turn a lone CR into a second line break
                if (nl < 0) return;

                EndLine();
                StartLine();
                pos = nl + 1;
            }
        }

        public string Finish()
        {
            if (lines is not null)
            {
                if (_line < 0) StartLine();
                EndLine();
            }
            return _sb.ToString();
        }

        private void StartLine()
        {
            _line++;
            var fold = _line < lines!.Length ? lines[_line] : new LineFold(-1, null);
            _sb.Append("<span class=\"ln\" data-n=\"").Append(_line + 1).Append('"');
            if (fold.End > _line) _sb.Append(" data-end=\"").Append(fold.End).Append("\"><span class=\"fold\" title=\"Fold\"></span>");
            else _sb.Append('>');
            foreach (var (open, _) in _open) _sb.Append(open);
        }

        private void EndLine()
        {
            for (var i = _open.Count - 1; i >= 0; i--) _sb.Append(_open[i].Close);
            var fold = _line < lines!.Length ? lines[_line] : new LineFold(-1, null);
            if (fold.End > _line)
            {
                _sb.Append("<span class=\"tail\" data-close=\"");
                Append(_sb, fold.Close);
                _sb.Append("\"></span>");
            }
            _sb.Append("\n</span>");
        }
    }

    private static List<Token> Json(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"')
            {
                var start = i;
                i = StringEnd(text, i, multiline: false);
                tokens.Add(new(start, i - start, NextNonSpace(text, i) == ':' ? "tk-key" : "tk-str"));
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                var start = i++;
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or 'e' or 'E' or '+' or '-')) i++;
                tokens.Add(new(start, i - start, "tk-num"));
            }
            else if (char.IsAsciiLetter(c))
            {
                var start = i++;
                while (i < text.Length && char.IsAsciiLetter(text[i])) i++;
                var word = text.AsSpan(start, i - start);
                if (word is "true" or "false") tokens.Add(new(start, i - start, "tk-bool"));
                else if (word is "null") tokens.Add(new(start, i - start, "tk-null"));
            }
            else
            {
                i++;
            }
        }
        return tokens;
    }

    private static List<Token> Markup(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('<', i);
            if (open < 0) break;

            if (text.AsSpan(open).StartsWith("<!--"))
            {
                var end = text.IndexOf("-->", open, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 3;
                tokens.Add(new(open, end - open, "tk-comment"));
                i = end;
                continue;
            }

            // A '<' that can't start a tag (e.g. "a < b" in text) is just text.
            if (open + 1 >= text.Length || !(char.IsAsciiLetter(text[open + 1]) || text[open + 1] is '/' or '!' or '?' or '_'))
            {
                i = open + 1;
                continue;
            }

            var close = TagEnd(text, open);
            var name = Tag(tokens, text, open, close);
            i = close;

            // Script and style bodies aren't markup: colour scripts as JavaScript, leave styles plain.
            if (name is not null && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase)))
            {
                var end = text.IndexOf("</" + name, close, StringComparison.OrdinalIgnoreCase);
                if (end < 0) end = text.Length;
                if (name.Equals("script", StringComparison.OrdinalIgnoreCase))
                    foreach (var t in JavaScript(text[close..end])) tokens.Add(t with { Start = t.Start + close });
                i = end;
            }
        }
        return tokens;
    }

    /// <summary>Index just past the '&gt;' ending the tag at <paramref name="start"/>; a '&gt;' inside a quoted attribute value doesn't count.</summary>
    private static int TagEnd(string text, int start)
    {
        var quote = '\0';
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '>') return i + 1;
            else if (c == '<') return i; // unclosed tag: stop before the next one
        }
        return text.Length;
    }

    /// <summary>Adds the tag's tokens; returns its name when it is an opening tag that isn't self-closing.</summary>
    private static string? Tag(List<Token> tokens, string text, int open, int close)
    {
        var tag = text[open..close];
        var match = TagNameRegex().Match(tag);
        if (!match.Success) return null;

        Add(tokens, open + match.Groups[1].Index, match.Groups[1].Length, "tk-punc");
        Add(tokens, open + match.Groups[2].Index, match.Groups[2].Length, "tk-tag");

        var restStart = match.Length;
        var rest = tag[restStart..];
        var pos = 0;
        foreach (Match attr in AttributeRegex().Matches(rest))
        {
            Add(tokens, open + restStart + attr.Groups[1].Index, attr.Groups[1].Length, "tk-attr");
            Add(tokens, open + restStart + attr.Groups[3].Index, attr.Groups[3].Length, "tk-str");
            pos = attr.Index + attr.Length;
        }

        var tail = rest.AsSpan(pos);
        var punct = tail.EndsWith("/>") || tail.EndsWith("?>") ? 2 : tail.EndsWith(">") ? 1 : 0;
        Add(tokens, close - punct, punct, "tk-punc");
        return match.Groups[1].Value == "<" && !tail.EndsWith("/>") ? match.Groups[2].Value : null;
    }

    private static void Add(List<Token> tokens, int start, int length, string cls)
    {
        if (length > 0) tokens.Add(new(start, length, cls));
    }

    private static void Append(StringBuilder sb, ReadOnlySpan<char> text)
    {
        foreach (var c in text) AppendChar(sb, c);
    }

    private static void AppendChar(StringBuilder sb, char c)
    {
        switch (c)
        {
            case '<': sb.Append("&lt;"); break;
            case '>': sb.Append("&gt;"); break;
            case '&': sb.Append("&amp;"); break;
            case '"': sb.Append("&quot;"); break;
            default: sb.Append(c); break;
        }
    }

    [GeneratedRegex(@"^(</?|<\?|<!)([\w:.\-]*)")]
    private static partial Regex TagNameRegex();

    [GeneratedRegex(@"([\w:.\-]+)(\s*=\s*)(""[^""]*""|'[^']*')")]
    private static partial Regex AttributeRegex();
}
