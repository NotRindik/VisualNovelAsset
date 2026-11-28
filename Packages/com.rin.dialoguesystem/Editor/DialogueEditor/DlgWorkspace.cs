using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using COMMANDS;
using UnityEditor;
using UnityEngine;

namespace DIALOGUE.EditorTools
{
    internal static class DlgWorkspace
    {
        public const string DialogueExtension = ".dlg";
        public const string HeaderExtension = ".dlgh";

        private static List<string> commandNames;
        private static List<string> dialogueFiles;
        private static Dictionary<string, string> headersByImportPath;

        public static event Action changed;

        [InitializeOnLoadMethod]
        private static void Hook()
        {
            EditorApplication.projectChanged += Invalidate;
        }

        public static void Invalidate()
        {
            dialogueFiles = null;
            headersByImportPath = null;
            changed?.Invoke();
        }

        public static bool IsDialogueFile(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return false;

            string ext = Path.GetExtension(assetPath).ToLowerInvariant();
            return ext == DialogueExtension || ext == HeaderExtension;
        }

        public static bool IsHeader(string assetPath) =>
            !string.IsNullOrEmpty(assetPath) && Path.GetExtension(assetPath).ToLowerInvariant() == HeaderExtension;

        public static IReadOnlyList<string> DialogueFiles
        {
            get
            {
                if (dialogueFiles == null)
                {
                    dialogueFiles = AssetDatabase.FindAssets("t:TextAsset", new[] { "Assets" })
                        .Select(AssetDatabase.GUIDToAssetPath)
                        .Where(IsDialogueFile)
                        .Distinct()
                        .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                return dialogueFiles;
            }
        }

        private static string HeadersRoot => "Resources/" + FilePaths.resources_dialogueHeadersFile;

        private static Dictionary<string, string> HeadersByImportPath
        {
            get
            {
                if (headersByImportPath == null)
                {
                    headersByImportPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string path in DialogueFiles)
                    {
                        if (!IsHeader(path))
                            continue;

                        int index = path.IndexOf(HeadersRoot, StringComparison.OrdinalIgnoreCase);
                        if (index < 0)
                            continue;

                        string importPath = path.Substring(index + HeadersRoot.Length);
                        if (!headersByImportPath.ContainsKey(importPath))
                            headersByImportPath[importPath] = path;
                    }
                }
                return headersByImportPath;
            }
        }

        public static IEnumerable<string> HeaderImportPaths => HeadersByImportPath.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);

        public static string ResolveImport(string importPath)
        {
            if (string.IsNullOrEmpty(importPath))
                return null;

            return HeadersByImportPath.TryGetValue(importPath.Replace('\\', '/'), out string assetPath) ? assetPath : null;
        }

        public static string ReadText(string assetPath)
        {
            try
            {
                return File.ReadAllText(assetPath).Replace("\r\n", "\n");
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static IReadOnlyList<string> CommandNames
        {
            get
            {
                if (commandNames == null)
                    commandNames = CollectCommandNames();
                return commandNames;
            }
        }

        private static List<string> CollectCommandNames()
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            bool loggerWasEnabled = Debug.unityLogger.logEnabled;
            Debug.unityLogger.logEnabled = false;

            try
            {
                foreach (Type type in TypeCache.GetTypesDerivedFrom<CMD_DatabaseExtension>())
                {
                    if (type.IsAbstract && type.IsSealed)
                        continue;

                    MethodInfo extend = type.GetMethod("Extend", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    if (extend == null)
                        continue;

                    var database = new CommandDatabase();
                    try
                    {
                        extend.Invoke(null, new object[] { database });
                    }
                    catch (Exception)
                    {
                    }

                    foreach (string name in database.GetCommandNames())
                        names.Add(name);
                }
            }
            finally
            {
                Debug.unityLogger.logEnabled = loggerWasEnabled;
            }

            return names.ToList();
        }
    }
}
