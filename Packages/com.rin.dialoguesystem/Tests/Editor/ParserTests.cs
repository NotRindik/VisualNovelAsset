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
        public void DialogueTextConcatenatesAcrossLines()
        {
            var line = (DialogueStmt)Parser.ParseSource("Beth: \"Я была \"\n    + \"{$state}\"\n    + \" живой\" [wait(1)]")[0];
            Assert.AreEqual("Beth", line.Speaker);
            Assert.AreEqual(3, line.Text.Parts.Count);
            Assert.AreEqual("Я была ", line.Text.Parts[0]);
            Assert.IsInstanceOf<VarExpr>(line.Text.Parts[1]);
            Assert.AreEqual(" живой", line.Text.Parts[2]);
            Assert.AreEqual(1, line.InlineCommands.Count);
        }

        [Test]
        public void NarrationConcatenates()
        {
            var line = (DialogueStmt)Parser.ParseSource("\"a\" + \"b\"")[0];
            Assert.IsNull(line.Speaker);
            Assert.AreEqual(new object[] { "a", "b" }, line.Text.Parts.ToArray());
        }

        [Test]
        public void PlusWithoutStringInLineIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("Beth: \"a\" + $x"));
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
        public void ChoiceOptionConditionParses()
        {
            var choice = (ChoiceStmt)Parser.ParseSource("choice \"\" { HasItem(\"key\") => \"Give\" { } $gold >= 10 => \"Buy\" { } => \"Leave\" { } }")[0];
            Assert.AreEqual(3, choice.Options.Count);
            Assert.IsInstanceOf<CallExpr>(choice.Options[0].Condition);
            Assert.IsInstanceOf<BinaryExpr>(choice.Options[1].Condition);
            Assert.IsNull(choice.Options[2].Condition);
        }

        [Test]
        public void RandomOptionsParseChanceAndCondition()
        {
            var block = (RandomStmt)Parser.ParseSource("random { 30% $night => { } 20% => { } $day => { } => { } }")[0];
            Assert.AreEqual(RandomMode.Random, block.Mode);
            Assert.AreEqual(30, block.Options[0].Chance);
            Assert.IsInstanceOf<VarExpr>(block.Options[0].Condition);
            Assert.AreEqual(20, block.Options[1].Chance);
            Assert.IsNull(block.Options[1].Condition);
            Assert.IsNull(block.Options[2].Chance);
            Assert.IsNull(block.Options[3].Chance);
        }

        [Test]
        public void ChanceOutsideRandomIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("shuffle { 50% => { } }"));
            Assert.Throws<ParseError>(() => Parser.ParseSource("sequence { 50% => { } }"));
            Assert.Throws<ParseError>(() => Parser.ParseSource("choice \"\" { 50% => \"A\" { } }"));
        }

        [Test]
        public void RandomKeyUsesSourceAndNameOrPosition()
        {
            var named = (RandomStmt)Parser.ParseSource("sequence intro { => { } }", "Scrapper.Talk")[0];
            var unnamed = (RandomStmt)Parser.ParseSource("\n  random { => { } }", "Scrapper")[0];
            Assert.AreEqual("Scrapper_Talk_intro", named.Key);
            Assert.AreEqual("Scrapper_2_3", unnamed.Key);
        }

        [Test]
        public void DefaultParsesAndIsAllowedInHeaders()
        {
            var stmt = (DefaultStmt)Parser.ParseSource("default $met = false")[0];
            Assert.AreEqual("met", stmt.VarName);
            Assert.DoesNotThrow(() => Parser.ParseImportFile("default $gold = 0\nfunc F() { }"));
        }

        [Test]
        public void DefaultLoopOnceAndBreakStayUsableAsNames()
        {
            Assert.DoesNotThrow(() => Parser.ParseSource("loop: \"a\"\nonce(1)\ndefault()\nbreak: \"b\""));
        }

        [Test]
        public void BreakOutsideLoopIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("break"));
            Assert.Throws<ParseError>(() => Parser.ParseSource("choice \"\" { => \"A\" { break } }"));
            Assert.Throws<ParseError>(() => Parser.ParseSource("while true { func F() { break } }"));
        }

        [Test]
        public void LoopChoiceWithOnceOptionsParses()
        {
            var choice = (ChoiceStmt)Parser.ParseSource("choice \"\" loop { once => \"Про отца\" { } once $a => \"B\" { } => \"Уйти\" { break } }", "Scrapper")[0];
            Assert.IsTrue(choice.Loop);
            Assert.IsTrue(choice.Options[0].Once);
            Assert.AreEqual("Scrapper_once_Про_отца", choice.Options[0].OnceKey);
            Assert.IsInstanceOf<VarExpr>(choice.Options[1].Condition);
            Assert.IsFalse(choice.Options[2].Once);
        }

        [Test]
        public void ConditionalParses()
        {
            var stmt = (VarAssignStmt)Parser.ParseSource("$x = $a > 1 ? \"big\" : $b ? \"b\" : \"none\"")[0];
            var conditional = (ConditionalExpr)stmt.Value;
            Assert.IsInstanceOf<BinaryExpr>(conditional.Condition);
            Assert.IsInstanceOf<ConditionalExpr>(conditional.WhenFalse);
        }

        [Test]
        public void AlternativesParse()
        {
            var line = (DialogueStmt)Parser.ParseSource("narrator: \"Эй, {~Ну|Чего {$n}|}?\"")[0];
            var alternatives = (AlternativesExpr)line.Text.Parts[1];
            Assert.AreEqual(RandomMode.Random, alternatives.Mode);
            Assert.AreEqual(3, alternatives.Options.Count);
            Assert.IsInstanceOf<VarExpr>(alternatives.Options[1].Parts[1]);
            Assert.AreEqual(0, alternatives.Options[2].Parts.Count);
            Assert.AreEqual("?", line.Text.Parts[2]);
        }

        [Test]
        public void PipeOutsideAlternativesIsPlainText()
        {
            var line = (DialogueStmt)Parser.ParseSource("narrator: \"a | b \\| c\"")[0];
            Assert.AreEqual("a | b | c", line.Text.Parts[0]);
        }

        [Test]
        public void UnclosedAlternativesAreRejected()
        {
            Assert.Throws<LexError>(() => Parser.ParseSource("narrator: \"{~a|b\""));
        }

        [Test]
        public void LineTagsGiveIdAndFlags()
        {
            var line = (DialogueStmt)Parser.ParseSource("Scrapper: \"Беги!\" [wait(1)] @plain @k3f9x")[0];
            Assert.AreEqual("k3f9x", line.Tags.Id);
            Assert.IsTrue(line.Tags.Has("plain"));
            Assert.AreEqual(1, line.InlineCommands.Count);
        }

        [Test]
        public void LineWithoutTagsHasNoId()
        {
            var line = (DialogueStmt)Parser.ParseSource("\"просто текст\"")[0];
            Assert.IsNull(line.Tags.Id);
            Assert.AreEqual(0, line.Tags.Flags.Count);
        }

        [Test]
        public void TwoIdsOnOneLineAreRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("narrator: \"a\" @aa1 @bb2"));
        }

        [Test]
        public void DuplicateIdInFileIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseSource("narrator: \"a\" @aa1\nnarrator: \"b\" @aa1"));
        }

        [Test]
        public void TaggedLineIsFollowedByNextStatement()
        {
            var stmts = Parser.ParseSource("narrator: \"a\" @aa1\nplain: \"b\"");
            Assert.AreEqual(2, stmts.Count);
            Assert.AreEqual("plain", ((DialogueStmt)stmts[1]).Speaker);
        }

        [Test]
        public void ChoiceTagsAreParsed()
        {
            var choice = (ChoiceStmt)Parser.ParseSource("choice \"Идёшь?\" @t1 loop { once => \"Да\" @o1 { } => \"Нет\" { break } }")[0];
            Assert.IsTrue(choice.Loop);
            Assert.AreEqual("t1", choice.TitleTags.Id);
            Assert.AreEqual("o1", choice.Options[0].Tags.Id);
            Assert.AreEqual("once_o1", choice.Options[0].OnceKey);
            Assert.IsNull(choice.Options[1].Tags.Id);
        }

        [Test]
        public void AlternativesInTaggedLineAreKeyedById()
        {
            var line = (DialogueStmt)Parser.ParseSource("narrator: \"{&a|b} и {>c|d}\" @ln1", "file")[0];
            Assert.AreEqual("alt_ln1_0", ((AlternativesExpr)line.Text.Parts[0]).Key);
            Assert.AreEqual("alt_ln1_1", ((AlternativesExpr)line.Text.Parts[2]).Key);
        }

        [Test]
        public void TranslatedTextParsesWithInterpolationAndAlternatives()
        {
            var text = Parser.ParseText("{~Well|So}, you have {$gold} \\\"coins\\\"", "ln1");
            Assert.AreEqual("alt_ln1_0", ((AlternativesExpr)text.Parts[0]).Key);
            Assert.IsInstanceOf<VarExpr>(text.Parts[2]);
            Assert.AreEqual(" \"coins\"", text.Parts[3]);
        }

        [Test]
        public void TranslatedTextWithBareQuoteIsRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseText("say \"hi\""));
        }

        [Test]
        public void PlainAndWordMarksParse()
        {
            var line = (DialogueStmt)Parser.ParseSource("Beth: \"Иди {=к реактору}, возьми {#BOW лук {$n}}\"")[0];
            var plain = (MarkExpr)line.Text.Parts[1];
            Assert.AreEqual(MarkKind.Plain, plain.Kind);
            Assert.AreEqual("к реактору", plain.Content.Parts[0]);
            var word = (MarkExpr)line.Text.Parts[3];
            Assert.AreEqual(MarkKind.Word, word.Kind);
            Assert.AreEqual("BOW", word.Concept);
            Assert.AreEqual("лук ", word.Content.Parts[0]);
            Assert.IsInstanceOf<VarExpr>(word.Content.Parts[1]);
        }

        [Test]
        public void BadMarksAreRejected()
        {
            Assert.Throws<ParseError>(() => Parser.ParseText("{#лук}"));
            Assert.Throws<ParseError>(() => Parser.ParseText("{#BOW }"));
            Assert.Throws<ParseError>(() => Parser.ParseText("{=}"));
            Assert.Throws<ParseError>(() => Parser.ParseText("{=a|b}"));
            Assert.Throws<ParseError>(() => Parser.ParseText("{=a {#B b}}"));
            Assert.Throws<ParseError>(() => Parser.ParseText("{=a {c} b}"));
            Assert.DoesNotThrow(() => Parser.ParseText("{=a \\| {~b|c}}"));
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
