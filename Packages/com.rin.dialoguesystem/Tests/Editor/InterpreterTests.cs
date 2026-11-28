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

        [SetUp]
        public void SetUp()
        {
            VariableStore.RemoveAllVariables();
            lines = new List<string>();
            picks = new Queue<int>();
        }

        [TearDown]
        public void TearDown() => VariableStore.RemoveAllVariables();

        private string Run(string source, params int[] choices)
        {
            picks = new Queue<int>(choices);
            var interpreter = new Interpreter();
            interpreter.OnDialogue = d => Say(interpreter, d);
            interpreter.OnChoice = c => Choose(interpreter, c);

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
