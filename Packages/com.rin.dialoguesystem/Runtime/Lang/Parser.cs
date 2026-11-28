using System.Collections.Generic;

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
        private int funcDepth;

        public Parser(List<Token> tokens, bool restrictedTopLevel = false)
        {
            this.tokens = tokens;
            this.restrictedTopLevel = restrictedTopLevel;
        }

        public static List<Stmt> ParseSource(string source)
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Tokenize();
            var parser = new Parser(tokens);
            return parser.ParseProgram();
        }
        
        public static List<Stmt> ParseImportFile(string source)
        {
            var lexer = new Lexer(source);
            var tokens = lexer.Tokenize();
            var parser = new Parser(tokens, restrictedTopLevel: true);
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
                    Current.Type != TokenType.KwImport)
                {
                    throw Error(
                        $"Imported .dlgh files can only contain top-level 'func' declarations " +
                        $"(and 'import's), got {Current.Type} ('{Current.Text}') at {Current.Line}:{Current.Column}. " +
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
                case TokenType.DollarIdent: return ParseVarAssign();
                case TokenType.StringStart: return ParseNarration();
                case TokenType.Ident: return ParseIdentStatement();
                default:
                    throw Error($"Unexpected token {Current.Type} ('{Current.Text}') at {Current.Line}:{Current.Column}");
            }
        }
        private Stmt ParseIdentStatement()
        {
            TokenType next = PeekAt(1).Type;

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
            var text = ParseInterpolatedString();

            var stmt = new DialogueStmt { Speaker = speaker, Text = text };
            while (Check(TokenType.LBracket))
            {
                Advance();
                stmt.InlineCommands.Add(ParseCallExprFromIdent());
                Expect(TokenType.RBracket, "to close inline command");
            }
            return stmt;
        }

        // A bare string with no "Speaker:" prefix - narration.
        private Stmt ParseNarration()
        {
            var text = ParseInterpolatedString();
            var stmt = new DialogueStmt { Speaker = null, Text = text };
            while (Check(TokenType.LBracket))
            {
                Advance();
                stmt.InlineCommands.Add(ParseCallExprFromIdent());
                Expect(TokenType.RBracket, "to close inline command");
            }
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
            Expect(TokenType.KwChoice, "to start a choice block");
            Expr title = ParseExpr(); // usually a string literal, but any expr is fine
            Expect(TokenType.LBrace, "to start choice options");

            var stmt = new ChoiceStmt { Title = title };
            while (Check(TokenType.Arrow))
            {
                Advance();
                Expr optionTitle = ParseExpr();
                var block = ParseBlock();
                stmt.Options.Add(new ChoiceOption { Title = optionTitle, Block = block });
            }

            if (stmt.Options.Count == 0)
                throw Error($"choice block at {Current.Line}:{Current.Column} has no '=>' options");

            Expect(TokenType.RBrace, "to close choice block");
            return stmt;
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
            try
            {
                stmt.Body = ParseBlock();
            }
            finally
            {
                funcDepth--;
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
            var body = ParseBlock();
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

        private InterpolatedStringExpr ParseInterpolatedString()
        {
            Expect(TokenType.StringStart, "to start a string");
            var result = new InterpolatedStringExpr();

            while (!Check(TokenType.StringEnd))
            {
                if (Check(TokenType.StringText))
                {
                    result.Parts.Add(Advance().Text);
                }
                else if (Check(TokenType.InterpStart))
                {
                    Advance();
                    result.Parts.Add(ParseInterpolationContent());
                    Expect(TokenType.InterpEnd, "to close {expression} in string");
                }
                else
                {
                    throw Error($"Unexpected token {Current.Type} inside string at {Current.Line}:{Current.Column}");
                }
            }
            Expect(TokenType.StringEnd, "to close string");
            return result;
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

        private Expr ParseExpr() => ParseOr();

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