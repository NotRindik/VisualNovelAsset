using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using COMMANDS;

namespace DIALOGUE.Lang
{
    /// <summary>
    /// Walks the AST produced by Parser.ParseSource(...) and drives the existing
    /// runtime layer (CommandManager, VariableStore, etc). This replaces
    /// LogicalLineManager - there's no more "which line type is this?" reflection
    /// scan, the answer is just the C# type of the Stmt node.
    /// </summary>
    public class Interpreter
    {
        private bool userPromt;

        // Hooks the Unity-facing owner (ConversationManager) plugs in, since
        // dialogue rendering and choice UI need real TextArchitect/ChoicePanel
        // objects that this class deliberately doesn't know about.
        public Func<DialogueStmt, IEnumerator> OnDialogue;
        public Func<ChoiceStmt, IEnumerator> OnChoice;

        // Registered `func Name(...) { ... }` declarations, populated by RegisterFunctions()
        // before the program runs. Checked BEFORE falling through to CommandManager, so a
        // user-defined func always wins over a same-named engine command.
        private readonly Dictionary<string, FuncDeclStmt> functions = new Dictionary<string, FuncDeclStmt>();

        // One frame per active function call, holding just that call's parameters.
        // Deliberately NOT a chain of enclosing scopes (no closures) - a function only ever
        // sees its own parameters plus the global VariableStore, nothing from its caller's
        // locals. That's enough for the "repeated choice block" use case this was built for.
        private readonly Stack<Dictionary<string, object>> callStack = new Stack<Dictionary<string, object>>();
        
        public Func<string, string> ImportResolver;

        private readonly HashSet<string> importedPaths = new HashSet<string>();

        // Scans the top-level of a parsed program and registers every `func`. Call this once
        // before running the program (ConversationManager does this in StartConversation).
        // NOTE: only looks at the top level right now - a `func` nested inside an `if`/`choice`
        // block won't be found. Worth adding a parser-level check for that later (same idea as
        // restricting .dlgh files to func/import only) so it's a clear error instead of a
        // silently-unreachable declaration.

        public void RegisterFunctions(List<Stmt> program)
        {
            RegisterFunctionsRecursive(program, "<main>");
        }

        private void RegisterFunctionsRecursive(List<Stmt> program, string sourceLabel)
        {
            foreach (Stmt stmt in program)
            {
                switch (stmt)
                {
                    case FuncDeclStmt f:
                        if (functions.ContainsKey(f.Name))
                            throw new InvalidOperationException(
                                $"Duplicate function '{f.Name}' (from '{sourceLabel}') - already registered.");
                        functions[f.Name] = f;
                        break;

                    case ImportStmt imp:
                        ProcessImport(imp.Path);
                        break;
                }
            }
        }
        
        private void ProcessImport(string path)
        {
            if (importedPaths.Contains(path)) return; // уже импортировали - в т.ч. защита от циклов
            importedPaths.Add(path);

            if (ImportResolver == null)
                throw new InvalidOperationException(
                    $"Can't import '{path}' - Interpreter.ImportResolver isn't wired up.");

            string source = ImportResolver(path);
            List<Stmt> importedProgram = Parser.ParseImportFile(source);
            RegisterFunctionsRecursive(importedProgram, path);
        }
        
        // Synchronous, value-returning functions usable INSIDE expressions:
        // ~ $x = Roll(2, 6)   or   "You have {Gold()} gold"
        // Deliberately separate from CommandManager: everything CommandManager knows
        // about (Action / Func<IEnumerator> / ...) is fire-and-forget or coroutine-based
        // and has no return channel, so it can only ever be a statement, never a value.
        private readonly Dictionary<string, Func<object[], object>> valueFunctions
            = new Dictionary<string, Func<object[], object>>();

        public void RegisterValueFunction(string name, Func<object[], object> fn) => valueFunctions[name] = fn;
        public void NotifyUserPromt() => userPromt = true;

        // ----------------- statements -----------------

        public IEnumerator Execute(List<Stmt> block)
        {
            foreach (Stmt stmt in block)
                yield return Execute(stmt);
        }

        public IEnumerator Execute(Stmt stmt)
        {
            switch (stmt)
            {
                case CommandStmt s: yield return Execute(s); break;
                case VarAssignStmt s: Execute(s); break; // synchronous, no waiting involved
                case ExpressionStmt s: yield return Execute(s); break;
                case IfStmt s: yield return Execute(s); break;
                case ChoiceStmt s: yield return Execute(s); break;
                case DialogueStmt s: yield return Execute(s); break;
                case WhileStmt s: yield return Execute(s); break;
                
                case FuncDeclStmt _: break; // already picked up by RegisterFunctions() before the program ran

                case ImportStmt _: break; // already picked up by RegisterFunctions() before the program ran

                default:
                    throw new NotImplementedException($"No Execute() handler for {stmt.GetType().Name}");
            }
        }

