using System.Collections.Generic;
using System.Text;

namespace DIALOGUE.EditorTools
{
    internal enum DlgTokenKind
    {
        Plain,
        Keyword,
        Literal,
        Number,
        String,
        Escape,
        InterpolationBrace,
        Tag,
        Variable,
        Function,
        Speaker,
        Comment,
        Operator,
        LineId,
        LineFlag
    }

    internal enum DlgContextKind
    {
        Code,
        String,
        Interpolation,
        Comment,
        ImportPath
    }

    internal struct DlgSpan
    {
        public int Start;
        public int Length;
        public DlgTokenKind Kind;

        public DlgSpan(int start, int length, DlgTokenKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }
    }

    internal static class DlgScanner
    {
        public static readonly HashSet<string> Keywords = new HashSet<string>
        {
            "if", "else", "choice", "func", "while", "import", "return", "random", "shuffle", "sequence",
            "default", "break", "loop", "once"
        };

        public static readonly HashSet<string> Literals = new HashSet<string> { "true", "false" };

        private enum Mode { Code, String, Interpolation }

        private struct Frame
        {
            public Mode Mode;
            public int Depth;
            public bool ImportPath;
            public bool Fresh;
            public bool Alternatives;
        }

        public static List<DlgSpan> Highlight(string text)
        {
            var spans = new List<DlgSpan>();
            Scan(text, -1, spans);
            return spans;
        }

        public static DlgContextKind ContextAt(string text, int index) => Scan(text, index, null);

        public static string MaskNonCode(string text)
        {
            var chars = text.ToCharArray();
            foreach (DlgSpan span in Highlight(text))
            {
                if (span.Kind != DlgTokenKind.Comment && span.Kind != DlgTokenKind.String && span.Kind != DlgTokenKind.Escape)
                    continue;

                for (int i = span.Start; i < span.Start + span.Length; i++)
                {
                    if (chars[i] != '\n')
                        chars[i] = ' ';
                }
            }
            return new string(chars);
        }

        private static DlgContextKind ToContext(Frame frame) => frame.Mode switch
        {
            Mode.String => frame.ImportPath ? DlgContextKind.ImportPath : DlgContextKind.String,
            Mode.Interpolation => DlgContextKind.Interpolation,
            _ => DlgContextKind.Code
        };

