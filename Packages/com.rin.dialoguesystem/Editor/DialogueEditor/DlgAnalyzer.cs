using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DIALOGUE.Lang;

namespace DIALOGUE.EditorTools
{
    internal enum DlgSeverity { Error, Warning, Info }

    internal class DlgDiagnostic
    {
        public DlgSeverity Severity;
        public int Line;
        public int Column;
        public string Message;

        public DlgDiagnostic(DlgSeverity severity, int line, int column, string message)
        {
            Severity = severity;
            Line = Math.Max(1, line);
            Column = Math.Max(1, column);
            Message = message;
        }
    }

    internal class DlgFuncInfo
    {
        public string Name;
        public List<string> Parameters = new List<string>();
        public string Source;
        public int Line;

        public string Signature => $"{Name}({string.Join(", ", Parameters.Select(p => "$" + p))})";
    }

    internal class DlgSymbols
    {
        public readonly List<DlgFuncInfo> Funcs = new List<DlgFuncInfo>();
        public readonly SortedSet<string> Variables = new SortedSet<string>(StringComparer.Ordinal);
        public readonly SortedSet<string> Speakers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string path, int line, int column)> Imports = new List<(string, int, int)>();
    }

    internal static class DlgAnalyzer
    {
        private static readonly Regex FuncRegex = new Regex(@"\bfunc\s+([A-Za-z_]\w*)\s*\(([^)]*)\)", RegexOptions.Compiled);
        private static readonly Regex VariableRegex = new Regex(@"\$([A-Za-z_]\w*)", RegexOptions.Compiled);
        private static readonly Regex SpeakerRegex = new Regex(@"^[ \t]*([A-Za-z_]\w*)[ \t]*:", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex ImportRegex = new Regex(@"^[ \t]*import[ \t]+""([^""\n]*)""", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex CharacterRegex = new Regex(@"\bCreateCharacter\s*\(\s*""([^""\n]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static DlgSymbols CollectSymbols(string text, string ownerPath)
        {
            var symbols = new DlgSymbols();
            string masked = DlgScanner.MaskNonCode(text);

            AddFuncs(symbols, masked, text, "this file");

            foreach (Match m in VariableRegex.Matches(masked))
                symbols.Variables.Add(m.Groups[1].Value);

            foreach (Match m in SpeakerRegex.Matches(masked))
                symbols.Speakers.Add(m.Groups[1].Value);

            foreach (Match m in CharacterRegex.Matches(text))
            {
                string name = m.Groups[1].Value;
                int asIndex = name.IndexOf(" as ", StringComparison.OrdinalIgnoreCase);
                symbols.Speakers.Add((asIndex >= 0 ? name.Substring(0, asIndex) : name).Trim());
            }

            foreach (Match m in ImportRegex.Matches(text))
            {
                (int line, int column) = LineColumn(text, m.Groups[1].Index);
                symbols.Imports.Add((m.Groups[1].Value, line, column));
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(ownerPath))
                visited.Add(ownerPath);

            foreach (var import in symbols.Imports)
                AddImportedFuncs(symbols, import.path, visited);

            return symbols;
        }

        private static void AddFuncs(DlgSymbols symbols, string masked, string text, string source)
        {
            foreach (Match m in FuncRegex.Matches(masked))
            {
                var info = new DlgFuncInfo
                {
                    Name = m.Groups[1].Value,
                    Source = source,
                    Line = LineColumn(text, m.Index).line
                };

                foreach (string raw in m.Groups[2].Value.Split(','))
                {
                    string p = raw.Trim().TrimStart('$');
                    if (p.Length > 0)
                        info.Parameters.Add(p);
                }

                symbols.Funcs.Add(info);
            }
        }

        private static void AddImportedFuncs(DlgSymbols symbols, string importPath, HashSet<string> visited)
        {
            string assetPath = DlgWorkspace.ResolveImport(importPath);
            if (assetPath == null || !visited.Add(assetPath))
                return;

            string text = DlgWorkspace.ReadText(assetPath);
            if (text == null)
                return;

            string masked = DlgScanner.MaskNonCode(text);
            AddFuncs(symbols, masked, text, importPath);

            foreach (Match m in ImportRegex.Matches(text))
                AddImportedFuncs(symbols, m.Groups[1].Value, visited);
        }

        public static (int line, int column) LineColumn(string text, int index)
        {
            int line = 1, column = 1;
            for (int i = 0; i < index && i < text.Length; i++)
            {
                if (text[i] == '\n') { line++; column = 1; }
                else column++;
            }
            return (line, column);
        }

        public static List<DlgDiagnostic> Analyze(string text, string ownerPath, DlgSymbols symbols)
        {
            var diagnostics = new List<DlgDiagnostic>();
            bool isHeader = DlgWorkspace.IsHeader(ownerPath);

            List<Stmt> program;
            try
            {
                var tokens = new Lexer(text).Tokenize();
                program = new Parser(tokens, restrictedTopLevel: isHeader).ParseProgram();
            }
            catch (LexError ex)
            {
                diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, ex.Line, ex.Column, StripPosition(ex.Message)));
                return diagnostics;
            }
            catch (ParseError ex)
            {
                diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, ex.Line, ex.Column, StripPosition(ex.Message)));
                return diagnostics;
            }

            foreach (var import in symbols.Imports)
            {
                if (DlgWorkspace.ResolveImport(import.path) == null)
                    diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, import.line, import.column,
                        $"Header '{import.path}' not found in Resources/{FilePaths.resources_dialogueHeadersFile}"));
            }

            var funcs = new Dictionary<string, DlgFuncInfo>();
            foreach (DlgFuncInfo func in symbols.Funcs)
            {
                if (funcs.TryGetValue(func.Name, out DlgFuncInfo existing))
                {
                    DlgFuncInfo local = func.Source == "this file" ? func : existing.Source == "this file" ? existing : null;
                    DlgFuncInfo other = local == func ? existing : func;
                    if (local != null)
                        diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, local.Line, 1,
                            $"Duplicate func '{func.Name}' - also declared in {other.Source} (line {other.Line})"));
                    continue;
                }
                funcs[func.Name] = func;
            }

            var commands = new HashSet<string>(DlgWorkspace.CommandNames, StringComparer.OrdinalIgnoreCase);
            new Walker(diagnostics, funcs, commands).Visit(program);

            return diagnostics;
        }

        private static string StripPosition(string message) =>
            Regex.Replace(message, @"\s*\(?(?:at |near )?\d+:\d+\)?", "").Trim();

        private class Walker
        {
            private readonly List<DlgDiagnostic> diagnostics;
            private readonly Dictionary<string, DlgFuncInfo> funcs;
            private readonly HashSet<string> commands;

            public Walker(List<DlgDiagnostic> diagnostics, Dictionary<string, DlgFuncInfo> funcs, HashSet<string> commands)
            {
                this.diagnostics = diagnostics;
                this.funcs = funcs;
                this.commands = commands;
            }

            public void Visit(List<Stmt> block)
            {
                if (block == null)
                    return;

                foreach (Stmt stmt in block)
                    Visit(stmt);
            }

            private void Visit(Stmt stmt)
            {
                switch (stmt)
                {
                    case DialogueStmt s:
                        VisitExpr(s.Text);
                        foreach (CallExpr inline in s.InlineCommands)
                            VisitCall(inline, true);
                        break;
                    case ExpressionStmt s:
                        foreach (Expr e in s.Expressions)
                        {
                            if (e is CallExpr call) VisitCall(call, true);
                            else VisitExpr(e);
                        }
                        break;
                    case VarAssignStmt s: VisitExpr(s.Value); break;
                    case DefaultStmt s: VisitExpr(s.Value); break;
                    case IfStmt s: VisitExpr(s.Condition); Visit(s.ThenBlock); Visit(s.ElseBlock); break;
                    case WhileStmt s: VisitExpr(s.Condition); Visit(s.Body); break;
                    case ChoiceStmt s:
                        VisitExpr(s.Title);
                        foreach (ChoiceOption option in s.Options)
                        {
                            if (option.Condition != null) VisitExpr(option.Condition);
                            VisitExpr(option.Title);
                            Visit(option.Block);
                        }
                        break;
                    case RandomStmt s:
                        double total = 0;
                        foreach (RandomOption option in s.Options)
                        {
                            if (option.Chance.HasValue) total += option.Chance.Value;
                            if (option.Condition != null) VisitExpr(option.Condition);
                            Visit(option.Block);
                        }
                        if (total > 100)
                            diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, s.Line, s.Column,
                                $"Chances add up to {total.ToString(System.Globalization.CultureInfo.InvariantCulture)}% - more than 100%. In game they get scaled down proportionally."));
                        break;
                    case FuncDeclStmt s: Visit(s.Body); break;
                    case ReturnStmt s: if (s.Value != null) VisitExpr(s.Value); break;
                }
            }

            private void VisitExpr(Expr expr)
            {
                switch (expr)
                {
                    case CallExpr e: VisitCall(e, false); break;
                    case UnaryExpr e: VisitExpr(e.Operand); break;
                    case ConditionalExpr e: VisitExpr(e.Condition); VisitExpr(e.WhenTrue); VisitExpr(e.WhenFalse); break;
                    case AlternativesExpr e:
                        foreach (InterpolatedStringExpr option in e.Options)
                            VisitExpr(option);
                        break;
                    case MarkExpr e: VisitExpr(e.Content); break;
                    case BinaryExpr e: VisitExpr(e.Left); VisitExpr(e.Right); break;
                    case InlineTagExpr e: if (e.Arg != null) VisitExpr(e.Arg); break;
                    case InterpolatedStringExpr e:
                        foreach (object part in e.Parts)
                            if (part is Expr partExpr)
                                VisitExpr(partExpr);
                        break;
                }
            }

            private void VisitCall(CallExpr call, bool statement)
            {
                foreach (Expr arg in call.Args)
                    VisitExpr(arg);

                if (call.Name.Contains('.'))
                    return;

                if (funcs.TryGetValue(call.Name, out DlgFuncInfo func))
                {
                    if (func.Parameters.Count != call.Args.Count)
                        diagnostics.Add(new DlgDiagnostic(DlgSeverity.Error, call.Line, call.Column,
                            $"'{func.Name}' expects {func.Parameters.Count} argument(s), got {call.Args.Count} - {func.Signature}"));
                    return;
                }

                if (statement)
                {
                    if (!commands.Contains(call.Name))
                        diagnostics.Add(new DlgDiagnostic(DlgSeverity.Warning, call.Line, call.Column,
                            $"Unknown func or command '{call.Name}'. If it's registered from code, ignore this."));
                    return;
                }

                diagnostics.Add(new DlgDiagnostic(DlgSeverity.Info, call.Line, call.Column,
                    $"'{call.Name}' isn't a func - it has to be registered from code with DialogueSystem.RegisterValueFunction."));
            }
        }
    }
}
