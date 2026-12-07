using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using COMMANDS;

namespace DIALOGUE.Lang
{
    public class Interpreter
    {
        private const int MaxWhileIterations = 100_000;
        private const int MaxCallDepth = 256;

        private class CallFrame
        {
            public readonly string FunctionName;
            public readonly Dictionary<string, object> Locals = new Dictionary<string, object>();
            public bool Returned;
            public object ReturnValue;

            public CallFrame(string functionName) { FunctionName = functionName; }
        }

        private class ValueBox
        {
            public object Value;
        }

        private bool userPrompt;
        private int syncDepth;

        public Func<DialogueStmt, IEnumerator> OnDialogue;
        public Func<ChoiceStmt, IEnumerator> OnChoice;
        public Func<string, string> ImportResolver;

        private readonly Dictionary<string, FuncDeclStmt> functions = new Dictionary<string, FuncDeclStmt>();
        private readonly Stack<CallFrame> callStack = new Stack<CallFrame>();
        private readonly HashSet<string> importedPaths = new HashSet<string>();
        private readonly Dictionary<string, Func<object[], object>> valueFunctions = new Dictionary<string, Func<object[], object>>();

        private bool isSync => syncDepth > 0;
        private bool returnRequested => callStack.Count > 0 && callStack.Peek().Returned;

        public void Reset()
        {
            functions.Clear();
            importedPaths.Clear();
            callStack.Clear();
            userPrompt = false;
            syncDepth = 0;
        }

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
            if (importedPaths.Contains(path))
                return;
            importedPaths.Add(path);

            if (ImportResolver == null)
                throw new InvalidOperationException(
                    $"Can't import '{path}' - Interpreter.ImportResolver isn't wired up.");

            string source = ImportResolver(path);
            List<Stmt> importedProgram = Parser.ParseImportFile(source);
            RegisterFunctionsRecursive(importedProgram, path);
        }

        public void RegisterValueFunction(string name, Func<object[], object> fn) => valueFunctions[name] = fn;
        public void NotifyUserPrompt() => userPrompt = true;

        public IEnumerator Execute(List<Stmt> block)
        {
            foreach (Stmt stmt in block)
            {
                yield return Execute(stmt);

                if (returnRequested)
                    yield break;
            }
        }

        public IEnumerator Execute(Stmt stmt)
        {
            switch (stmt)
            {
                case VarAssignStmt s: yield return Execute(s); break;
                case ExpressionStmt s: yield return Execute(s); break;
                case IfStmt s: yield return Execute(s); break;
                case ChoiceStmt s: yield return Execute(s); break;
                case DialogueStmt s: yield return Execute(s); break;
                case WhileStmt s: yield return Execute(s); break;
                case ReturnStmt s: yield return Execute(s); break;
                case FuncDeclStmt _: break;
                case ImportStmt _: break;
                default:
                    throw new NotImplementedException($"No Execute() handler for {stmt.GetType().Name}");
            }
        }

        private IEnumerator Execute(ExpressionStmt stmt)
        {
            foreach (var expression in stmt.Expressions)
            {
                if (expression is CallExpr call)
                    yield return RunCall(call);
            }
        }

        public IEnumerator RunCall(CallExpr call)
        {
            ValueBox box = new ValueBox();
            object[] values = new object[call.Args.Count];
            for (int i = 0; i < call.Args.Count; i++)
            {
                yield return EvaluateInto(call.Args[i], box);
                values[i] = box.Value;
            }

            if (functions.TryGetValue(call.Name, out FuncDeclStmt func))
            {
                yield return CallFunction(func, values, null);
                yield break;
            }

            if (valueFunctions.TryGetValue(call.Name, out Func<object[], object> valueFunction))
            {
                valueFunction(values);
                yield break;
            }

            if (CommandManager.instance == null)
            {
                Debug.LogError($"Can't run '{call.Name}' - there is no CommandManager in the scene.");
                yield break;
            }

            string[] args = values.Select(Stringify).ToArray();
            CoroutineWrapper cw = CommandManager.instance.ExecuteFor(this, call.Name, args);

            if (cw == null)
            {
                Debug.LogError($"Command '{call.Name}' was not found (or failed to start).");
                yield break;
            }

            if (!call.Wait)
                yield break;

            if (isSync)
                throw new InvalidOperationException(
                    $"'{call.Name}()!' waits for the command to finish, so it can't run inside an expression that is evaluated instantly (dialogue text, choice titles).");

            userPrompt = false;
            while (!cw.isDone)
            {
                if (userPrompt)
                {
                    CommandManager.instance.StopProcess(cw);
                    userPrompt = false;
                }
                yield return null;
            }
        }