        public IEnumerator Execute(ExpressionStmt stmt)
        {
            foreach (var expression in stmt.Expressions)
            {
                if (expression is CallExpr call)
                {
                    yield return RunCall(call);
                }
            }
        }

        // @Command(args) or [Command(args)] - always goes through CommandManager,
        // never through Evaluate(), because commands don't produce values.
        private IEnumerator Execute(CommandStmt stmt) => RunCall(stmt.Call);

        // Public because DialogueStmt's inline [Cmd()] tail is executed by the
        // ConversationManager-side OnDialogue hook, not by this class directly.
        public IEnumerator RunCall(CallExpr call)
        {
            // User-defined functions always win over an engine command with the same name.
            if (functions.TryGetValue(call.Name, out FuncDeclStmt func))
            {
                yield return CallFunction(func, call.Args);
                yield break;
            }

            string[] args = call.Args.Select(a => Stringify(Evaluate(a))).ToArray();

            CoroutineWrapper cw = CommandManager.instance.Execute(call.Name, args);

            if (cw == null)
            {
                Debug.LogError($"Command '{call.Name}' was not found (or failed to start).");
                yield break;
            }

            if (!call.Wait)
                yield break; // fire-and-forget, matches CommandManager's own default

            // Same wait/interrupt pattern as ConversationManager.Line_RunCommands:
            // a player click can cut the command short via StopCurrentProcess.
            while (!cw.isDone)
            {
                if (userPromt)
                {
                    CommandManager.instance.StopCurrentProcess();
                    userPromt = false;
                }
                yield return null;
            }
        }

        private IEnumerator CallFunction(FuncDeclStmt func, List<Expr> argExprs)
        {
            if (argExprs.Count != func.Parameters.Count)
                throw new InvalidOperationException(
                    $"'{func.Name}' expects {func.Parameters.Count} argument(s), got {argExprs.Count}.");

            // Evaluate every argument in the CALLER's scope, before the new frame goes on
            // the stack - otherwise an arg expression referencing a same-named local of the
            // function being called would see the wrong value.
            var boundArgs = new Dictionary<string, object>();
            for (int i = 0; i < func.Parameters.Count; i++)
                boundArgs[func.Parameters[i]] = Evaluate(argExprs[i]);

            callStack.Push(boundArgs);
            try
            {
                yield return Execute(func.Body);
            }
            finally
            {
                // Guaranteed to run even if the body throws, so a mid-function error can't
                // leave a stale frame on the stack for the next unrelated call to trip over.
                callStack.Pop();
            }
        }

        // ~ $var = expr / += / -= / *= / /=
        private void Execute(VarAssignStmt stmt)
        {
            object newValue = Evaluate(stmt.Value);

            // A local (function parameter) with this name shadows the global variable
            // of the same name - writes go to the local frame, never to VariableStore.
            if (callStack.Count > 0 && callStack.Peek().ContainsKey(stmt.VarName))
            {
                Dictionary<string, object> frame = callStack.Peek();
                if (stmt.Op == "=")
                {
                    frame[stmt.VarName] = newValue;
                    return;
                }
                double la = ToNumber(frame[stmt.VarName]);
                double lb = ToNumber(newValue);
                frame[stmt.VarName] = stmt.Op switch
                {
                    "+=" => la + lb,
                    "-=" => la - lb,
                    "*=" => la * lb,
                    "/=" => la / lb,
                    _ => throw new NotImplementedException($"Unknown assignment operator '{stmt.Op}'")
                };
                return;
            }

            if (stmt.Op == "=")
            {
                // TrySetValue only succeeds if the variable already exists (see VariableStore.cs);
                // first assignment for a new name has to go through CreateVariable instead.
                if (!VariableStore.TrySetValue(stmt.VarName, newValue))
                    VariableStore.CreateVariable(stmt.VarName, newValue);
                return;
            }

            if (!VariableStore.TryGetValue(stmt.VarName, out object current))
                throw new InvalidOperationException(
                    $"Can't use '{stmt.Op}' on '${stmt.VarName}' - it doesn't exist yet (assign it with '=' first).");

            double a = ToNumber(current);
            double b = ToNumber(newValue);
            double result = stmt.Op switch
            {
                "+=" => a + b,
                "-=" => a - b,
                "*=" => a * b,
                "/=" => a / b,
                _ => throw new NotImplementedException($"Unknown assignment operator '{stmt.Op}'")
            };
            VariableStore.TrySetValue(stmt.VarName, result);
        }

