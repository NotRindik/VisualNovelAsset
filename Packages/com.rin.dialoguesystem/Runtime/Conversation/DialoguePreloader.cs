using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using COMMANDS;
using DIALOGUE.Lang;
using UnityEngine;

namespace DIALOGUE
{
    public static class DialoguePreloader
    {
        public delegate void PreloadHandler(string[] args);

        private static readonly string[] FileParameter = { "-f", "-file", "-filepath" };

        private static readonly Dictionary<string, List<PreloadHandler>> handlers =
            new Dictionary<string, List<PreloadHandler>>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> filesInProgress = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static DialoguePreloader()
        {
            RegisterBuiltIns();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            handlers.Clear();
            filesInProgress.Clear();
            RegisterBuiltIns();
        }

        private static void RegisterBuiltIns()
        {
            Register("load", PreloadLoadTarget);
            Register("preloadfile", PreloadFileTargets);
        }

        public static void Register(string commandName, PreloadHandler handler)
        {
            if (string.IsNullOrEmpty(commandName) || handler == null)
                return;

            if (!handlers.TryGetValue(commandName, out List<PreloadHandler> list))
            {
                list = new List<PreloadHandler>();
                handlers[commandName] = list;
            }

            if (!list.Contains(handler))
                list.Add(handler);
        }

        public static void Unregister(string commandName, PreloadHandler handler)
        {
            if (!string.IsNullOrEmpty(commandName) && handlers.TryGetValue(commandName, out List<PreloadHandler> list))
                list.Remove(handler);
        }

        public static void Preload(List<Stmt> program)
        {
            if (program == null || handlers.Count == 0)
                return;

            var calls = new List<CallExpr>();
            CollectCalls(program, calls);

            foreach (CallExpr call in calls)
            {
                if (!handlers.TryGetValue(call.Name, out List<PreloadHandler> list) || list.Count == 0)
                    continue;

                string[] args = call.Args.Select(ConstantString).ToArray();
                foreach (PreloadHandler handler in list.ToArray())
                {
                    try
                    {
                        handler(args);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"Preloading for '{call.Name}' failed: {ex.Message}");
                    }
                }
            }
        }

        public static bool PreloadDialogueFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            return PreloadResource(FilePaths.GetPathToResources(FilePaths.resources_dialogueFile, fileName));
        }

        public static bool PreloadResource(string resourcePath)
        {
            if (string.IsNullOrEmpty(resourcePath) || !filesInProgress.Add(resourcePath))
                return false;

            try
            {
                TextAsset file = Resources.Load<TextAsset>(resourcePath);
                if (file == null)
                    return false;

                List<Stmt> program;
                try
                {
                    program = Parser.ParseSource(file.text);
                }
                catch (LexError)
                {
                    return false;
                }
                catch (ParseError)
                {
                    return false;
                }

                Preload(program);
                return true;
            }
            finally
            {
                filesInProgress.Remove(resourcePath);
            }
        }

        private static void PreloadLoadTarget(string[] args)
        {
            string[] known = args.Where(a => a != null).ToArray();
            if (known.Length == 0)
                return;

            var parameters = new CommandParameters(known);
            if (parameters.TryGetValue(FileParameter, out string fileName))
                PreloadDialogueFile(fileName);
        }

        private static void PreloadFileTargets(string[] args)
        {
            foreach (string fileName in args)
            {
                if (fileName != null)
                    PreloadDialogueFile(fileName);
            }
        }

        private static string ConstantString(Expr expr)
        {
            switch (expr)
            {
                case LiteralExpr literal:
                    return Interpreter.Stringify(literal.Value);
                case UnaryExpr unary when unary.Op == "-" && unary.Operand is LiteralExpr operand && operand.Value is double number:
                    return Interpreter.Stringify(-number);
                case InterpolatedStringExpr text:
                    var sb = new StringBuilder();
                    foreach (object part in text.Parts)
                    {
                        if (part is string s)
                            sb.Append(s);
                        else
                            return null;
                    }
                    return sb.ToString();
                default:
                    return null;
            }
        }

        private static void CollectCalls(List<Stmt> block, List<CallExpr> calls)
        {
            if (block == null)
                return;

            foreach (Stmt stmt in block)
            {
                switch (stmt)
                {
                    case DialogueStmt s:
                        CollectCalls(s.Text, calls);
                        foreach (CallExpr inline in s.InlineCommands)
                            CollectCalls(inline, calls);
                        break;
                    case ExpressionStmt s:
                        foreach (Expr e in s.Expressions)
                            CollectCalls(e, calls);
                        break;
                    case VarAssignStmt s: CollectCalls(s.Value, calls); break;
                    case DefaultStmt s: CollectCalls(s.Value, calls); break;
                    case IfStmt s: CollectCalls(s.Condition, calls); CollectCalls(s.ThenBlock, calls); CollectCalls(s.ElseBlock, calls); break;
                    case WhileStmt s: CollectCalls(s.Condition, calls); CollectCalls(s.Body, calls); break;
                    case ChoiceStmt s:
                        CollectCalls(s.Title, calls);
                        foreach (ChoiceOption option in s.Options)
                        {
                            CollectCalls(option.Condition, calls);
                            CollectCalls(option.Title, calls);
                            CollectCalls(option.Block, calls);
                        }
                        break;
                    case RandomStmt s:
                        foreach (RandomOption option in s.Options)
                        {
                            CollectCalls(option.Condition, calls);
                            CollectCalls(option.Block, calls);
                        }
                        break;
                    case FuncDeclStmt s: CollectCalls(s.Body, calls); break;
                    case ReturnStmt s: CollectCalls(s.Value, calls); break;
                }
            }
        }

        private static void CollectCalls(Expr expr, List<CallExpr> calls)
        {
            switch (expr)
            {
                case CallExpr e:
                    calls.Add(e);
                    foreach (Expr arg in e.Args)
                        CollectCalls(arg, calls);
                    break;
                case UnaryExpr e: CollectCalls(e.Operand, calls); break;
                case ConditionalExpr e: CollectCalls(e.Condition, calls); CollectCalls(e.WhenTrue, calls); CollectCalls(e.WhenFalse, calls); break;
                case AlternativesExpr e:
                    foreach (InterpolatedStringExpr option in e.Options)
                        CollectCalls(option, calls);
                    break;
                case MarkExpr e: CollectCalls(e.Content, calls); break;
                case BinaryExpr e: CollectCalls(e.Left, calls); CollectCalls(e.Right, calls); break;
                case InlineTagExpr e: CollectCalls(e.Arg, calls); break;
                case InterpolatedStringExpr e:
                    foreach (object part in e.Parts)
                        if (part is Expr partExpr)
                            CollectCalls(partExpr, calls);
                    break;
            }
        }
    }
}
