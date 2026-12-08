using System.Collections.Generic;
using System.Linq;

namespace DIALOGUE.Lang
{
    public class ParseError : System.Exception
    {
        public int Line { get; }
        public int Column { get; }

        public ParseError(string message, int line = 0, int column = 0) : base(message)
        {
            Line = line;
            Column = column;
        }
    }

    /// <summary>
    /// Recursive-descent parser over the token stream produced by Lexer.
    /// Produces a List&lt;Stmt&gt; (a program). This does not execute anything -
    /// that's the interpreter's job, built on top of this tree next.
    /// </summary>
    public class Parser
    {
        private readonly List<Token> tokens;
        private int pos;
        private readonly bool restrictedTopLevel;
        private readonly string sourceName;
        private readonly HashSet<string> lineIds = new HashSet<string>();
        private readonly List<TextSpan> textSpans = new List<TextSpan>();
        private int stringDepth;
        private int markDepth;
        public static readonly HashSet<string> KnownFlags = new HashSet<string> { "plain" };
        private int funcDepth;
        private int loopDepth;

        public Parser(List<Token> tokens, bool restrictedTopLevel = false, string sourceName = "<source>")
        {
            this.tokens = tokens;
            this.restrictedTopLevel = restrictedTopLevel;
            this.sourceName = string.IsNullOrEmpty(sourceName) ? "<source>" : sourceName;
        }

        public static List<Stmt> ParseSource(string source, string sourceName = "<source>")
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Tokenize();
            var parser = new Parser(tokens, sourceName: sourceName);
            return parser.ParseProgram();
        }
        
        public static InterpolatedStringExpr ParseText(string content, string lineId = null)
        {
            var parser = new Parser(new Lexer("\"" + (content ?? string.Empty) + "\"").Tokenize());
            InterpolatedStringExpr text = parser.ParseInterpolatedString();
            if (!parser.Check(TokenType.Eof))
                throw parser.Error($"Unexpected {parser.Current.Type} after the end of the text - write quotes as \\\"");
            if (lineId != null)
            {
                int index = 0;
                RekeyAlternatives(text, lineId, ref index);
            }
            return text;
        }