        private static DlgContextKind Scan(string text, int stopAt, List<DlgSpan> spans)
        {
            var stack = new Stack<Frame>();
            stack.Push(new Frame { Mode = Mode.Code });
            int n = text.Length;
            int i = 0;
            bool pendingImport = false;

            void Add(int start, int length, DlgTokenKind kind)
            {
                if (spans == null || length <= 0)
                    return;

                if (spans.Count > 0)
                {
                    DlgSpan last = spans[spans.Count - 1];
                    if (last.Kind == kind && last.Start + last.Length == start)
                    {
                        last.Length += length;
                        spans[spans.Count - 1] = last;
                        return;
                    }
                }
                spans.Add(new DlgSpan(start, length, kind));
            }

            while (i < n)
            {
                if (stopAt >= 0 && i >= stopAt)
                    return ToContext(stack.Peek());

                Frame top = stack.Peek();

                if (top.Mode == Mode.String)
                {
                    char sc = text[i];
                    if (sc == '\\' && i + 1 < n)
                    {
                        Add(i, 2, DlgTokenKind.Escape);
                        if (stopAt == i + 1)
                            return ToContext(top);
                        i += 2;
                        continue;
                    }

                    if (top.Alternatives && (sc == '|' || sc == '}'))
                    {
                        Add(i, 1, DlgTokenKind.InterpolationBrace);
                        if (sc == '}')
                            stack.Pop();
                        i++;
                        continue;
                    }

                    if (sc == '{' && !top.ImportPath && i + 1 < n && (text[i + 1] == '~' || text[i + 1] == '&' || text[i + 1] == '>' || text[i + 1] == '=' || text[i + 1] == '#'))
                    {
                        Add(i, 2, DlgTokenKind.InterpolationBrace);
                        stack.Push(new Frame { Mode = Mode.String, Alternatives = true });
                        bool concept = text[i + 1] == '#';
                        i += 2;
                        if (concept)
                        {
                            int conceptStart = i;
                            while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                                i++;
                            if (i > conceptStart)
                                Add(conceptStart, i - conceptStart, DlgTokenKind.LineFlag);
                        }
                        continue;
                    }

                    if (sc == '"')
                    {
                        Add(i, 1, DlgTokenKind.String);
                        stack.Pop();
                        if (top.Alternatives && stack.Count > 1 && stack.Peek().Mode == Mode.String)
                            stack.Pop();
                        i++;
                        continue;
                    }

                    if (sc == '{' && !top.ImportPath)
                    {
                        Add(i, 1, DlgTokenKind.InterpolationBrace);
                        stack.Push(new Frame { Mode = Mode.Interpolation, Fresh = true });
                        i++;
                        continue;
                    }

                    Add(i, 1, DlgTokenKind.String);
                    i++;
                    continue;
                }

                char c = text[i];

                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    Add(i, 1, DlgTokenKind.Plain);
                    i++;
                    continue;
                }

                bool fresh = top.Mode == Mode.Interpolation && top.Fresh;
                if (top.Mode == Mode.Interpolation)
                {
                    top.Fresh = false;
                    stack.Pop();
                    stack.Push(top);
                }

                if (c == '#')
                {
                    int end = i;
                    while (end < n && text[end] != '\n')
                        end++;

                    if (stopAt > i && stopAt <= end)
                        return DlgContextKind.Comment;

                    Add(i, end - i, DlgTokenKind.Comment);
                    i = end;
                    pendingImport = false;
                    continue;
                }

                if (c == '"')
                {
                    Add(i, 1, DlgTokenKind.String);
                    stack.Push(new Frame { Mode = Mode.String, ImportPath = pendingImport && top.Mode == Mode.Code });
                    pendingImport = false;
                    i++;
                    continue;
                }

                pendingImport = false;

                if (top.Mode == Mode.Interpolation && c == '}')
                {
                    if (top.Depth == 0)
                    {
                        Add(i, 1, DlgTokenKind.InterpolationBrace);
                        stack.Pop();
                    }
                    else
                    {
                        top.Depth--;
                        stack.Pop();
                        stack.Push(top);
                        Add(i, 1, DlgTokenKind.Operator);
                    }
                    i++;
                    continue;
                }

                if (top.Mode == Mode.Interpolation && c == '{')
                {
                    top.Depth++;
                    stack.Pop();
                    stack.Push(top);
                    Add(i, 1, DlgTokenKind.Operator);
                    i++;
                    continue;
                }

                if (char.IsDigit(c))
                {
                    int end = i;
                    while (end < n && (char.IsDigit(text[end]) || (text[end] == '.' && end + 1 < n && char.IsDigit(text[end + 1]))))
                        end++;
                    Add(i, end - i, DlgTokenKind.Number);
                    i = end;
                    continue;
                }

                if (c == '@' && top.Mode == Mode.Code)
                {
                    int end = i + 1;
                    while (end < n && IsIdentChar(text[end]))
                        end++;
                    string tag = text.Substring(i + 1, end - i - 1);
                    Add(i, end - i, DIALOGUE.Lang.Parser.KnownFlags.Contains(tag) ? DlgTokenKind.LineFlag : DlgTokenKind.LineId);
                    i = end;
                    continue;
                }

                if (c == '$')
                {
                    int end = i + 1;
                    while (end < n && IsIdentChar(text[end]))
                        end++;
                    Add(i, end - i, DlgTokenKind.Variable);
                    i = end;
                    continue;
                }

                if (IsIdentStart(c))
                {
                    int end = i;
                    while (end < n && IsIdentChar(text[end]))
                        end++;

                    string word = text.Substring(i, end - i);
                    char next = NextNonSpace(text, end);
                    DlgTokenKind kind;

                    if (Keywords.Contains(word))
                    {
                        kind = DlgTokenKind.Keyword;
                        pendingImport = word == "import";
                    }
                    else if (Literals.Contains(word))
                        kind = DlgTokenKind.Literal;
                    else if (fresh && next != '(' && next != '.')
                        kind = DlgTokenKind.Tag;
                    else if (next == '(')
                        kind = DlgTokenKind.Function;
                    else if (next == ':' || next == '.')
                        kind = DlgTokenKind.Speaker;
                    else
                        kind = DlgTokenKind.Plain;

                    Add(i, end - i, kind);
                    i = end;
                    continue;
                }

                if (c == '=' && i + 1 < n && text[i + 1] == '>')
                {
                    Add(i, 2, DlgTokenKind.Keyword);
                    i += 2;
                    continue;
                }

                Add(i, 1, DlgTokenKind.Operator);
                i++;
            }

            return ToContext(stack.Peek());
        }

        public static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
        public static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static char NextNonSpace(string text, int index)
        {
            while (index < text.Length && (text[index] == ' ' || text[index] == '\t'))
                index++;
            return index < text.Length ? text[index] : '\0';
        }

        public static string ToRichText(string text, List<DlgSpan> spans, System.Func<DlgTokenKind, string> colorOf)
        {
            var sb = new StringBuilder(text.Length * 2);
            int pos = 0;

            foreach (DlgSpan span in spans)
            {
                if (span.Start > pos)
                    AppendEscaped(sb, text, pos, span.Start - pos, null);

                AppendEscaped(sb, text, span.Start, span.Length, span.Kind == DlgTokenKind.Plain ? null : colorOf(span.Kind));
                pos = span.Start + span.Length;
            }

            if (pos < text.Length)
                AppendEscaped(sb, text, pos, text.Length - pos, null);

            return sb.ToString();
        }

        private static void AppendEscaped(StringBuilder sb, string text, int start, int length, string color)
        {
            string chunk = text.Substring(start, length);
            bool needsNoParse = chunk.IndexOf('<') >= 0;

            if (color != null)
                sb.Append("<color=").Append(color).Append('>');

            if (needsNoParse)
                sb.Append("<noparse>").Append(chunk.Replace("</noparse>", "<</noparse><noparse>/noparse>")).Append("</noparse>");
            else
                sb.Append(chunk);

            if (color != null)
                sb.Append("</color>");
        }
    }
}