        private IEnumerator Execute(IfStmt stmt)
        {
            bool condition = ToBool(Evaluate(stmt.Condition));
            List<Stmt> branch = condition ? stmt.ThenBlock : stmt.ElseBlock;
            if (branch != null)
                yield return Execute(branch);
        }

        // Safety valve so a buggy loop condition (e.g. forgetting to increment the
        // counter) hangs for a moment and logs an error, instead of freezing Unity forever.
        private const int MaxWhileIterations = 100_000;

        private IEnumerator Execute(WhileStmt stmt)
        {
            int iterations = 0;
            while (ToBool(Evaluate(stmt.Condition)))
            {
                iterations++;
                if (iterations > MaxWhileIterations)
                {
                    Debug.LogError(
                        $"while-loop hit the {MaxWhileIterations}-iteration safety cap and was stopped. " +
                        "Check the loop condition actually changes inside the body.");
                    yield break;
                }

                yield return Execute(stmt.Body);

                // Always hand a frame back, even if the body itself never yielded anything
                // blocking (e.g. just a couple of ~ assignments) - otherwise a "quiet" loop
                // body runs every iteration in a single frame and can still stall Unity.
                // This caps the loop at ~1 iteration/frame; if you need a tight numeric loop
                // to resolve instantly instead, say so and we can special-case that.
                yield return null;
            }
        }

        // Delegates to ConversationManager's hook, which owns the real ChoicePanel.
        // Falls back to auto-picking the first option if no hook is wired yet, so a
        // script can still be test-run end to end before the UI side is connected.
        private IEnumerator Execute(ChoiceStmt stmt)
        {
            if (OnChoice != null)
            {
                yield return OnChoice(stmt);
                yield break;
            }

            Debug.LogWarning($"No OnChoice hook set - auto-picking the first option for '{Stringify(Evaluate(stmt.Title))}'.");
            yield return Execute(stmt.Options[0].Block);
        }

        // Delegates to ConversationManager's hook, which owns the real TextArchitect/
        // dialogue box. Falls back to a Debug.Log so a script can be test-run before
        // the UI side is connected.
        private IEnumerator Execute(DialogueStmt stmt)
        {
            if (OnDialogue != null)
            {
                yield return OnDialogue(stmt);
                yield break;
            }

            string text = EvaluateToString(stmt.Text);
            Debug.Log(string.IsNullOrEmpty(stmt.Speaker) ? text : $"{stmt.Speaker}: {text}");
            foreach (CallExpr inline in stmt.InlineCommands)
                yield return RunCall(inline);
        }

        // ----------------- expressions -----------------

        public object Evaluate(Expr expr)
        {
            switch (expr)
            {
                case LiteralExpr e: return e.Value;
                case VarExpr e:
                    if (callStack.Count > 0 && callStack.Peek().TryGetValue(e.Name, out object localVal))
                        return localVal;
                    if (!VariableStore.TryGetValue(e.Name, out object val))
                        throw new InvalidOperationException(
                            $"Variable '${e.Name}' doesn't exist yet - assign it with '~ ${e.Name} = ...' first.");
                    return val;
                case UnaryExpr e: return EvaluateUnary(e);
                case BinaryExpr e: return EvaluateBinary(e);
                case InterpolatedStringExpr e: return EvaluateInterpolatedString(e);
                case InlineTagExpr e:
                    // A bare {c}/{a}/{wc}/{wa} evaluated outside of a dialogue string context
                    // doesn't mean anything on its own - it only makes sense as part of
                    // SplitIntoSegments(). Evaluating it standalone is a bug.
                    throw new InvalidOperationException(
                        $"'{{{e.Name}}}' is a dialogue print-tag, it can't be evaluated as a value.");
                case CallExpr e: return EvaluateCall(e);
                default:
                    throw new NotImplementedException($"No Evaluate() handler for {expr.GetType().Name}");
            }
        }

        public string EvaluateToString(InterpolatedStringExpr text) => EvaluateInterpolatedString(text);

        // A dialogue string, cut into pieces at each {c}/{a}/{wc}/{wa} tag - this is what
        // replaces DL_DIALOGUE_DATA.segments. The first segment (before any tag) always has
        // Signal = "" so the caller knows not to wait before showing it.
        public struct DialogueSegment
        {
            public string Signal; // "", "C", "A", "WC", "WA"
            public double Delay;  // only meaningful for WC/WA
            public string Text;
            public bool Append;
        }

