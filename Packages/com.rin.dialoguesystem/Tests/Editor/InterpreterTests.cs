using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DIALOGUE.Lang;
using NUnit.Framework;

namespace DIALOGUE.Tests
{
    public class InterpreterTests
    {
        private List<string> lines;
        private Queue<int> picks;
        private Queue<double> rolls;
        private Action<Interpreter> configure;

        [SetUp]
        public void SetUp()
        {
            VariableStore.RemoveAllVariables();
            lines = new List<string>();
            picks = new Queue<int>();
            rolls = new Queue<double>();
            configure = null;
        }

        [TearDown]
        public void TearDown() => VariableStore.RemoveAllVariables();

        private string Run(string source, params int[] choices)
        {
            picks = new Queue<int>(choices);
            var interpreter = new Interpreter();
            interpreter.OnDialogue = d => Say(interpreter, d);
            interpreter.OnChoice = c => Choose(interpreter, c);
            interpreter.NextRandom = () => rolls.Dequeue();
            configure?.Invoke(interpreter);

            List<Stmt> program = Parser.ParseSource(source);
            interpreter.RegisterFunctions(program);
            Drain(interpreter.Execute(program));
            return string.Join(" | ", lines);
        }

        private IEnumerator Say(Interpreter interpreter, DialogueStmt stmt)
        {
            lines.Add(string.Concat(interpreter.SplitIntoSegments(stmt.Text).Select(s => s.Text)));
            yield return null;
        }

        private IEnumerator Choose(Interpreter interpreter, ChoiceStmt stmt)
        {
            yield return null;
            yield return interpreter.Execute(stmt.Options[picks.Dequeue()].Block);
        }

        private static void Drain(IEnumerator root)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(root);
            int guard = 0;
            while (stack.Count > 0)
            {
                if (++guard > 1_000_000)
                    throw new TimeoutException("Script didn't finish.");

                IEnumerator top = stack.Peek();
                if (!top.MoveNext())
                {
                    stack.Pop();
                    continue;
                }

                if (top.Current is IEnumerator nested)
                    stack.Push(nested);
            }
        }

        [Test]
        public void ReturnValueIsAssigned()
        {
            Assert.AreEqual("5", Run("func Add($a, $b) { return $a + $b }\n$x = Add(2, 3)\nnarrator: \"{$x}\""));
        }

        [Test]
        public void FuncCanBeUsedInsideDialogueText()
        {
            Assert.AreEqual("Sum 3", Run("func Add($a, $b) { return $a + $b }\nnarrator: \"Sum {Add(1, 2)}\""));
        }

        [Test]
        public void ReturnFromChoiceStopsTheFunc()
        {
            Assert.AreEqual("false", Run(
                "func Ask() { choice \"?\" { => \"Yes\" { return true } => \"No\" { return false } }\nnarrator: \"unreachable\" }\n$r = Ask()\nnarrator: \"{$r}\"", 1));
        }

        [Test]
        public void ReturnFromWhileLoop()
        {
            Assert.AreEqual("4", Run("func Over($n) { $i = 0\nwhile true { $i += 1\nif $i > $n { return $i } } }\nnarrator: \"{Over(3)}\""));
        }

        [Test]
        public void RecursionWorks()
        {
            Assert.AreEqual("120", Run("func F($n) { if $n <= 1 { return 1 }\nreturn $n * F($n - 1) }\nnarrator: \"{F(5)}\""));
        }

        [Test]
        public void ReturnIsDynamicallyTyped()
        {
            Assert.AreEqual("str true 3.5", Run(
                "func T($k) { if $k == 1 { return \"str\" } else if $k == 2 { return true }\nreturn 3.5 }\nnarrator: \"{T(1)} {T(2)} {T(3)}\""));
        }

        [Test]
        public void AsyncFuncInCondition()
        {
            Assert.AreEqual("yes", Run(
                "func Ask() { choice \"?\" { => \"Y\" { return true } => \"N\" { return false } } }\nif Ask() { narrator: \"yes\" } else { narrator: \"no\" }", 0));
        }

        [Test]
        public void AndShortCircuits()
        {
            Assert.AreEqual("ok", Run("func Side() { narrator: \"SIDE\"\nreturn true }\nif false && Side() { narrator: \"x\" }\nnarrator: \"ok\""));
        }

        [Test]
        public void WaitingFuncInsideTextThrows()
        {
            Assert.Throws<InvalidOperationException>(() => Run("func Talk() { narrator: \"a\"\nreturn 1 }\nnarrator: \"{Talk()}\""));
        }

        [Test]
        public void StringCompoundAssignmentConcatenates()
        {
            Assert.AreEqual("ab", Run("$s = \"a\"\n$s += \"b\"\nnarrator: \"{$s}\""));
        }

        [Test]
        public void GameIntVariableWorksInScripts()
        {
            VariableStore.CreateVariable("lvl", 1);
            Run("$lvl = $lvl + 1");
            VariableStore.TryGetValue("lvl", out object value);
            Assert.AreEqual(2, value);
        }