        private IEnumerator CallFunction(FuncDeclStmt func, object[] args, ValueBox result)
        {
            if (args.Length != func.Parameters.Count)
                throw new InvalidOperationException(
                    $"'{func.Name}' expects {func.Parameters.Count} argument(s), got {args.Length}.");

            if (callStack.Count >= MaxCallDepth)
                throw new InvalidOperationException(
                    $"'{func.Name}' exceeded the maximum call depth of {MaxCallDepth}. Check for endless recursion.");

            CallFrame frame = new CallFrame(func.Name);
            for (int i = 0; i < func.Parameters.Count; i++)
                frame.Locals[func.Parameters[i]] = args[i];

            callStack.Push(frame);
            try
            {
                yield return Execute(func.Body);
            }
            finally
            {
                if (callStack.Count > 0 && callStack.Peek() == frame)
                    callStack.Pop();
            }

            if (result != null)
                result.Value = frame.ReturnValue;
        }

        private IEnumerator Execute(ReturnStmt stmt)
        {
            if (callStack.Count == 0)
                throw new InvalidOperationException("'return' can only be used inside a func.");

            CallFrame frame = callStack.Peek();
            ValueBox box = new ValueBox();

            if (stmt.Value != null)
                yield return EvaluateInto(stmt.Value, box);

            frame.ReturnValue = box.Value;
            frame.Returned = true;
        }

        private IEnumerator Execute(VarAssignStmt stmt)
        {
            ValueBox box = new ValueBox();
            yield return EvaluateInto(stmt.Value, box);
            Assign(stmt, box.Value);
        }

        private void Assign(VarAssignStmt stmt, object newValue)
        {
            if (callStack.Count > 0 && callStack.Peek().Locals.ContainsKey(stmt.VarName))
            {
                Dictionary<string, object> locals = callStack.Peek().Locals;
                locals[stmt.VarName] = stmt.Op == "=" ? newValue : ApplyCompound(stmt.Op, locals[stmt.VarName], newValue);
                return;
            }

            if (stmt.Op == "=")
            {
                if (!VariableStore.TrySetValue(stmt.VarName, newValue))
                    VariableStore.CreateVariable(stmt.VarName, newValue);
                return;
            }

            if (!VariableStore.TryGetValue(stmt.VarName, out object current))
                throw new InvalidOperationException(
                    $"Can't use '{stmt.Op}' on '${stmt.VarName}' - it doesn't exist yet (assign it with '=' first).");

            VariableStore.TrySetValue(stmt.VarName, ApplyCompound(stmt.Op, current, newValue));
        }

        private static object ApplyCompound(string op, object current, object value) => op switch
        {
            "+=" => ApplyBinary("+", current, value),
            "-=" => ApplyBinary("-", current, value),
            "*=" => ApplyBinary("*", current, value),
            "/=" => ApplyBinary("/", current, value),
            _ => throw new NotImplementedException($"Unknown assignment operator '{op}'")
        };

        private IEnumerator Execute(IfStmt stmt)
        {
            ValueBox box = new ValueBox();
            yield return EvaluateInto(stmt.Condition, box);

            List<Stmt> branch = ToBool(box.Value) ? stmt.ThenBlock : stmt.ElseBlock;
            if (branch != null)
                yield return Execute(branch);
        }

        private IEnumerator Execute(WhileStmt stmt)
        {
            ValueBox box = new ValueBox();
            int iterations = 0;

            while (true)
            {
                yield return EvaluateInto(stmt.Condition, box);
                if (!ToBool(box.Value))
                    yield break;

                iterations++;
                if (iterations > MaxWhileIterations)
                {
                    Debug.LogError(
                        $"while-loop hit the {MaxWhileIterations}-iteration safety cap and was stopped. " +
                        "Check the loop condition actually changes inside the body.");
                    yield break;
                }

                yield return Execute(stmt.Body);

                if (returnRequested)
                    yield break;

                if (!isSync)
                    yield return null;
            }
        }

        private IEnumerator Execute(ChoiceStmt stmt)
        {
            if (isSync)
                throw new InvalidOperationException(
                    "A choice can't run inside an expression that is evaluated instantly (dialogue text, choice titles).");

            if (OnChoice != null)
            {
                yield return OnChoice(stmt);
                yield break;
            }

            Debug.LogWarning($"No OnChoice hook set - auto-picking the first option for '{Stringify(Evaluate(stmt.Title))}'.");
            yield return Execute(stmt.Options[0].Block);
        }

