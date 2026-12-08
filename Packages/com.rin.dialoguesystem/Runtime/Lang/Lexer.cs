using System;
using System.Collections.Generic;
using System.Text;

namespace DIALOGUE.Lang
{
    /// <summary>
    /// Single-pass tokenizer with an explicit mode stack. This is what replaces
    /// DialogueParser.RipContent(): instead of scanning the whole line three times
    /// (char loop for quotes, regex for commands, index-filter to reconcile them),
    /// it walks the text once and always knows, via the top of the stack, whether
    /// it is inside code or inside a string literal.
    /// </summary>
    public class Lexer
    {
        private enum ModeKind { Code, InString, InInterpolation, InAlternatives }

        private struct Frame
        {
            public ModeKind Kind;
            public int BraceDepth; // only meaningful for InInterpolation frames
        }

        private static readonly Dictionary<string, TokenType> Keywords = new Dictionary<string, TokenType>
        {
            { "if", TokenType.KwIf },
            { "else", TokenType.KwElse },
            { "choice", TokenType.KwChoice },
            { "func", TokenType.KwFunc },
            { "while", TokenType.KwWhile },
            { "import", TokenType.KwImport },
            { "return", TokenType.KwReturn },
            { "true", TokenType.KwTrue },
            { "false", TokenType.KwFalse },
            { "random", TokenType.KwRandom },
            { "shuffle", TokenType.KwShuffle },
            { "sequence", TokenType.KwSequence },
        };

        private readonly string source;
        private int pos;
        private int line = 1;
        private int col = 1;
        private readonly Stack<Frame> modeStack = new Stack<Frame>();

        public Lexer(string source)
        {
            this.source = source ?? string.Empty;
            modeStack.Push(new Frame { Kind = ModeKind.Code });
        }

        // Convenience overload for callers holding a List<string> (e.g. FileManager.ReadTextAsset).
        public Lexer(System.Collections.Generic.IEnumerable<string> lines)
            : this(string.Join("\n", lines)) { }

        public List<Token> Tokenize()
        {
            var tokens = new List<Token>();
            while (true)
            {
                Token t = NextToken();
                tokens.Add(t);
                if (t.Type == TokenType.Eof)
                    break;
            }
            return tokens;
        }

        private char Current => pos < source.Length ? source[pos] : '\0';
        private char Peek(int ahead = 1) => (pos + ahead) < source.Length ? source[pos + ahead] : '\0';

        private void Advance()
        {
            if (pos >= source.Length) return;
            if (source[pos] == '\n') { line++; col = 1; }
            else col++;
            pos++;
        }

        private Token Make(TokenType type, string text, int startLine, int startCol, double number = 0)
            => new Token(type, text, startLine, startCol, number);

        private Token NextToken()
        {
            if (hasPendingToken)
            {
                hasPendingToken = false;
                return pendingToken;
            }

            // A previous call may have had to flush buffered string text before it could
            // emit the delimiter that triggered the flush (closing '"' or opening '{').
            // Emit that buffered delimiter first, without re-scanning anything.
            if (pendingStringEnd)
            {
                pendingStringEnd = false;
                return Make(TokenType.StringEnd, "\"", pendingStringEndLine, pendingStringEndCol);
            }
            if (pendingInterpStart)
            {
                pendingInterpStart = false;
                return Make(TokenType.InterpStart, "{", pendingInterpStartLine, pendingInterpStartCol);
            }

            Frame top = modeStack.Peek();
            if (top.Kind == ModeKind.InString || top.Kind == ModeKind.InAlternatives)
                return NextStringToken();

            return NextCodeToken();
        }