        private string Roll(string source, params double[] values)
        {
            lines.Clear();
            rolls = new Queue<double>(values);
            return Run(source);
        }

        [Test]
        public void ChoiceConditionHidesOption()
        {
            Assert.AreEqual("b", Run("$k = false\nchoice \"\" { $k => \"A\" { narrator: \"a\" } => \"B\" { narrator: \"b\" } }", 0));
        }

        [Test]
        public void ChoiceConditionCanCallFunc()
        {
            Assert.AreEqual("a", Run("func Has() { return true }\nchoice \"\" { Has() => \"A\" { narrator: \"a\" } => \"B\" { narrator: \"b\" } }", 0));
        }

        [Test]
        public void ChoiceWithEveryOptionHiddenIsSkipped()
        {
            Assert.AreEqual("after", Run("choice \"\" { false => \"A\" { narrator: \"a\" } }\nnarrator: \"after\""));
        }

        [Test]
        public void RandomFollowsChances()
        {
            const string source = "random { 60% => { narrator: \"a\" } 40% => { narrator: \"b\" } }";
            Assert.AreEqual("a", Roll(source, 0.59));
            Assert.AreEqual("b", Roll(source, 0.61));
            Assert.AreEqual("b", Roll(source, 0.999999));
        }

        [Test]
        public void RandomRemainderIsSilence()
        {
            const string source = "random { 30% => { narrator: \"a\" } }\nnarrator: \"end\"";
            Assert.AreEqual("a | end", Roll(source, 0.1));
            Assert.AreEqual("end", Roll(source, 0.5));
        }

        [Test]
        public void UnmarkedOptionsShareTheRemainder()
        {
            const string source = "random { 60% => { narrator: \"a\" } => { narrator: \"b\" } => { narrator: \"c\" } }";
            Assert.AreEqual("b", Roll(source, 0.7));
            Assert.AreEqual("c", Roll(source, 0.85));
        }

        [Test]
        public void FalseConditionGivesItsChanceToOthers()
        {
            const string source = "random { 30% false => { narrator: \"a\" } 20% => { narrator: \"b\" } 50% => { narrator: \"c\" } }";
            Assert.AreEqual("b", Roll(source, 0.34));
            Assert.AreEqual("c", Roll(source, 0.36));
        }

        [Test]
        public void OverfullChancesAreScaledDown()
        {
            const string source = "random { 60% => { narrator: \"a\" } 60% => { narrator: \"b\" } 30% => { narrator: \"c\" } 100% => { narrator: \"d\" } }";
            Assert.AreEqual("a", Roll(source, 0.23));
            Assert.AreEqual("b", Roll(source, 0.25));
            Assert.AreEqual("c", Roll(source, 0.5));
            Assert.AreEqual("d", Roll(source, 0.61));
        }

        [Test]
        public void SequenceStopsOnTheLastOption()
        {
            const string source = "sequence { => { narrator: \"a\" } => { narrator: \"b\" } => { narrator: \"c\" } }";
            Assert.AreEqual("a", Roll(source));
            Assert.AreEqual("b", Roll(source));
            Assert.AreEqual("c", Roll(source));
            Assert.AreEqual("c", Roll(source));
        }

        [Test]
        public void SequenceSkipsOptionsWithFalseCondition()
        {
            const string source = "sequence { => { narrator: \"a\" } $met => { narrator: \"b\" } => { narrator: \"c\" } }";
            VariableStore.CreateVariable("met", false);
            Assert.AreEqual("a", Roll(source));
            Assert.AreEqual("c", Roll(source));
            Assert.AreEqual("c", Roll(source));
        }

        [Test]
        public void ShuffleUsesEveryOptionBeforeRepeating()
        {
            const string source = "shuffle { => { narrator: \"a\" } => { narrator: \"b\" } => { narrator: \"c\" } }";
            var firstRound = new[] { Roll(source, 0), Roll(source, 0), Roll(source, 0) };
            CollectionAssert.AreEquivalent(new[] { "a", "b", "c" }, firstRound);
            Assert.AreNotEqual(firstRound[2], Roll(source, 0));
        }

        [Test]
        public void NamedBlockKeepsProgressWhenMoved()
        {
            Assert.AreEqual("a", Roll("sequence intro { => { narrator: \"a\" } => { narrator: \"b\" } }"));
            Assert.AreEqual("b", Roll("\n\n  sequence intro { => { narrator: \"a\" } => { narrator: \"b\" } }"));
        }

        [Test]
        public void DefaultCreatesMissingVariableBeforeTheScriptRuns()
        {
            Assert.AreEqual("false", Run("narrator: \"{$met}\"\ndefault $met = false"));
        }

        [Test]
        public void DefaultDoesNotOverwriteExistingValue()
        {
            VariableStore.CreateVariable("met", true);
            Assert.AreEqual("true", Run("default $met = false\nnarrator: \"{$met}\""));
        }