        private IEnumerator Execute(DialogueStmt stmt)
        {
            if (isSync)
                throw new InvalidOperationException(
                    "A dialogue line can't run inside an expression that is evaluated instantly (dialogue text, choice titles).");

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

        private IEnumerator EvaluateInto(Expr expr, ValueBox box)
        {
            if (!ContainsFuncCall(expr))
            {
                box.Value = Evaluate(expr);
                yield break;
            }

            yield return EvaluateAsync(expr, box);
        }

        private bool ContainsFuncCall(Expr expr)
        {
            switch (expr)
            {
                case CallExpr e:
                    if (functions.ContainsKey(e.Name))
                        return true;
                    foreach (Expr arg in e.Args)
                        if (ContainsFuncCall(arg))
                            return true;
                    return false;
                case UnaryExpr e: return ContainsFuncCall(e.Operand);
                case BinaryExpr e: return ContainsFuncCall(e.Left) || ContainsFuncCall(e.Right);
                case InterpolatedStringExpr e:
                    foreach (object part in e.Parts)
                        if (part is Expr partExpr && !(part is InlineTagExpr) && ContainsFuncCall(partExpr))
                            return true;
                    return false;
                default:
                    return false;
            }
        }

        private IEnumerator EvaluateAsync(Expr expr, ValueBox box)
        {
            switch (expr)
            {
                case UnaryExpr e:
                    yield return EvaluateInto(e.Operand, box);
                    box.Value = ApplyUnary(e.Op, box.Value);
                    yield break;

                case BinaryExpr e:
                    yield return EvaluateInto(e.Left, box);
                    object left = box.Value;

                    if (e.Op == "&&" || e.Op == "||")
                    {
                        bool leftBool = ToBool(left);
                        if (e.Op == "&&" ? !leftBool : leftBool)
                        {
                            box.Value = leftBool;
                            yield break;
                        }

                        yield return EvaluateInto(e.Right, box);
                        box.Value = ToBool(box.Value);
                        yield break;
                    }

                    yield return EvaluateInto(e.Right, box);
                    box.Value = ApplyBinary(e.Op, left, box.Value);
                    yield break;

                case InterpolatedStringExpr e:
                    var sb = new System.Text.StringBuilder();
                    foreach (object part in e.Parts)
                    {
                        if (part is string s)
                        {
                            sb.Append(s);
                            continue;
                        }

                        if (part is InlineTagExpr)
                            continue;

                        yield return EvaluateInto((Expr)part, box);
                        sb.Append(Stringify(box.Value));
                    }
                    box.Value = sb.ToString();
                    yield break;

                case CallExpr e:
                    object[] args = new object[e.Args.Count];
                    for (int i = 0; i < e.Args.Count; i++)
                    {
                        yield return EvaluateInto(e.Args[i], box);
                        args[i] = box.Value;
                    }

                    if (functions.TryGetValue(e.Name, out FuncDeclStmt func))
                    {
                        ValueBox result = new ValueBox();
                        yield return CallFunction(func, args, result);
                        box.Value = result.Value;
                        yield break;
                    }

                    box.Value = CallValueFunction(e.Name, args);
                    yield break;

                default:
                    box.Value = Evaluate(expr);
                    yield break;
            }
        }

        private void RunSync(IEnumerator routine, string functionName)
        {
            syncDepth++;
            try
            {
                Stack<IEnumerator> stack = new Stack<IEnumerator>();
                stack.Push(routine);

                while (stack.Count > 0)
                {
                    IEnumerator top = stack.Peek();
                    if (!top.MoveNext())
                    {
                        stack.Pop();
                        continue;
                    }

                    if (top.Current is IEnumerator nested)
                    {
                        stack.Push(nested);
                        continue;
                    }

                    throw new InvalidOperationException(
                        $"'{functionName}' tried to wait while being evaluated instantly (dialogue text or choice title). " +
                        $"Assign it first instead: $value = {functionName}(...)");
                }
            }
            finally
            {
                syncDepth--;
            }
        }

        public object Evaluate(Expr expr)
        {
            switch (expr)
            {
                case LiteralExpr e: return e.Value;
                case VarExpr e:
                    if (callStack.Count > 0 && callStack.Peek().Locals.TryGetValue(e.Name, out object localVal))
                        return localVal;
                    if (!VariableStore.TryGetValue(e.Name, out object val))
                        throw new InvalidOperationException(
                            $"Variable '${e.Name}' doesn't exist yet - assign it with '${e.Name} = ...' first.");
                    return val;
                case UnaryExpr e: return ApplyUnary(e.Op, Evaluate(e.Operand));
                case BinaryExpr e: return EvaluateBinary(e);
                case InterpolatedStringExpr e: return EvaluateInterpolatedString(e);
                case InlineTagExpr e:
                    throw new InvalidOperationException(
                        $"'{{{e.Name}}}' is a dialogue print-tag, it can't be evaluated as a value.");
                case CallExpr e: return EvaluateCall(e);
                default:
                    throw new NotImplementedException($"No Evaluate() handler for {expr.GetType().Name}");
            }
        }

        public string EvaluateToString(InterpolatedStringExpr text) => EvaluateInterpolatedString(text);

        public struct DialogueSegment
        {
            public string Signal;
            public double Delay;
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

                sb.Append(Stringify(Evaluate((Expr)part)));
            }
            Flush();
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
            object[] args = e.Args.Select(Evaluate).ToArray();

            if (functions.TryGetValue(e.Name, out FuncDeclStmt func))
            {
                ValueBox result = new ValueBox();
                RunSync(CallFunction(func, args, result), e.Name);
                return result.Value;
            }

            return CallValueFunction(e.Name, args);
        }