        // Handles both "Code" and "InInterpolation" modes - they tokenize identically
        // except '{' / '}' have special meaning while inside an interpolation.
        private Token NextCodeToken()
        {
            SkipWhitespaceAndComments();

            int sLine = line, sCol = col;

            if (pos >= source.Length)
                return Make(TokenType.Eof, "", sLine, sCol);

            char c = Current;

            // Closing an interpolation block: '}' at depth 0 of the current InInterpolation frame
            if (c == '}' && modeStack.Peek().Kind == ModeKind.InInterpolation)
            {
                Frame f = modeStack.Peek();
                if (f.BraceDepth == 0)
                {
                    modeStack.Pop(); // drop InInterpolation frame, fall back to the InString frame beneath it
                    Advance();
                    return Make(TokenType.InterpEnd, "}", sLine, sCol);
                }
                f.BraceDepth--;
                ReplaceTop(f);
                Advance();
                return Make(TokenType.RBrace, "}", sLine, sCol);
            }

            if (c == '{' && modeStack.Peek().Kind == ModeKind.InInterpolation)
            {
                // a literal '{' used as part of an expression (not supported by this grammar,
                // but tracked so a stray brace doesn't get mistaken for the closing one)
                Frame f = modeStack.Peek();
                f.BraceDepth++;
                ReplaceTop(f);
                Advance();
                return Make(TokenType.LBrace, "{", sLine, sCol);
            }

            if (c == '"')
            {
                Advance();
                modeStack.Push(new Frame { Kind = ModeKind.InString });
                return Make(TokenType.StringStart, "\"", sLine, sCol);
            }

            if (char.IsDigit(c))
                return ReadNumber(sLine, sCol);

            if (char.IsLetter(c) || c == '_')
                return ReadIdentOrKeyword(sLine, sCol);

            if (c == '@')
            {
                Advance();
                if (!char.IsLetterOrDigit(Current) && Current != '_')
                    throw new LexError($"Expected a tag name after '@' at {sLine}:{sCol}", sLine, sCol);
                return Make(TokenType.Tag, ReadRawIdent(), sLine, sCol);
            }

            if (c == '$')
            {
                Advance();
                if (!char.IsLetter(Current) && Current != '_')
                    throw new LexError($"Expected a name after '$' at {sLine}:{sCol}", sLine, sCol);
                string name = ReadRawIdent();
                return Make(TokenType.DollarIdent, name, sLine, sCol);
            }

            // multi-char operators first
            if (c == '=' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.EqEq, "==", sLine, sCol); }
            if (c == '!' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.NotEq, "!=", sLine, sCol); }
            if (c == '<' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.LessEq, "<=", sLine, sCol); }
            if (c == '>' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.GreaterEq, ">=", sLine, sCol); }
            if (c == '&' && Peek() == '&') { Advance(); Advance(); return Make(TokenType.AndAnd, "&&", sLine, sCol); }
            if (c == '|' && Peek() == '|') { Advance(); Advance(); return Make(TokenType.OrOr, "||", sLine, sCol); }
            if (c == '+' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.PlusEq, "+=", sLine, sCol); }
            if (c == '-' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.MinusEq, "-=", sLine, sCol); }
            if (c == '*' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.StarEq, "*=", sLine, sCol); }
            if (c == '/' && Peek() == '=') { Advance(); Advance(); return Make(TokenType.SlashEq, "/=", sLine, sCol); }
            if (c == '=' && Peek() == '>') { Advance(); Advance(); return Make(TokenType.Arrow, "=>", sLine, sCol); }

            // single-char tokens
            switch (c)
            {
                case ':': Advance(); return Make(TokenType.Colon, ":", sLine, sCol);
                case '[': Advance(); return Make(TokenType.LBracket, "[", sLine, sCol);
                case ']': Advance(); return Make(TokenType.RBracket, "]", sLine, sCol);
                case '{': Advance(); return Make(TokenType.LBrace, "{", sLine, sCol);
                case '}': Advance(); return Make(TokenType.RBrace, "}", sLine, sCol);
                case '(': Advance(); return Make(TokenType.LParen, "(", sLine, sCol);
                case ')': Advance(); return Make(TokenType.RParen, ")", sLine, sCol);
                case ',': Advance(); return Make(TokenType.Comma, ",", sLine, sCol);
                case '.': Advance(); return Make(TokenType.Dot, ".", sLine, sCol);
                case '+': Advance(); return Make(TokenType.Plus, "+", sLine, sCol);
                case '-': Advance(); return Make(TokenType.Minus, "-", sLine, sCol);
                case '*': Advance(); return Make(TokenType.Star, "*", sLine, sCol);
                case '/': Advance(); return Make(TokenType.Slash, "/", sLine, sCol);
                case '=': Advance(); return Make(TokenType.Assign, "=", sLine, sCol);
                case '<': Advance(); return Make(TokenType.Less, "<", sLine, sCol);
                case '>': Advance(); return Make(TokenType.Greater, ">", sLine, sCol);
                case '!': Advance(); return Make(TokenType.Bang, "!", sLine, sCol);
                case '%': Advance(); return Make(TokenType.Percent, "%", sLine, sCol);
                case '?': Advance(); return Make(TokenType.Question, "?", sLine, sCol);
            }

            throw new LexError($"Unexpected character '{c}' at {sLine}:{sCol}", sLine, sCol);
        }

        // Inside a string literal: accumulate raw text until an unescaped '"' or '{'.
        private Token NextStringToken()
        {
            int sLine = line, sCol = col;
            var sb = new StringBuilder();

            while (true)
            {
                if (pos >= source.Length)
                    throw new LexError($"Unterminated string starting near {sLine}:{sCol}", sLine, sCol);

                char c = Current;

                if (c == '\\')
                {
                    Advance();
                    char esc = Current;
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '{': sb.Append('{'); break;
                        case '}': sb.Append('}'); break;
                        case '|': sb.Append('|'); break;
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        default:
                            // unknown escape: keep both characters verbatim rather than silently eating one
                            sb.Append('\\');
                            sb.Append(esc);
                            break;
                    }
                    Advance();
                    continue;
                }

                bool inAlternatives = modeStack.Peek().Kind == ModeKind.InAlternatives;

                if (inAlternatives && (c == '|' || c == '}'))
                {
                    int cLine = line, cCol = col;
                    Advance();
                    if (c == '}')
                        modeStack.Pop();
                    return EmitAfterText(sb, Make(c == '|' ? TokenType.AltSep : TokenType.AltEnd, c.ToString(), cLine, cCol), sLine, sCol);
                }

                if (inAlternatives && c == '"')
                    throw new LexError($"Alternatives opened before {line}:{col} aren't closed - add '}}' before the end of the string", line, col);

                if (c == '{' && (Peek() == '~' || Peek() == '&' || Peek() == '>' || Peek() == '=' || Peek() == '#'))
                {
                    int cLine = line, cCol = col;
                    char kind = Peek();
                    Advance();
                    Advance();
                    modeStack.Push(new Frame { Kind = ModeKind.InAlternatives });
                    return EmitAfterText(sb, Make(TokenType.AltStart, kind.ToString(), cLine, cCol), sLine, sCol);
                }

                if (c == '"')
                {
                    int qLine = line, qCol = col;
                    Advance();
                    modeStack.Pop(); // leave InString
                    if (sb.Length > 0)
                    {
                        // We consumed the closing quote already; emit the pending text first.
                        // The StringEnd token itself is returned on the *next* NextToken() call,
                        // so we rewind one "logical" step by pushing state via a pending-end flag.
                        pendingStringEnd = true;
                        pendingStringEndLine = qLine;
                        pendingStringEndCol = qCol;
                        return Make(TokenType.StringText, sb.ToString(), sLine, sCol);
                    }
                    return Make(TokenType.StringEnd, "\"", qLine, qCol);
                }

                if (c == '{')
                {
                    Advance();
                    modeStack.Push(new Frame { Kind = ModeKind.InInterpolation, BraceDepth = 0 });
                    if (sb.Length > 0)
                    {
                        pendingInterpStart = true;
                        pendingInterpStartLine = sLine;
                        pendingInterpStartCol = sCol;
                        return Make(TokenType.StringText, sb.ToString(), sLine, sCol);
                    }
                    return Make(TokenType.InterpStart, "{", sLine, sCol);
                }

                sb.Append(c);
                Advance();
            }
        }

        // --- small pending-token buffer, needed because closing a string or opening an
        // interpolation can require emitting TWO tokens (flush text, then the delimiter) ---
        private bool pendingStringEnd, pendingInterpStart;
        private int pendingStringEndLine, pendingStringEndCol, pendingInterpStartLine, pendingInterpStartCol;

        private Token pendingToken;
        private bool hasPendingToken;

        private Token EmitAfterText(StringBuilder sb, Token delimiter, int sLine, int sCol)
        {
            if (sb.Length == 0)
                return delimiter;

            pendingToken = delimiter;
            hasPendingToken = true;
            return Make(TokenType.StringText, sb.ToString(), sLine, sCol);
        }

        private void ReplaceTop(Frame updated)
        {
            modeStack.Pop();
            modeStack.Push(updated);
        }

        private void SkipWhitespaceAndComments()
        {
            while (pos < source.Length)
            {
                char c = Current;
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { Advance(); continue; }
                if (c == '#')
                {
                    while (pos < source.Length && Current != '\n') Advance();
                    continue;
                }
                break;
            }
        }

        private Token ReadNumber(int sLine, int sCol)
        {
            var sb = new StringBuilder();
            while (char.IsDigit(Current)) { sb.Append(Current); Advance(); }
            if (Current == '.' && char.IsDigit(Peek()))
            {
                sb.Append(Current); Advance();
                while (char.IsDigit(Current)) { sb.Append(Current); Advance(); }
            }
            double value = double.Parse(sb.ToString(), System.Globalization.CultureInfo.InvariantCulture);
            return Make(TokenType.Number, sb.ToString(), sLine, sCol, value);
        }

        private string ReadRawIdent()
        {
            var sb = new StringBuilder();
            while (char.IsLetterOrDigit(Current) || Current == '_') { sb.Append(Current); Advance(); }
            return sb.ToString();
        }

        private Token ReadIdentOrKeyword(int sLine, int sCol)
        {
            string text = ReadRawIdent();
            if (Keywords.TryGetValue(text, out TokenType kw))
                return Make(kw, text, sLine, sCol);
            return Make(TokenType.Ident, text, sLine, sCol);
        }
    }

    public class LexError : Exception
    {
        public int Line { get; }
        public int Column { get; }

        public LexError(string message, int line = 0, int column = 0) : base(message)
        {
            Line = line;
            Column = column;
        }
    }
}