        [Test]
        public void DefaultInsideBlockWorks()
        {
            Assert.AreEqual("3", Run("if true { default $n = 3 }\nnarrator: \"{$n}\""));
        }

        [Test]
        public void BreakLeavesWhile()
        {
            Assert.AreEqual("3", Run("$i = 0\nwhile true { $i += 1\nif $i == 3 { break } }\nnarrator: \"{$i}\""));
        }

        [Test]
        public void LoopChoiceRepeatsAndOnceOptionsDisappear()
        {
            const string source = "choice \"\" loop { once => \"A\" { narrator: \"a\" } once => \"B\" { narrator: \"b\" } => \"Bye\" { narrator: \"bye\"\nbreak } }\nnarrator: \"end\"";
            Assert.AreEqual("a | b | bye | end", Run(source, 0, 0, 0));
        }

        [Test]
        public void LoopChoiceEndsWhenEveryOptionIsUsed()
        {
            Assert.AreEqual("b | a | end", Run("choice \"\" loop { once => \"A\" { narrator: \"a\" } once => \"B\" { narrator: \"b\" } }\nnarrator: \"end\"", 1, 0));
        }

        [Test]
        public void OnceIsRememberedBetweenConversations()
        {
            const string source = "choice \"\" { once => \"A\" { narrator: \"a\" } => \"B\" { narrator: \"b\" } }";
            Assert.AreEqual("a", Run(source, 0));
            lines.Clear();
            Assert.AreEqual("b", Run(source, 0));
        }

        [Test]
        public void BreakInsideNestedChoiceLeavesTheLoop()
        {
            const string source = "choice \"\" loop { => \"Ask\" { choice \"\" { => \"Stop\" { break } } } }\nnarrator: \"end\"";
            Assert.AreEqual("end", Run(source, 0, 0));
        }

        [Test]
        public void ConditionalPicksBranch()
        {
            Assert.AreEqual("Опять ты", Run("$met = true\nnarrator: \"{$met ? \"Опять ты\" : \"Ты кто\"}\""));
            lines.Clear();
            Assert.AreEqual("b", Run("$s = 1 > 2 ? \"a\" : \"b\"\nnarrator: \"{$s}\""));
        }

        [Test]
        public void ConditionalEvaluatesOnlyTheChosenBranch()
        {
            Assert.AreEqual("a", Run("narrator: \"{true ? \"a\" : $missing}\""));
        }

        [Test]
        public void InlineSequenceAdvancesAndStops()
        {
            const string source = "narrator: \"{>a|b|c}!\"";
            Assert.AreEqual("a!", Roll(source));
            Assert.AreEqual("b!", Roll(source));
            Assert.AreEqual("c!", Roll(source));
            Assert.AreEqual("c!", Roll(source));
        }

        [Test]
        public void InlineRandomUsesTheRoll()
        {
            const string source = "narrator: \"{~Ну|Чего|}?\"";
            Assert.AreEqual("Ну?", Roll(source, 0.1));
            Assert.AreEqual("Чего?", Roll(source, 0.5));
            Assert.AreEqual("?", Roll(source, 0.9));
        }

        [Test]
        public void InlineShuffleUsesEveryOption()
        {
            const string source = "narrator: \"{&a|b}\"";
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, new[] { Roll(source, 0), Roll(source, 0) });
        }

        [Test]
        public void InlineAlternativesKeepVariablesAndTags()
        {
            Assert.AreEqual("Привет, Рина", Roll("$n = \"Рина\"\nnarrator: \"{~Привет, {$n}}\"", 0));
            Assert.AreEqual("xy", Roll("narrator: \"{>x{c}y}\""));
        }

        [Test]
        public void GameValueFunctionOverridesScriptFallback()
        {
            const string source = "func Greet() { return \"script\" }\nnarrator: \"{Greet()}\"";
            Assert.AreEqual("script", Run(source));
            lines.Clear();
            configure = interpreter => interpreter.RegisterValueFunction("Greet", _ => "game");
            Assert.AreEqual("game", Run(source));
        }

        [Test]
        public void MarksBecomeMarkupTags()
        {
            Assert.AreEqual("Иди <plain>к реактору</plain>, <word=BOW>лук 2</word>",
                Run("$n = 2\nnarrator:\"Иди {=к реактору}, {#BOW лук {$n}}\""));
            Assert.AreEqual("Иди к реактору", DialogueMarkup.Strip("Иди <plain>к реактору</plain>"));
        }

        [Test]
        public void RerunningTheSameScriptAfterResetDoesNotDuplicateFuncs()
        {
            var interpreter = new Interpreter();
            List<Stmt> program = Parser.ParseSource("func F() { return 1 }");
            interpreter.RegisterFunctions(program);
            interpreter.Reset();
            Assert.DoesNotThrow(() => interpreter.RegisterFunctions(program));
        }
    }
}
