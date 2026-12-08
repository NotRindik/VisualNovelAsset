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
        private bool breakRequested;
        private int syncDepth;

        public Func<DialogueStmt, IEnumerator> OnDialogue;
        public Func<ChoiceStmt, IEnumerator> OnChoice;
        public Func<string, string> ImportResolver;
        public Func<double> NextRandom = () => SharedRandom.NextDouble();

        private const string RandomStateDatabase = "dlgstate";
        private const double ChanceEpsilon = 1e-6;
        private static readonly System.Random SharedRandom = new System.Random();
        private readonly HashSet<RandomStmt> overfullWarned = new HashSet<RandomStmt>();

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
            breakRequested = false;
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

                    case DefaultStmt d:
                        ApplyDefault(d.VarName, Evaluate(d.Value));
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
            List<Stmt> importedProgram = Parser.ParseImportFile(source, path);
            RegisterFunctionsRecursive(importedProgram, path);
        }

        public void RegisterValueFunction(string name, Func<object[], object> fn) => valueFunctions[name] = fn;

        private bool TryGetScriptFunction(string name, bool statement, out FuncDeclStmt func)
        {
            func = null;
            if (valueFunctions.ContainsKey(name))
                return false;
            if (statement && CommandManager.instance != null && CommandManager.instance.HasCommand(name))
                return false;
            return functions.TryGetValue(name, out func);
        }

        private bool IsDefined(string name) =>
            (callStack.Count > 0 && callStack.Peek().Locals.ContainsKey(name)) || VariableStore.HasVariable(name);

        private void ApplyDefault(string name, object value)
        {
            if (!IsDefined(name))
                VariableStore.CreateVariable(name, value);
        }
        public void NotifyUserPrompt() => userPrompt = true;

        public IEnumerator Execute(List<Stmt> block)
        {
            foreach (Stmt stmt in block)
            {
                yield return Execute(stmt);

                if (returnRequested || breakRequested)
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
                case RandomStmt s: yield return Execute(s); break;
                case DefaultStmt s: yield return Execute(s); break;
                case BreakStmt _: breakRequested = true; break;
                case OnceMarkStmt s: WriteRandomState(s.Key, true); break;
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

            if (TryGetScriptFunction(call.Name, true, out FuncDeclStmt func))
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

        private IEnumerator Execute(DefaultStmt stmt)
        {
            if (IsDefined(stmt.VarName))
                yield break;

            ValueBox box = new ValueBox();
            yield return EvaluateInto(stmt.Value, box);
            ApplyDefault(stmt.VarName, box.Value);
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

                if (breakRequested)
                {
                    breakRequested = false;
                    yield break;
                }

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

            ValueBox box = new ValueBox();
            for (int round = 0; ; round++)
            {
                var visible = new ChoiceStmt { Title = stmt.Title, TitleTags = stmt.TitleTags, Loop = stmt.Loop, Line = stmt.Line, Column = stmt.Column };
                foreach (ChoiceOption option in stmt.Options)
                {
                    if (option.Once && TryReadRandomState(option.OnceKey, out object used) && ToBool(used))
                        continue;

                    if (option.Condition != null)
                    {
                        yield return EvaluateInto(option.Condition, box);
                        if (!ToBool(box.Value))
                            continue;
                    }

                    visible.Options.Add(option.Once ? MarkOnce(option) : option);
                }

                if (visible.Options.Count == 0)
                {
                    if (round == 0)
                        Debug.LogWarning($"Every option of the choice at line {stmt.Line} is hidden - the choice is skipped.");
                    yield break;
                }

                if (OnChoice != null)
                {
                    yield return OnChoice(visible);
                }
                else
                {
                    Debug.LogWarning($"No OnChoice hook set - auto-picking the first option for '{Stringify(Evaluate(visible.Title))}'.");
                    yield return Execute(visible.Options[0].Block);
                }

                if (!stmt.Loop || returnRequested)
                    yield break;

                if (breakRequested)
                {
                    breakRequested = false;
                    yield break;
                }

                if (round >= MaxWhileIterations)
                {
                    Debug.LogError($"choice loop at line {stmt.Line} hit the {MaxWhileIterations}-round safety cap and was stopped.");
                    yield break;
                }
            }
        }

        private static ChoiceOption MarkOnce(ChoiceOption option)
        {
            var block = new List<Stmt>(option.Block.Count + 1) { new OnceMarkStmt { Key = option.OnceKey } };
            block.AddRange(option.Block);
            return new ChoiceOption { Once = true, OnceKey = option.OnceKey, Condition = option.Condition, Title = option.Title, Tags = option.Tags, Block = block };
        }

        private IEnumerator Execute(RandomStmt stmt)
        {
            int count = stmt.Options.Count;
            bool[] eligible = new bool[count];
            ValueBox box = new ValueBox();
            for (int i = 0; i < count; i++)
            {
                Expr condition = stmt.Options[i].Condition;
                if (condition == null)
                {
                    eligible[i] = true;
                    continue;
                }
                yield return EvaluateInto(condition, box);
                eligible[i] = ToBool(box.Value);
            }

            int picked = stmt.Mode switch
            {
                RandomMode.Shuffle => PickShuffle(stmt.Key, eligible),
                RandomMode.Sequence => PickSequence(stmt.Key, eligible),
                _ => PickRandom(stmt, eligible)
            };

            if (picked >= 0)
                yield return Execute(stmt.Options[picked].Block);
        }

        public static double[] BaseChances(RandomStmt stmt, out bool overfull)
        {
            int count = stmt.Options.Count;
            double marked = 0;
            int unmarked = 0;
            foreach (RandomOption option in stmt.Options)
            {
                if (option.Chance.HasValue) marked += Math.Max(0, option.Chance.Value);
                else unmarked++;
            }

            overfull = marked > 100 + ChanceEpsilon;
            double scale = overfull ? 100 / marked : 1;
            double rest = Math.Max(0, 100 - marked * scale);

            double[] chances = new double[count];
            for (int i = 0; i < count; i++)
            {
                RandomOption option = stmt.Options[i];
                chances[i] = option.Chance.HasValue
                    ? Math.Max(0, option.Chance.Value) * scale
                    : rest / unmarked;
            }
            return chances;
        }

        private int PickRandom(RandomStmt stmt, bool[] eligible)
        {
            double[] chances = BaseChances(stmt, out bool overfull);
            if (overfull && overfullWarned.Add(stmt))
                Debug.LogWarning($"Chances of the 'random' at line {stmt.Line} add up to more than 100% - they are scaled down proportionally.");
            return PickWeighted(chances, eligible);
        }

        private int PickAlternative(AlternativesExpr alternatives)
        {
            int count = alternatives.Options.Count;
            bool[] all = Enumerable.Repeat(true, count).ToArray();
            return alternatives.Mode switch
            {
                RandomMode.Shuffle => PickShuffle(alternatives.Key, all),
                RandomMode.Sequence => PickSequence(alternatives.Key, all),
                _ => PickWeighted(Enumerable.Repeat(100.0 / count, count).ToArray(), all)
            };
        }

        private int PickWeighted(double[] chances, bool[] eligible)
        {

            double lost = 0;
            int eligibleCount = 0;
            for (int i = 0; i < chances.Length; i++)
            {
                if (eligible[i]) { eligibleCount++; continue; }
                lost += chances[i];
                chances[i] = 0;
            }

            if (eligibleCount == 0)
                return -1;

            double total = 0;
            int lastPositive = -1;
            for (int i = 0; i < chances.Length; i++)
            {
                if (!eligible[i]) continue;
                chances[i] += lost / eligibleCount;
                total += chances[i];
                if (chances[i] > 0) lastPositive = i;
            }

            double roll = NextRandom() * 100;
            double accumulated = 0;
            for (int i = 0; i < chances.Length; i++)
            {
                if (chances[i] <= 0) continue;
                accumulated += chances[i];
                if (roll < accumulated)
                    return i;
            }

            return total >= 100 - ChanceEpsilon ? lastPositive : -1;
        }

        private int PickShuffle(string key, bool[] eligible)
        {
            int count = eligible.Length;
            int last = -1;
            var bag = new List<int>();

            if (TryReadRandomState(key, out object state) && state is string text)
            {
                string[] halves = text.Split(';');
                if (halves.Length == 2)
                {
                    int.TryParse(halves[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out last);
                    foreach (string item in halves[1].Split(','))
                        if (int.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < count && !bag.Contains(index))
                            bag.Add(index);
                }
            }

            List<int> candidates = bag.Where(i => eligible[i]).ToList();
            if (candidates.Count == 0)
            {
                bag = Enumerable.Range(0, count).ToList();
                candidates = bag.Where(i => eligible[i] && i != last).ToList();
                if (candidates.Count == 0)
                    candidates = bag.Where(i => eligible[i]).ToList();
            }

            if (candidates.Count == 0)
                return -1;

            int picked = candidates[Math.Min((int)(NextRandom() * candidates.Count), candidates.Count - 1)];
            bag.Remove(picked);
            WriteRandomState(key, picked.ToString(CultureInfo.InvariantCulture) + ";" + string.Join(",", bag.Select(i => i.ToString(CultureInfo.InvariantCulture))));
            return picked;
        }

        private int PickSequence(string key, bool[] eligible)
        {
            int count = eligible.Length;
            int start = 0;
            if (TryReadRandomState(key, out object state) && state != null)
                start = Math.Max(0, Math.Min(count - 1, (int)ToNumber(state)));

            int picked = -1;
            for (int i = start; i < count && picked < 0; i++)
                if (eligible[i]) picked = i;
            for (int i = start - 1; i >= 0 && picked < 0; i--)
                if (eligible[i]) picked = i;

            if (picked < 0)
                return -1;

            int next = picked >= start ? Math.Min(picked + 1, count - 1) : start;
            WriteRandomState(key, (double)next);
            return picked;
        }

        private static string RandomStateName(string key) => RandomStateDatabase + VariableStore.DATABASE_VARIABLE_RELATIONAL_ID + key;

        private static bool TryReadRandomState(string key, out object value) => VariableStore.TryGetValue(RandomStateName(key), out value);

        private static void WriteRandomState(string key, object value)
        {
            string name = RandomStateName(key);
            VariableStore.RemoveVariable(name);
            VariableStore.CreateVariable(name, value);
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
                    if (TryGetScriptFunction(e.Name, false, out _))
                        return true;
                    foreach (Expr arg in e.Args)
                        if (ContainsFuncCall(arg))
                            return true;
                    return false;
                case UnaryExpr e: return ContainsFuncCall(e.Operand);
                case ConditionalExpr e: return ContainsFuncCall(e.Condition) || ContainsFuncCall(e.WhenTrue) || ContainsFuncCall(e.WhenFalse);
                case AlternativesExpr e: return e.Options.Any(option => ContainsFuncCall(option));
                case MarkExpr e: return ContainsFuncCall(e.Content);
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

                case ConditionalExpr e:
                    yield return EvaluateInto(e.Condition, box);
                    yield return EvaluateInto(ToBool(box.Value) ? e.WhenTrue : e.WhenFalse, box);
                    yield break;

                case AlternativesExpr e:
                    yield return EvaluateInto(e.Options[PickAlternative(e)], box);
                    yield break;

                case MarkExpr e:
                    yield return EvaluateInto(e.Content, box);
                    box.Value = DialogueMarkup.Wrap(e, Stringify(box.Value));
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

                    if (TryGetScriptFunction(e.Name, false, out FuncDeclStmt func))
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
                case ConditionalExpr e: return ToBool(Evaluate(e.Condition)) ? Evaluate(e.WhenTrue) : Evaluate(e.WhenFalse);
                case AlternativesExpr e: return EvaluateInterpolatedString(e.Options[PickAlternative(e)]);
                case MarkExpr e: return DialogueMarkup.Wrap(e, EvaluateInterpolatedString(e.Content));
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

            void Process(List<object> parts)
            {
                foreach (object part in parts)
                {
                    if (part is string s) { sb.Append(s); continue; }

                    if (part is AlternativesExpr alternatives)
                    {
                        Process(alternatives.Options[PickAlternative(alternatives)].Parts);
                        continue;
                    }

                    if (part is MarkExpr mark)
                    {
                        sb.Append(DialogueMarkup.Open(mark));
                        Process(mark.Content.Parts);
                        sb.Append(DialogueMarkup.Close(mark));
                        continue;
                    }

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
            }

            Process(text.Parts);
            Flush();
            return segments;
        }

        public static bool IsSegmentTag(string tagName) => TryGetSegmentSignal(tagName, out _);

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

            if (TryGetScriptFunction(e.Name, false, out FuncDeclStmt func))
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
