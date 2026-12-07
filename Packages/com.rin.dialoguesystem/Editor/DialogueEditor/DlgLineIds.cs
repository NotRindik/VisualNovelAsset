using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using DIALOGUE.Lang;
using UnityEditor;
using UnityEngine;

namespace DIALOGUE.EditorTools
{
    public static class DlgLineIds
    {
        private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
        private const int IdLength = 5;
        private static readonly Regex TagPattern = new Regex(@"@([A-Za-z0-9_]+)");
        private static readonly System.Random Random = new System.Random();

        public static bool TryAssign(string text, bool isHeader, HashSet<string> taken, out string result, out int added)
            => TryAssign(text, isHeader, taken, out result, out added, out _);

        public static bool TryAssign(string text, bool isHeader, HashSet<string> taken, out string result, out int added, out List<(int offset, int length)> inserted)
        {
            result = text;
            added = 0;
            inserted = new List<(int offset, int length)>();

            List<Stmt> statements;
            try
            {
                statements = isHeader ? Parser.ParseImportFile(text) : Parser.ParseSource(text);
            }
            catch (Exception)
            {
                return false;
            }

            var missing = new List<LineTags>();
            CollectMissing(statements, missing);
            if (missing.Count == 0)
                return true;

            var lineStarts = LineStarts(text);
            var inserts = new List<(int offset, string id)>();
            foreach (LineTags tags in missing)
            {
                if (tags.EndLine <= 0 || tags.EndLine > lineStarts.Count)
                    continue;
                int offset = Math.Min(text.Length, lineStarts[tags.EndLine - 1] + tags.EndColumn - 1);
                inserts.Add((offset, NewId(taken)));
            }

            inserts.Sort((a, b) => b.offset.CompareTo(a.offset));
            var sb = new StringBuilder(text);
            foreach (var (offset, id) in inserts)
            {
                sb.Insert(offset, " @" + id);
                inserted.Add((offset, id.Length + 2));
            }

            result = sb.ToString();
            added = inserts.Count;
            return true;
        }

        public static int MapIndex(int index, List<(int offset, int length)> inserted)
        {
            int shift = 0;
            foreach (var (offset, length) in inserted)
                if (offset < index)
                    shift += length;
            return index + shift;
        }

        public static HashSet<string> ProjectIds(string skipPath = null)
        {
            var ids = new HashSet<string>();
            foreach (string path in DialogueFiles())
            {
                if (skipPath != null && SamePath(path, skipPath))
                    continue;
                foreach (Match match in TagPattern.Matches(File.ReadAllText(path)))
                    ids.Add(match.Groups[1].Value);
            }
            return ids;
        }

        public static void AddIds(string text, HashSet<string> target)
        {
            foreach (Match match in TagPattern.Matches(text))
                target.Add(match.Groups[1].Value);
        }

        [MenuItem("Tools/Dialogue/Assign Line IDs In All Files")]
        private static void AssignInAllFiles()
        {
            var taken = ProjectIds();
            int files = 0, lines = 0;
            var failed = new List<string>();

            foreach (string path in DialogueFiles())
            {
                string raw = File.ReadAllText(path);
                bool crlf = raw.Contains("\r\n");
                string text = crlf ? raw.Replace("\r\n", "\n") : raw;

                if (!TryAssign(text, IsHeaderPath(path), taken, out string result, out int added))
                {
                    failed.Add(path);
                    continue;
                }

                if (added == 0)
                    continue;

                File.WriteAllText(path, crlf ? result.Replace("\n", "\r\n") : result, new UTF8Encoding(false));
                files++;
                lines += added;
            }

            AssetDatabase.Refresh();
            Debug.Log($"Dialogue line IDs: {lines} new ids in {files} files.");
            foreach (string path in failed)
                Debug.LogWarning($"Dialogue line IDs: '{path}' has errors and was skipped.");
        }

        public static bool IsHeaderPath(string path) => path.EndsWith(".dlgh", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> DialogueFiles()
        {
            foreach (string path in Directory.EnumerateFiles("Assets", "*.*", SearchOption.AllDirectories))
                if (path.EndsWith(".dlg", StringComparison.OrdinalIgnoreCase) || IsHeaderPath(path))
                    yield return path.Replace('\\', '/');
        }

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        private static string NewId(HashSet<string> taken)
        {
            while (true)
            {
                var chars = new char[IdLength];
                bool hasDigit = false;
                for (int i = 0; i < IdLength; i++)
                {
                    chars[i] = Alphabet[Random.Next(i == 0 ? 24 : Alphabet.Length)];
                    hasDigit |= char.IsDigit(chars[i]);
                }

                string id = new string(chars);
                if (!hasDigit || Parser.KnownFlags.Contains(id) || !taken.Add(id))
                    continue;
                return id;
            }
        }

        private static List<int> LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n')
                    starts.Add(i + 1);
            return starts;
        }

        private static void CollectMissing(List<Stmt> block, List<LineTags> missing)
        {
            if (block == null)
                return;

            foreach (Stmt stmt in block)
            {
                switch (stmt)
                {
                    case DialogueStmt line:
                        if (line.Tags.Id == null)
                            missing.Add(line.Tags);
                        break;
                    case ChoiceStmt choice:
                        if (choice.TitleTags.Id == null && IsText(choice.Title))
                            missing.Add(choice.TitleTags);
                        foreach (ChoiceOption option in choice.Options)
                        {
                            if (option.Tags.Id == null && IsText(option.Title))
                                missing.Add(option.Tags);
                            CollectMissing(option.Block, missing);
                        }
                        break;
                    case IfStmt branch:
                        CollectMissing(branch.ThenBlock, missing);
                        CollectMissing(branch.ElseBlock, missing);
                        break;
                    case WhileStmt loop:
                        CollectMissing(loop.Body, missing);
                        break;
                    case FuncDeclStmt func:
                        CollectMissing(func.Body, missing);
                        break;
                    case RandomStmt random:
                        foreach (RandomOption option in random.Options)
                            CollectMissing(option.Block, missing);
                        break;
                }
            }
        }

        private static bool IsText(Expr expr) => expr is InterpolatedStringExpr text && text.Parts.Count > 0;
    }
}