        public static List<Stmt> ParseImportFile(string source, string sourceName = "<source>")
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Tokenize();
            var parser = new Parser(tokens, restrictedTopLevel: true, sourceName: sourceName);
            return parser.ParseProgram();
        }


        // Convenience overload so callers like FileManager.ReadTextAsset(...), which
        // hand back a List<string> (one entry per line), don't need to string.Join
        // themselves before parsing.
        public static List<Stmt> ParseSource(IEnumerable<string> lines)
            => ParseSource(string.Join("\n", lines));

        // Convenience overload for FileManager.ReadTextAsset(...), which returns lines
        // rather than a single string. Just glues them back with newlines - the lexer
        // treats newlines as insignificant whitespace anyway (blocks use { }, not indentation),
        // so this is a pure convenience join, not a behavior change.
        public static List<Stmt> ParseSource(List<string> lines)
        {
            return ParseSource(string.Join("\n", lines));
        }

        // ----------------- token stream helpers -----------------

        private Token Current => tokens[pos];
        private Token PeekAt(int ahead) => tokens[System.Math.Min(pos + ahead, tokens.Count - 1)];

        private Token Advance()
        {
            Token t = tokens[pos];
            if (pos < tokens.Count - 1) pos++;
            return t;
        }

        private bool Check(TokenType type) => Current.Type == type;

        private ParseError Error(string message) => new ParseError(message, Current.Line, Current.Column);

        private bool Match(TokenType type)
        {
            if (!Check(type)) return false;
            Advance();
            return true;
        }

        private Token Expect(TokenType type, string context)
        {
            if (!Check(type))
                throw Error($"Expected {type} {context}, got {Current.Type} ('{Current.Text}') at {Current.Line}:{Current.Column}");
            return Advance();
        }

        // ----------------- program / statements -----------------

        public List<Stmt> ParseProgram()
        {
            var stmts = new List<Stmt>();
            while (!Check(TokenType.Eof))
            {
                if (restrictedTopLevel &&
                    Current.Type != TokenType.KwFunc &&
                    Current.Type != TokenType.KwImport &&
                    !IsDefaultStart())
                {
                    throw Error(
                        $"Imported .dlgh files can only contain top-level 'func' declarations " +
                        $"('import's and 'default's), got {Current.Type} ('{Current.Text}') at {Current.Line}:{Current.Column}. " +
                        "Move this code inside a func.");
                }
                stmts.Add(ParseStatement());
            }
            return stmts;
        }
        

        private List<Stmt> ParseBlock()
        {
            Expect(TokenType.LBrace, "to start a block");
            var stmts = new List<Stmt>();
            while (!Check(TokenType.RBrace) && !Check(TokenType.Eof))
            {
                if (Check(TokenType.KwFunc) || Check(TokenType.KwImport))
                    throw Error(
                        $"'{Current.Text}' is only allowed at the top level of a file, got it inside a block at {Current.Line}:{Current.Column}");
                stmts.Add(ParseStatement());
            }
            Expect(TokenType.RBrace, "to close a block");
            return stmts;
        }

        private Stmt ParseStatement()
        {
            switch (Current.Type)
            {
                case TokenType.KwImport: return ParseImport();
                case TokenType.KwFunc: return ParseFuncDecl();
                case TokenType.KwReturn: return ParseReturn();
                case TokenType.KwWhile: return ParseWhile();
                case TokenType.KwIf: return ParseIf();
                case TokenType.KwChoice: return ParseChoice();
                case TokenType.KwRandom:
                case TokenType.KwShuffle:
                case TokenType.KwSequence: return ParseRandom();
                case TokenType.DollarIdent: return ParseVarAssign();
                case TokenType.StringStart: return ParseNarration();
                case TokenType.Ident: return ParseIdentStatement();
                default:
                    throw Error($"Unexpected token {Current.Type} ('{Current.Text}') at {Current.Line}:{Current.Column}");
            }
        }
        private bool IsDefaultStart() =>
            Check(TokenType.Ident) && Current.Text == "default" && PeekAt(1).Type == TokenType.DollarIdent;

        private Stmt ParseIdentStatement()
        {
            TokenType next = PeekAt(1).Type;

            if (IsDefaultStart())
                return ParseDefault();

            if (Current.Text == "break" && next != TokenType.Colon && next != TokenType.LParen && next != TokenType.Dot)
                return ParseBreak();

            if (next == TokenType.Colon)
                return ParseDialogue();

            if (next == TokenType.LParen || next == TokenType.Dot)
            {
                var expressions = new List<Expr>
                {
                    ParseCallExprFromIdent()
                };

                while (Match(TokenType.Comma))
                {
                    if (!Check(TokenType.Ident))
                        throw Error(
                            $"Expected expression after ',' at {Current.Line}:{Current.Column}"
                        );

                    expressions.Add(ParseCallExprFromIdent());
                }

                return new ExpressionStmt
                {
                    Expressions = expressions
                };
            }

            throw Error(
                $"'{Current.Text}' at {Current.Line}:{Current.Column} isn't followed by ':' or a call."
            );
        }
        
        // Speaker: "text" [Cmd(args)] [Cmd2(args)]
        private Stmt ParseDialogue()
        {
            string speaker = Expect(TokenType.Ident, "as a speaker name").Text;
            Expect(TokenType.Colon, "after speaker name");
            var text = ParseLineText();

            var stmt = new DialogueStmt { Speaker = speaker, Text = text };
            while (Check(TokenType.LBracket))
            {
                Advance();
                stmt.InlineCommands.Add(ParseCallExprFromIdent());
                Expect(TokenType.RBracket, "to close inline command");
            }
            stmt.Tags = ParseLineTags(text);
            return stmt;
        }

        // A bare string with no "Speaker:" prefix - narration.
        private Stmt ParseNarration()
        {
            var text = ParseLineText();
            var stmt = new DialogueStmt { Speaker = null, Text = text };
            while (Check(TokenType.LBracket))
            {
                Advance();
                stmt.InlineCommands.Add(ParseCallExprFromIdent());
                Expect(TokenType.RBracket, "to close inline command");
            }
            stmt.Tags = ParseLineTags(text);
            return stmt;
        }
        

        // ~ $var = expr   |   ~ $var += expr   etc.
        private Stmt ParseVarAssign()
        {
            string name = Expect(TokenType.DollarIdent, "to start an assignment").Text;

            string op;
            switch (Current.Type)
            {
                case TokenType.Assign: op = "="; break;
                case TokenType.PlusEq: op = "+="; break;
                case TokenType.MinusEq: op = "-="; break;
                case TokenType.StarEq: op = "*="; break;
                case TokenType.SlashEq: op = "/="; break;
                default:
                    throw Error($"Expected an assignment operator after '${name}' at {Current.Line}:{Current.Column}");
            }
            Advance();

            Expr value = ParseExpr();
            return new VarAssignStmt { VarName = name, Op = op, Value = value };
        }

        private Stmt ParseDefault()
        {
            Token keyword = Advance();
            string name = Expect(TokenType.DollarIdent, "after 'default'").Text;
            Expect(TokenType.Assign, $"after '${name}' in 'default'");
            Expr value = ParseExpr();
            return new DefaultStmt { VarName = name, Value = value, Line = keyword.Line, Column = keyword.Column };
        }

        private Stmt ParseBreak()
        {
            Token keyword = Advance();
            if (loopDepth == 0)
                throw new ParseError($"'break' only works inside 'while' or 'choice ... loop' (at {keyword.Line}:{keyword.Column})", keyword.Line, keyword.Column);
            return new BreakStmt { Line = keyword.Line, Column = keyword.Column };
        }

        private Stmt ParseIf()
        {
            Expect(TokenType.KwIf, "to start an if-statement");
            Expr condition = ParseExpr();
            var thenBlock = ParseBlock();

            List<Stmt> elseBlock = null;
            if (Match(TokenType.KwElse))
            {
                // "else if ..." chains: treat as a single nested if inside the else block
                elseBlock = Check(TokenType.KwIf)
                    ? new List<Stmt> { ParseIf() }
                    : ParseBlock();
            }

            return new IfStmt { Condition = condition, ThenBlock = thenBlock, ElseBlock = elseBlock };
        }

        // choice "Title" { => "Option" { ... } => "Option2" { ... } }
        private Stmt ParseChoice()
        {
            Token keyword = Expect(TokenType.KwChoice, "to start a choice block");
            textSpans.Clear();
            Expr title = ParseExpr(); // usually a string literal, but any expr is fine
            LineTags titleTags = ParseLineTags(title);

            bool loop = Check(TokenType.Ident) && Current.Text == "loop" && PeekAt(1).Type == TokenType.LBrace;
            if (loop)
                Advance();
            Expect(TokenType.LBrace, "to start choice options");

            var stmt = new ChoiceStmt { Title = title, TitleTags = titleTags, Loop = loop, Line = keyword.Line, Column = keyword.Column };
            if (loop)
                loopDepth++;
            try
            {
                while (!Check(TokenType.RBrace) && !Check(TokenType.Eof))
                {
                    int optionLine = Current.Line, optionColumn = Current.Column;
                    bool once = Check(TokenType.Ident) && Current.Text == "once"
                        && PeekAt(1).Type != TokenType.LParen && PeekAt(1).Type != TokenType.Dot;
                    if (once)
                        Advance();

                    Expr condition = Check(TokenType.Arrow) ? null : ParseExpr();
                    Expect(TokenType.Arrow, "before a choice option");
                    textSpans.Clear();
                    Expr optionTitle = ParseExpr();
                    LineTags optionTags = ParseLineTags(optionTitle);
                    var block = ParseBlock();
                    stmt.Options.Add(new ChoiceOption
                    {
                        Once = once,
                        OnceKey = once ? OnceKey(optionTitle, optionTags, optionLine, optionColumn) : null,
                        Condition = condition,
                        Title = optionTitle,
                        Tags = optionTags,
                        Block = block
                    });
                }
            }
            finally
            {
                if (loop)
                    loopDepth--;
            }

            if (stmt.Options.Count == 0)
                throw Error($"choice block at {Current.Line}:{Current.Column} has no '=>' options");

            Expect(TokenType.RBrace, "to close choice block");
            return stmt;
        }

        private Stmt ParseRandom()
        {
            Token keyword = Advance();
            RandomMode mode = keyword.Type == TokenType.KwShuffle ? RandomMode.Shuffle
                : keyword.Type == TokenType.KwSequence ? RandomMode.Sequence
                : RandomMode.Random;

            string name = Check(TokenType.Ident) ? Advance().Text : null;
            Expect(TokenType.LBrace, $"to start '{keyword.Text}' options");

            var stmt = new RandomStmt
            {
                Mode = mode,
                Line = keyword.Line,
                Column = keyword.Column,
                Key = StateKey(name != null ? $"{sourceName}_{name}" : $"{sourceName}_{keyword.Line}_{keyword.Column}")
            };

            while (!Check(TokenType.RBrace) && !Check(TokenType.Eof))
            {
                var option = new RandomOption { Line = Current.Line, Column = Current.Column };

                if (Check(TokenType.Number) && PeekAt(1).Type == TokenType.Percent)
                {
                    if (mode != RandomMode.Random)
                        throw Error($"Chances like '{Current.Text}%' only work in 'random', not in '{keyword.Text}' (at {Current.Line}:{Current.Column})");
                    option.Chance = Advance().Number;
                    Advance();
                }

                if (!Check(TokenType.Arrow))
                    option.Condition = ParseExpr();
                Expect(TokenType.Arrow, $"before a '{keyword.Text}' option");
                option.Block = ParseBlock();
                stmt.Options.Add(option);
            }

            if (stmt.Options.Count == 0)
                throw Error($"'{keyword.Text}' block at {Current.Line}:{Current.Column} has no '=>' options");

            Expect(TokenType.RBrace, $"to close '{keyword.Text}' block");
            return stmt;
        }

        private LineTags ParseLineTags(Expr text)
        {
            var tags = new LineTags { Source = sourceName };
            if (text is InterpolatedStringExpr)
                tags.TextSpans.AddRange(textSpans);
            textSpans.Clear();
            while (Check(TokenType.Tag))
            {
                Token tag = Advance();
                if (KnownFlags.Contains(tag.Text))
                {
                    if (!tags.Flags.Contains(tag.Text))
                        tags.Flags.Add(tag.Text);
                    continue;
                }

                if (tags.Id != null)
                    throw Error($"Line has two ids '@{tags.Id}' and '@{tag.Text}' at {tag.Line}:{tag.Column}");
                if (!lineIds.Add(tag.Text))
                    throw Error($"Line id '@{tag.Text}' is used twice in this file (at {tag.Line}:{tag.Column})");
                tags.Id = tag.Text;
            }

            if (pos > 0)
            {
                Token last = tokens[pos - 1];
                tags.EndLine = last.Line;
                tags.EndColumn = last.Column + RawLength(last);
            }

            if (tags.Id != null)
            {
                int index = 0;
                RekeyAlternatives(text, tags.Id, ref index);
            }
            return tags;
        }

        private static int RawLength(Token token) => token.Type switch
        {
            TokenType.Tag => token.Text.Length + 1,
            TokenType.DollarIdent => token.Text.Length + 1,
            TokenType.StringEnd => 1,
            _ => string.IsNullOrEmpty(token.Text) ? 1 : token.Text.Length
        };

        private static void RekeyAlternatives(object node, string id, ref int index)
        {
            switch (node)
            {
                case InterpolatedStringExpr text:
                    foreach (object part in text.Parts)
                        RekeyAlternatives(part, id, ref index);
                    break;
                case AlternativesExpr alternatives:
                    alternatives.Key = StateKey($"alt_{id}_{index++}");
                    foreach (InterpolatedStringExpr option in alternatives.Options)
                        RekeyAlternatives(option, id, ref index);
                    break;
                case MarkExpr mark:
                    RekeyAlternatives(mark.Content, id, ref index);
                    break;
            }
        }

        private string OnceKey(Expr title, LineTags tags, int line, int column)
        {
            if (tags.Id != null)
                return StateKey($"once_{tags.Id}");
            if (title is InterpolatedStringExpr text && text.Parts.TrueForAll(p => p is string))
                return StateKey($"{sourceName}_once_{string.Concat(text.Parts)}");
            return StateKey($"{sourceName}_once_{line}_{column}");
        }

        private static string StateKey(string raw)
        {
            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (char c in raw)
                sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            return sb.ToString();
        }

        // func Name(param1, param2) { ... }
        private Stmt ParseFuncDecl()
        {
            Expect(TokenType.KwFunc, "to start a function declaration");
            Token nameToken = Expect(TokenType.Ident, "as function name");
            string name = nameToken.Text;
            Expect(TokenType.LParen, "after function name");

            var stmt = new FuncDeclStmt { Name = name, Line = nameToken.Line, Column = nameToken.Column };
            if (!Check(TokenType.RParen))
            {
                stmt.Parameters.Add(Expect(TokenType.DollarIdent, "as parameter name").Text);
                while (Match(TokenType.Comma))
                    stmt.Parameters.Add(Expect(TokenType.DollarIdent, "as parameter name").Text);
            }
            Expect(TokenType.RParen, "to close parameter list");

            funcDepth++;
            int outerLoopDepth = loopDepth;
            loopDepth = 0;
            try
            {
                stmt.Body = ParseBlock();
            }
            finally
            {
                funcDepth--;
                loopDepth = outerLoopDepth;
            }
            return stmt;
        }

        private Stmt ParseReturn()
        {
            Token keyword = Expect(TokenType.KwReturn, "to start a return");
            if (funcDepth == 0)
                throw new ParseError($"'return' is only allowed inside a func (at {keyword.Line}:{keyword.Column})", keyword.Line, keyword.Column);

            Expr value = Check(TokenType.RBrace) || Check(TokenType.Eof) ? null : ParseExpr();
            return new ReturnStmt(value);
        }

        // while condition { ... }
        private Stmt ParseWhile()
        {
            Expect(TokenType.KwWhile, "to start a while-loop");
            Expr condition = ParseExpr();
            List<Stmt> body;
            loopDepth++;
            try
            {
                body = ParseBlock();
            }
            finally
            {
                loopDepth--;
            }
            return new WhileStmt { Condition = condition, Body = body };
        }

        // import "path/to/file"
        private Stmt ParseImport()
        {
            Expect(TokenType.KwImport, "to start an import");
            int line = Current.Line, col = Current.Column;
            string path = ParseSimplePathString();

            if (!path.EndsWith(".dlgh", System.StringComparison.OrdinalIgnoreCase))
                throw new ParseError($"Import path '{path}' must end with '.dlgh' (at {line}:{col})", line, col);

            return new ImportStmt(path) { Line = line, Column = col };
        }

        // A plain string literal with no interpolation allowed - used for import paths.
        private string ParseSimplePathString()
        {
            Expect(TokenType.StringStart, "for import path");
            string text = "";
            if (Check(TokenType.StringText))
                text = Advance().Text;
            if (Check(TokenType.InterpStart))
                throw Error($"Import paths cannot contain {{expressions}} ({Current.Line}:{Current.Column})");
            Expect(TokenType.StringEnd, "to close import path");
            return text;
        }

        // ----------------- shared call-expression parsing -----------------

        // Parses "Ident(.Ident)*(args)" starting from the current Ident token.
        // Used both for @Command(...) statements and for function/method calls in expressions.
        private CallExpr ParseCallExprFromIdent()
        {
            Token nameToken = Expect(TokenType.Ident, "as command/function name");
            string name = nameToken.Text;
            while (Match(TokenType.Dot))
                name += "." + Expect(TokenType.Ident, "after '.'").Text;

            Expect(TokenType.LParen, $"after '{name}'");
            var args = new List<Expr>();
            if (!Check(TokenType.RParen))
            {
                args.Add(ParseExpr());
                while (Match(TokenType.Comma))
                    args.Add(ParseExpr());
            }
            Expect(TokenType.RParen, $"to close arguments for '{name}'");
            bool wait = Match(TokenType.Bang); // Command()! means "wait for this to finish"
            return new CallExpr(name, args, wait) { Line = nameToken.Line, Column = nameToken.Column };
        }

        // ----------------- interpolated strings -----------------

        private InterpolatedStringExpr ParseLineText()
        {
            textSpans.Clear();
            var result = ParseInterpolatedString();
            while (Check(TokenType.Plus))
            {
                Advance();
                if (!Check(TokenType.StringStart))
                    throw Error($"Expected a string after '+' at {Current.Line}:{Current.Column}");
                result.Parts.AddRange(ParseInterpolatedString().Parts);
            }
            return result;
        }

        private InterpolatedStringExpr ParseInterpolatedString()
        {
            Token start = Expect(TokenType.StringStart, "to start a string");
            var result = new InterpolatedStringExpr();

            stringDepth++;
            try
            {
                while (!Check(TokenType.StringEnd))
                {
                    if (!TryParseStringPart(result))
                        throw Error($"Unexpected token {Current.Type} inside string at {Current.Line}:{Current.Column}");
                }
            }
            finally
            {
                stringDepth--;
            }

            Token end = Expect(TokenType.StringEnd, "to close string");
            if (stringDepth == 0)
                textSpans.Add(new TextSpan { StartLine = start.Line, StartColumn = start.Column, EndLine = end.Line, EndColumn = end.Column });
            return result;
        }

        private bool TryParseStringPart(InterpolatedStringExpr target)
        {
            if (Check(TokenType.StringText))
            {
                target.Parts.Add(Advance().Text);
                return true;
            }

            if (Check(TokenType.InterpStart))
            {
                Advance();
                Expr content = ParseInterpolationContent();
                if (markDepth > 0 && content is InlineTagExpr tag && Interpreter.IsSegmentTag(tag.Name))
                    throw Error($"{{{tag.Name}}} at {Current.Line}:{Current.Column} can't be inside {{=...}} or {{#...}}");
                target.Parts.Add(content);
                Expect(TokenType.InterpEnd, "to close {expression} in string");
                return true;
            }

            if (Check(TokenType.AltStart))
            {
                string kind = Current.Text;
                target.Parts.Add(kind == "=" || kind == "#" ? ParseMark() : ParseAlternatives());
                return true;
            }

            return false;
        }

        private AlternativesExpr ParseAlternatives()
        {
            Token start = Advance();
            var result = new AlternativesExpr
            {
                Mode = start.Text == "&" ? RandomMode.Shuffle : start.Text == ">" ? RandomMode.Sequence : RandomMode.Random,
                Line = start.Line,
                Column = start.Column
            };

            var current = new InterpolatedStringExpr();
            while (true)
            {
                if (TryParseStringPart(current))
                    continue;

                if (Match(TokenType.AltSep))
                {
                    result.Options.Add(current);
                    current = new InterpolatedStringExpr();
                    continue;
                }

                if (Match(TokenType.AltEnd))
                {
                    result.Options.Add(current);
                    break;
                }

                throw Error($"Unexpected token {Current.Type} inside {{{start.Text}...}} at {Current.Line}:{Current.Column}");
            }

            result.Key = StateKey($"{sourceName}_{result.Mode}_{Fingerprint(result)}");
            return result;
        }

        private MarkExpr ParseMark()
        {
            Token start = Advance();
            if (markDepth > 0)
                throw Error($"{{{start.Text}...}} at {start.Line}:{start.Column} is inside another {{=...}} or {{#...}}");

            var result = new MarkExpr
            {
                Kind = start.Text == "#" ? MarkKind.Word : MarkKind.Plain,
                Content = new InterpolatedStringExpr { Line = start.Line, Column = start.Column },
                Line = start.Line,
                Column = start.Column
            };

            markDepth++;
            try
            {
                while (!Match(TokenType.AltEnd))
                {
                    if (TryParseStringPart(result.Content))
                        continue;

                    if (Check(TokenType.AltSep))
                        throw Error($"'|' inside {{{start.Text}...}} at {Current.Line}:{Current.Column} - write it as \\|");

                    throw Error($"Unexpected token {Current.Type} inside {{{start.Text}...}} at {Current.Line}:{Current.Column}");
                }
            }
            finally
            {
                markDepth--;
            }

            if (result.Kind == MarkKind.Word)
                result.Concept = TakeConcept(result.Content, start);

            if (result.Content.Parts.Count == 0 || result.Content.Parts.All(p => p is string s && s.Trim().Length == 0))
                throw Error($"{{{start.Text}...}} at {start.Line}:{start.Column} has no text");

            return result;
        }

        private ParseError TakeConceptError(Token start) =>
            Error($"{{#...}} at {start.Line}:{start.Column} needs a concept id first, like {{#BOW лук}}");

        private string TakeConcept(InterpolatedStringExpr content, Token start)
        {
            if (content.Parts.Count == 0 || !(content.Parts[0] is string first))
                throw TakeConceptError(start);

            int end = 0;
            while (end < first.Length && (char.IsLetterOrDigit(first[end]) || first[end] == '_'))
                end++;

            if (end == 0 || end >= first.Length || !char.IsWhiteSpace(first[end]))
                throw TakeConceptError(start);

            string concept = first.Substring(0, end);
            string rest = first.Substring(end).TrimStart();
            if (rest.Length > 0) content.Parts[0] = rest;
            else content.Parts.RemoveAt(0);
            return concept;
        }

        private static string Fingerprint(AlternativesExpr alternatives)
        {
            var sb = new System.Text.StringBuilder();
            foreach (InterpolatedStringExpr option in alternatives.Options)
            {
                foreach (object part in option.Parts)
                    sb.Append(part is string s ? s : "{}");
                sb.Append('|');
            }

            uint hash = 2166136261;
            foreach (char c in sb.ToString())
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash.ToString("x8");
        }

        // Decides what a {...} chunk inside a string actually is:
        //   {$var}          -> value expression (VarExpr)
        //   {Foo()} / {a.b()} -> value expression (CallExpr)
        //   {5} / {(1+2)}   -> value expression (falls through to ParseExpr)
        //   {c}             -> bare inline tag, no argument
        //   {wa 0.5}        -> inline tag with one expression argument
        // The distinguishing rule: a lone identifier NOT followed by '(' or '.'
        // is a tag, not a call - that's the one thing our expression grammar
        // can't represent (calls always need parens), so it's parsed separately.
        private Expr ParseInterpolationContent()
        {
            if (Check(TokenType.DollarIdent) || Check(TokenType.LParen))
                return ParseExpr();

            if (Check(TokenType.Ident))
            {
                TokenType next = PeekAt(1).Type;
                if (next == TokenType.LParen || next == TokenType.Dot)
                    return ParseExpr(); // a real call, e.g. {PlayerName()}

                string tagName = Advance().Text;
                Expr arg = Check(TokenType.InterpEnd) ? null : ParseExpr();
                return new InlineTagExpr(tagName, arg);
            }

            return ParseExpr();
        }

        // ----------------- expressions (precedence climbing) -----------------
        // or > and > equality > comparison > additive > multiplicative > unary > primary

        private Expr ParseExpr() => ParseConditional();

        private Expr ParseConditional()
        {
            Expr condition = ParseOr();
            if (!Match(TokenType.Question))
                return condition;

            Expr whenTrue = ParseConditional();
            Expect(TokenType.Colon, "between the branches of '? :'");
            Expr whenFalse = ParseConditional();
            return new ConditionalExpr(condition, whenTrue, whenFalse) { Line = condition.Line, Column = condition.Column };
        }

        private Expr ParseOr()
        {
            Expr left = ParseAnd();
            while (Check(TokenType.OrOr))
            {
                Advance();
                left = new BinaryExpr(left, "||", ParseAnd());
            }
            return left;
        }

        private Expr ParseAnd()
        {
            Expr left = ParseEquality();
            while (Check(TokenType.AndAnd))
            {
                Advance();
                left = new BinaryExpr(left, "&&", ParseEquality());
            }
            return left;
        }

        private Expr ParseEquality()
        {
            Expr left = ParseComparison();
            while (Check(TokenType.EqEq) || Check(TokenType.NotEq))
            {
                string op = Advance().Type == TokenType.EqEq ? "==" : "!=";
                left = new BinaryExpr(left, op, ParseComparison());
            }
            return left;
        }

        private Expr ParseComparison()
        {
            Expr left = ParseAdditive();
            while (Check(TokenType.Less) || Check(TokenType.Greater) || Check(TokenType.LessEq) || Check(TokenType.GreaterEq))
            {
                string op = Advance().Text;
                left = new BinaryExpr(left, op, ParseAdditive());
            }
            return left;
        }

        private Expr ParseAdditive()
        {
            Expr left = ParseMultiplicative();
            while (Check(TokenType.Plus) || Check(TokenType.Minus))
            {
                string op = Advance().Text;
                left = new BinaryExpr(left, op, ParseMultiplicative());
            }
            return left;
        }

        private Expr ParseMultiplicative()
        {
            Expr left = ParseUnary();
            while (Check(TokenType.Star) || Check(TokenType.Slash))
            {
                string op = Advance().Text;
                left = new BinaryExpr(left, op, ParseUnary());
            }
            return left;
        }

        private Expr ParseUnary()
        {
            if (Check(TokenType.Minus) || Check(TokenType.Bang))
            {
                string op = Advance().Text;
                return new UnaryExpr(op, ParseUnary());
            }
            return ParsePrimary();
        }

        private Expr ParsePrimary()
        {
            if (Check(TokenType.Number))
            {
                Token t = Advance();
                return new LiteralExpr(t.Number);
            }

            if (Check(TokenType.KwTrue)) { Advance(); return new LiteralExpr(true); }
            if (Check(TokenType.KwFalse)) { Advance(); return new LiteralExpr(false); }

            if (Check(TokenType.StringStart))
                return ParseInterpolatedString();

            if (Check(TokenType.DollarIdent))
                return new VarExpr(Advance().Text);

            if (Check(TokenType.Ident))
                return ParseCallExprFromIdent(); // bare identifiers are always calls in this grammar

            if (Match(TokenType.LParen))
            {
                Expr inner = ParseExpr();
                Expect(TokenType.RParen, "to close parenthesized expression");
                return inner;
            }

            throw Error(
                $"Unexpected token {Current.Type} ('{Current.Text}') in expression at {Current.Line}:{Current.Column}. " +
                "Did you forget a '$' before a variable name?");
        }
    }
}