        private object CallValueFunction(string name, object[] args)
        {
            if (!valueFunctions.TryGetValue(name, out var fn))
                throw new InvalidOperationException(
                    $"'{name}' isn't a func or a registered value function. CommandManager commands have no return value " +
                    $"and can't be used inside an expression - only as a statement ({name}(...) or [{name}(...)]).");

            return fn(args);
        }

        private string EvaluateInterpolatedString(InterpolatedStringExpr e)
        {
            var sb = new System.Text.StringBuilder();
            foreach (object part in e.Parts)
            {
                if (part is string s) sb.Append(s);
                else if (part is InlineTagExpr) continue;
                else sb.Append(Stringify(Evaluate((Expr)part)));
            }
            return sb.ToString();
        }

        private object EvaluateBinary(BinaryExpr e)
        {
            if (e.Op == "&&") return ToBool(Evaluate(e.Left)) && ToBool(Evaluate(e.Right));
            if (e.Op == "||") return ToBool(Evaluate(e.Left)) || ToBool(Evaluate(e.Right));

            return ApplyBinary(e.Op, Evaluate(e.Left), Evaluate(e.Right));
        }

        private static object ApplyUnary(string op, object v) => op switch
        {
            "-" => -ToNumber(v),
            "!" => !ToBool(v),
            _ => throw new NotImplementedException($"Unknown unary operator '{op}'")
        };

        private static object ApplyBinary(string op, object l, object r)
        {
            switch (op)
            {
                case "+":
                    if (l is string || r is string) return Stringify(l) + Stringify(r);
                    return ToNumber(l) + ToNumber(r);
                case "-": return ToNumber(l) - ToNumber(r);
                case "*": return ToNumber(l) * ToNumber(r);
                case "/": return ToNumber(l) / ToNumber(r);
                case "==": return ValuesEqual(l, r);
                case "!=": return !ValuesEqual(l, r);
                case "<": return ToNumber(l) < ToNumber(r);
                case ">": return ToNumber(l) > ToNumber(r);
                case "<=": return ToNumber(l) <= ToNumber(r);
                case ">=": return ToNumber(l) >= ToNumber(r);
                case "&&": return ToBool(l) && ToBool(r);
                case "||": return ToBool(l) || ToBool(r);
                default: throw new NotImplementedException($"Unknown binary operator '{op}'");
            }
        }

        private static bool IsNumeric(object v) => v is double || v is float || v is int || v is long
            || v is short || v is byte || v is uint || v is ulong || v is ushort || v is sbyte || v is decimal;

        private static double ToNumber(object v) => v switch
        {
            double d => d,
            bool b => b ? 1 : 0,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ when IsNumeric(v) => Convert.ToDouble(v, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Can't use '{Stringify(v)}' as a number")
        };

        private static bool ToBool(object v) => v switch
        {
            null => false,
            bool b => b,
            string s => !string.IsNullOrEmpty(s),
            _ when IsNumeric(v) => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0,
            _ => throw new InvalidOperationException($"Can't use '{v}' as a condition")
        };

        private static bool ValuesEqual(object l, object r)
        {
            if (IsNumeric(l) && IsNumeric(r))
                return ToNumber(l) == ToNumber(r);
            return Equals(l, r);
        }

        public static string Stringify(object v) => v switch
        {
            null => "",
            bool b => b ? "true" : "false",
            IFormattable f when IsNumeric(v) => f.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString()
        };
    }
}