        public List<DialogueSegment> SplitIntoSegments(InterpolatedStringExpr text)
        {
            var segments = new List<DialogueSegment>();
            var sb = new System.Text.StringBuilder();
            string pendingSignal = "";
            double pendingDelay = 0;
            bool pendingAppend = false;

            void Flush()
            {
                segments.Add(new DialogueSegment { Signal = pendingSignal, Delay = pendingDelay, Text = sb.ToString(), Append = pendingAppend });
                sb.Clear();
            }

            foreach (object part in text.Parts)
            {
                if (part is string s) { sb.Append(s); continue; }

                if (part is InlineTagExpr tag && TryGetSegmentSignal(tag.Name, out bool append))
                {
                    Flush();
                    pendingSignal = tag.Name.ToUpperInvariant();
                    pendingAppend = append;
                    pendingDelay = tag.Arg != null ? ToNumber(Evaluate(tag.Arg)) : 0;
                    continue;
                }

                // any other {expr} (var, call, or a tag name we don't recognize as a signal)
                // just gets stringified into the current segment's text, same as before.
                sb.Append(Stringify(Evaluate((Expr)part)));
            }
            Flush(); // whatever's left after the last signal (or everything, if there was none)
            return segments;
        }

        private static bool TryGetSegmentSignal(string tagName, out bool append)
        {
            switch (tagName.ToLowerInvariant())
            {
                case "c": append = false; return true;
                case "a": append = true; return true;
                case "wc": append = false; return true;
                case "wa": append = true; return true;
                default: append = false; return false;
            }
        }

        private object EvaluateCall(CallExpr e)
        {
            if (functions.ContainsKey(e.Name))
                throw new InvalidOperationException(
                    $"'{e.Name}' is a func, not a value - funcs run as statements (@{e.Name}(...) or [{e.Name}(...)]) " +
                    $"and can't be used inside an expression since there's no 'return' yet.");

            if (!valueFunctions.TryGetValue(e.Name, out var fn))
                throw new InvalidOperationException(
                    $"'{e.Name}' isn't a registered value function. Fire-and-forget CommandManager " +
                    $"commands (Action/Func<IEnumerator>) have no return value and can't be used " +
                    $"inside an expression - only in a statement position (@{e.Name}(...) or [{e.Name}(...)]).");

            object[] args = e.Args.Select(Evaluate).ToArray();
            return fn(args);
        }

        private string EvaluateInterpolatedString(InterpolatedStringExpr e)
        {
            var sb = new System.Text.StringBuilder();
            foreach (object part in e.Parts)
            {
                if (part is string s) sb.Append(s);
                else if (part is InlineTagExpr) continue; // consumed by DialogueStmt's segment split, not here
                else sb.Append(Stringify(Evaluate((Expr)part)));
            }
            return sb.ToString();
        }

        private object EvaluateUnary(UnaryExpr e)
        {
            object v = Evaluate(e.Operand);
            return e.Op switch
            {
                "-" => -ToNumber(v),
                "!" => !ToBool(v),
                _ => throw new NotImplementedException($"Unknown unary operator '{e.Op}'")
            };
        }

        private object EvaluateBinary(BinaryExpr e)
        {
            // && / || short-circuit, so they evaluate Right lazily
            if (e.Op == "&&") return ToBool(Evaluate(e.Left)) && ToBool(Evaluate(e.Right));
            if (e.Op == "||") return ToBool(Evaluate(e.Left)) || ToBool(Evaluate(e.Right));

            object l = Evaluate(e.Left);
            object r = Evaluate(e.Right);

            switch (e.Op)
            {
                case "+":
                    // '+' doubles as string concatenation if either side is a string
                    if (l is string || r is string) return Stringify(l) + Stringify(r);
                    return ToNumber(l) + ToNumber(r);
                case "-": return ToNumber(l) - ToNumber(r);
                case "*": return ToNumber(l) * ToNumber(r);
                case "/": return ToNumber(l) / ToNumber(r);
                case "==": return Equals(l, r);
                case "!=": return !Equals(l, r);
                case "<": return ToNumber(l) < ToNumber(r);
                case ">": return ToNumber(l) > ToNumber(r);
                case "<=": return ToNumber(l) <= ToNumber(r);
                case ">=": return ToNumber(l) >= ToNumber(r);
                default: throw new NotImplementedException($"Unknown binary operator '{e.Op}'");
            }
        }

        // ----------------- coercions -----------------

        private static double ToNumber(object v) => v switch
        {
            double d => d,
            bool b => b ? 1 : 0,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => throw new InvalidOperationException($"Can't use '{v}' as a number")
        };

        private static bool ToBool(object v) => v switch
        {
            bool b => b,
            double d => d != 0,
            string s => !string.IsNullOrEmpty(s),
            _ => throw new InvalidOperationException($"Can't use '{v}' as a condition")
        };

        public static string Stringify(object v) => v switch
        {
            null => "",
            double d => d.ToString(CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => v.ToString()
        };
    }
}