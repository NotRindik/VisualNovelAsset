using System;
using System.Collections.Generic;
using System.Linq;

namespace DIALOGUE.EditorTools
{
    internal enum DlgCompletionKind { Keyword, Function, Command, Variable, Speaker, Tag, Path }

    internal class DlgCompletionItem
    {
        public const char CaretMarker = '\u0001';
        public const string IndentMarker = "\u0002";

        public string Label;
        public string Insert;
        public string Detail;
        public DlgCompletionKind Kind;
        public string FilterText;
        public bool Retrigger;
    }

    internal class DlgCompletionResult
    {
        public int ReplaceStart;
        public int ReplaceEnd;
        public string Prefix;
        public List<DlgCompletionItem> Items = new List<DlgCompletionItem>();
    }

    internal static class DlgCompletion
    {
        private static readonly string[] SegmentTags = { "c", "a", "wc", "wa" };

        public static DlgCompletionResult Get(string text, int caret, string ownerPath, bool explicitRequest)
        {
            caret = Math.Max(0, Math.Min(caret, text.Length));
            DlgContextKind context = DlgScanner.ContextAt(text, caret);

            switch (context)
            {
                case DlgContextKind.Comment:
                case DlgContextKind.String:
                    return null;
                case DlgContextKind.ImportPath:
                    return ImportPaths(text, caret);
            }

            int wordStart = caret;
            while (wordStart > 0 && DlgScanner.IsIdentChar(text[wordStart - 1]))
                wordStart--;

            bool variableMode = wordStart > 0 && text[wordStart - 1] == '$';
            if (wordStart > 0 && text[wordStart - 1] == '.')
                return null;

            if (wordStart < caret && char.IsDigit(text[wordStart]))
                return null;

            string prefix = text.Substring(wordStart, caret - wordStart);
            if (!explicitRequest && prefix.Length == 0 && !variableMode)
                return null;

            DlgSymbols symbols = DlgAnalyzer.CollectSymbols(text, ownerPath);
            var result = new DlgCompletionResult
            {
                ReplaceStart = variableMode ? wordStart - 1 : wordStart,
                ReplaceEnd = caret,
                Prefix = prefix
            };

            var items = new List<DlgCompletionItem>();

            if (variableMode)
            {
                foreach (string variable in symbols.Variables)
                {
                    if (variable == prefix)
                        continue;
                    items.Add(new DlgCompletionItem { Label = "$" + variable, Insert = "$" + variable, FilterText = variable, Kind = DlgCompletionKind.Variable, Detail = "variable" });
                }
            }
            else if (context == DlgContextKind.Interpolation)
            {
                if (IsFirstInInterpolation(text, wordStart))
                {
                    foreach (string tag in SegmentTags)
                    {
                        bool takesArg = tag.StartsWith("w");
                        items.Add(new DlgCompletionItem
                        {
                            Label = tag,
                            Insert = takesArg ? tag + " " + DlgCompletionItem.CaretMarker : tag,
                            FilterText = tag,
                            Kind = DlgCompletionKind.Tag,
                            Detail = TagDetail(tag)
                        });
                    }
                }
                AddFuncs(items, symbols);
            }
            else
            {
                bool lineStart = IsLineStart(text, wordStart);
                AddKeywords(items, lineStart);
                AddFuncs(items, symbols);

                foreach (string command in DlgWorkspace.CommandNames)
                {
                    if (symbols.Funcs.Any(f => string.Equals(f.Name, command, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    items.Add(new DlgCompletionItem { Label = command, Insert = command + "(" + DlgCompletionItem.CaretMarker + ")", FilterText = command, Kind = DlgCompletionKind.Command, Detail = "command" });
                }

                if (lineStart)
                {
                    foreach (string speaker in symbols.Speakers)
                        items.Add(new DlgCompletionItem { Label = speaker, Insert = speaker + ": \"" + DlgCompletionItem.CaretMarker + "\"", FilterText = speaker, Kind = DlgCompletionKind.Speaker, Detail = "speaker" });
                }
            }

            result.Items = Filter(items, prefix);
            return result.Items.Count == 0 ? null : result;
        }

        private static string TagDetail(string tag) => tag switch
        {
            "c" => "wait for input, then clear",
            "a" => "wait for input, then append",
            "wc" => "wait N seconds, then clear",
            _ => "wait N seconds, then append"
        };

        private static void AddKeywords(List<DlgCompletionItem> items, bool lineStart)
        {
            string i = DlgCompletionItem.IndentMarker;
            char c = DlgCompletionItem.CaretMarker;

            if (lineStart)
            {
                items.Add(Keyword("if", $"if {c} {{\n{i}    \n{i}}}"));
                items.Add(Keyword("else", $"else {{\n{i}    {c}\n{i}}}"));
                items.Add(Keyword("while", $"while {c} {{\n{i}    \n{i}}}"));
                items.Add(Keyword("choice", $"choice \"{c}\" {{\n{i}    => \"\" {{\n{i}        \n{i}    }}\n{i}}}"));
                items.Add(Keyword("random", $"random {{\n{i}    => {{\n{i}        {c}\n{i}    }}\n{i}}}"));
                items.Add(Keyword("shuffle", $"shuffle {{\n{i}    => {{\n{i}        {c}\n{i}    }}\n{i}}}"));
                items.Add(Keyword("sequence", $"sequence {{\n{i}    => {{\n{i}        {c}\n{i}    }}\n{i}}}"));
                items.Add(Keyword("default", $"default ${c} = "));
                items.Add(Keyword("break", "break"));
                items.Add(Keyword("func", $"func {c}() {{\n{i}    \n{i}}}"));
                items.Add(Keyword("import", $"import \"{c}\"", retrigger: true));
                items.Add(Keyword("return", "return "));
            }

            items.Add(Keyword("true", "true"));
            items.Add(Keyword("false", "false"));
        }

        private static DlgCompletionItem Keyword(string word, string insert, bool retrigger = false) => new DlgCompletionItem
        {
            Label = word,
            Insert = insert,
            FilterText = word,
            Kind = DlgCompletionKind.Keyword,
            Detail = insert.Contains('\n') ? "snippet" : "keyword",
            Retrigger = retrigger
        };

        private static void AddFuncs(List<DlgCompletionItem> items, DlgSymbols symbols)
        {
            var seen = new HashSet<string>();
            foreach (DlgFuncInfo func in symbols.Funcs)
            {
                if (!seen.Add(func.Name))
                    continue;

                string insert = func.Parameters.Count == 0
                    ? func.Name + "()" + DlgCompletionItem.CaretMarker
                    : func.Name + "(" + DlgCompletionItem.CaretMarker + ")";

                items.Add(new DlgCompletionItem
                {
                    Label = func.Signature,
                    Insert = insert,
                    FilterText = func.Name,
                    Kind = DlgCompletionKind.Function,
                    Detail = func.Source == "this file" ? "func" : "func · " + func.Source
                });
            }
        }

        private static DlgCompletionResult ImportPaths(string text, int caret)
        {
            int start = caret;
            while (start > 0 && text[start - 1] != '"' && text[start - 1] != '\n')
                start--;

            string prefix = text.Substring(start, caret - start);
            var items = DlgWorkspace.HeaderImportPaths
                .Select(p => new DlgCompletionItem { Label = p, Insert = p, FilterText = p, Kind = DlgCompletionKind.Path, Detail = "header" })
                .ToList();

            var result = new DlgCompletionResult { ReplaceStart = start, ReplaceEnd = caret, Prefix = prefix, Items = Filter(items, prefix) };
            return result.Items.Count == 0 ? null : result;
        }

        private static List<DlgCompletionItem> Filter(List<DlgCompletionItem> items, string prefix)
        {
            if (string.IsNullOrEmpty(prefix))
                return items.OrderBy(i => i.Kind).ThenBy(i => i.FilterText, StringComparer.OrdinalIgnoreCase).ToList();

            var starts = new List<DlgCompletionItem>();
            var contains = new List<DlgCompletionItem>();

            foreach (DlgCompletionItem item in items)
            {
                if (string.Equals(item.FilterText, prefix, StringComparison.Ordinal) && !item.Insert.Contains('\n') && item.Insert == item.FilterText)
                    continue;

                if (item.FilterText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    starts.Add(item);
                else if (item.FilterText.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    contains.Add(item);
            }

            return starts.OrderBy(i => i.FilterText.Length).ThenBy(i => i.FilterText, StringComparer.OrdinalIgnoreCase)
                .Concat(contains.OrderBy(i => i.FilterText, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        private static bool IsLineStart(string text, int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                char c = text[i];
                if (c == '\n')
                    return true;
                if (c != ' ' && c != '\t')
                    return false;
            }
            return true;
        }

        private static bool IsFirstInInterpolation(string text, int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                char c = text[i];
                if (c == '{')
                    return true;
                if (c != ' ' && c != '\t')
                    return false;
            }
            return false;
        }

        public static string ExpandInsert(DlgCompletionItem item, string indent, out int caretOffset)
        {
            string expanded = item.Insert.Replace(DlgCompletionItem.IndentMarker, indent);
            int marker = expanded.IndexOf(DlgCompletionItem.CaretMarker);
            if (marker < 0)
            {
                caretOffset = expanded.Length;
                return expanded;
            }

            caretOffset = marker;
            return expanded.Remove(marker, 1);
        }
    }
}
