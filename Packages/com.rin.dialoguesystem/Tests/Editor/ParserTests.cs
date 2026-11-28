using System.Linq;
using DIALOGUE.Lang;
using NUnit.Framework;

namespace DIALOGUE.Tests
{
    public class ParserTests
    {
        private static TokenType[] Types(string source) => new Lexer(source).Tokenize().Select(t => t.Type).ToArray();

        [Test]
        public void ArrowIsLexedSeparatelyFromComparisons()
        {
            Assert.AreEqual(
                new[] { TokenType.DollarIdent, TokenType.Arrow, TokenType.GreaterEq, TokenType.LessEq, TokenType.EqEq, TokenType.Eof },
                Types("$a => >= <= =="));
        }

        [Test]
        public void ChoiceWithArrowOptionsParses()
        {
            var choice = (ChoiceStmt)Parser.ParseSource("choice \"T\" { => \"A\" { narrator: \"a\" } => \"B\" { } }")[0];
            Assert.AreEqual(2, choice.Options.Count);
        }

        [Test]
        public void OldArrowIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("choice \"T\" { -> \"A\" { } }"));
        }

        [Test]
        public void FuncInsideBlockIsRejected()
        {
            var error = Assert.Throws<ParseError>(() => Parser.ParseSource("if true { func F() { } }"));
            Assert.AreEqual(1, error.Line);
            Assert.AreEqual(11, error.Column);
        }

        [Test]
        public void TopLevelReturnIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("return 5"));
        }

        [Test]
        public void HeaderAllowsOnlyFuncsAndImports()
        {
            Assert.DoesNotThrow(() => Parser.ParseImportFile("func Log($s) { print_1p($s) }"));
            Assert.Throws<ParseError>(() => Parser.ParseImportFile("narrator: \"x\""));
        }

        [Test]
        public void LexErrorCarriesPosition()
        {
            var error = Assert.Throws<LexError>(() => new Lexer("narrator: \"open").Tokenize());
            Assert.AreEqual(1, error.Line);
        }

        [Test]
        public void CallsCarryPositions()
        {
            var stmt = (ExpressionStmt)Parser.ParseSource("\n  Foo(1), Bar.Baz()!")[0];
            var foo = (CallExpr)stmt.Expressions[0];
            var bar = (CallExpr)stmt.Expressions[1];
            Assert.AreEqual((2, 3), (foo.Line, foo.Column));
            Assert.AreEqual("Bar.Baz", bar.Name);
            Assert.IsTrue(bar.Wait);
        }
    }
}
