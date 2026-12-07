using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DIALOGUE.Lang;

namespace DIALOGUE.EditorTools
{
    public enum DlgLineKind
    {
        Line,
        ChoiceTitle,
        ChoiceOption
    }

    public class DlgLineEntry
    {
        public string Id;
        public string File;
        public int Line;
        public DlgLineKind Kind;
        public string Speaker;
        public string Text;
        public LineTags Tags;
        public InterpolatedStringExpr Parsed;
    }

    public static class DlgLineCatalog
    {
        public static List<DlgLineEntry> CollectProject(List<string> failedFiles = null)
        {
            var entries = new List<DlgLineEntry>();
            foreach (string path in DlgLineIds.DialogueFiles())
            {
                if (!TryCollect(path, File.ReadAllText(path), entries))
                    failedFiles?.Add(path);
            }
            return entries;
        }

        public static bool TryCollect(string path, string source, List<DlgLineEntry> entries)
        {
            string text = source.Replace("\r\n", "\n");
            List<Stmt> statements;
            try
            {
                statements = DlgLineIds.IsHeaderPath(path) ? Parser.ParseImportFile(text, path) : Parser.ParseSource(text, path);
            }
            catch (Exception)
            {
                return false;
            }

            var lineStarts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n')
                    lineStarts.Add(i + 1);

            Walk(statements, path, text, lineStarts, entries);
            return true;
        }

        public static string RawText(string text, List<int> lineStarts, LineTags tags)
        {
            var sb = new StringBuilder();
            foreach (TextSpan span in tags.TextSpans)
            {
                int start = Offset(lineStarts, span.StartLine, span.StartColumn) + 1;
                int end = Offset(lineStarts, span.EndLine, span.EndColumn);
                if (start >= 0 && end >= start && end <= text.Length)
                    sb.Append(text, start, end - start);
            }
            return sb.ToString();
        }

        public static string Hash(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text ?? string.Empty)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash.ToString("x8");
        }

        private static int Offset(List<int> lineStarts, int line, int column) =>
            line >= 1 && line <= lineStarts.Count ? lineStarts[line - 1] + column - 1 : -1;

        private static void Walk(List<Stmt> block, string path, string text, List<int> lineStarts, List<DlgLineEntry> entries)
        {
            if (block == null)
                return;

            foreach (Stmt stmt in block)
            {
                switch (stmt)
                {
                    case DialogueStmt line:
                        Add(entries, path, text, lineStarts, DlgLineKind.Line, line.Speaker, line.Tags, line.Text);
                        break;
                    case ChoiceStmt choice:
                        Add(entries, path, text, lineStarts, DlgLineKind.ChoiceTitle, null, choice.TitleTags, choice.Title as InterpolatedStringExpr);
                        foreach (ChoiceOption option in choice.Options)
                        {
                            Add(entries, path, text, lineStarts, DlgLineKind.ChoiceOption, null, option.Tags, option.Title as InterpolatedStringExpr);
                            Walk(option.Block, path, text, lineStarts, entries);
                        }
                        break;
                    case IfStmt branch:
                        Walk(branch.ThenBlock, path, text, lineStarts, entries);
                        Walk(branch.ElseBlock, path, text, lineStarts, entries);
                        break;
                    case WhileStmt loop:
                        Walk(loop.Body, path, text, lineStarts, entries);
                        break;
                    case FuncDeclStmt func:
                        Walk(func.Body, path, text, lineStarts, entries);
                        break;
                    case RandomStmt random:
                        foreach (RandomOption option in random.Options)
                            Walk(option.Block, path, text, lineStarts, entries);
                        break;
                }
            }
        }

        private static void Add(List<DlgLineEntry> entries, string path, string text, List<int> lineStarts,
            DlgLineKind kind, string speaker, LineTags tags, InterpolatedStringExpr parsed)
        {
            if (tags == null || tags.Id == null || parsed == null)
                return;

            entries.Add(new DlgLineEntry
            {
                Id = tags.Id,
                File = path,
                Line = tags.TextSpans.Count > 0 ? tags.TextSpans[0].StartLine : tags.EndLine,
                Kind = kind,
                Speaker = speaker,
                Text = RawText(text, lineStarts, tags),
                Tags = tags,
                Parsed = parsed
            });
        }
    }
}
