using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.ShortcutManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DIALOGUE.EditorTools
{
    internal class DlgEditorWindow : EditorWindow
    {
        private const string WindowTitle = "Dialogue Editor";
        private const string StyleSheetName = "DlgEditor";
        private const int AnalysisDelayMs = 300;

        [SerializeField] private string currentPath;
        [SerializeField] private string buffer;
        [SerializeField] private string savedText;
        [SerializeField] private bool usesCrlf;
        [SerializeField] private string searchFilter = string.Empty;

        private DateTime lastWriteTime;
        private DlgCodeEditor editor;
        private ListView fileList;
        private ListView problemList;
        private Label pathLabel;
        private Label caretLabel;
        private Label summaryLabel;
        private Label zoomLabel;
        private Label emptyHint;
        private Label problemsHeader;
        private readonly List<string> visibleFiles = new List<string>();
        private readonly List<DlgDiagnostic> problems = new List<DlgDiagnostic>();
        private IVisualElementScheduledItem analysisJob;

        private bool hasFile => !string.IsNullOrEmpty(currentPath);
        private bool isDirty => hasFile && editor != null && editor.text != savedText;

        [MenuItem("Window/Dialogue System/Dialogue Editor")]
        public static DlgEditorWindow Open()
        {
            var window = GetWindow<DlgEditorWindow>();
            window.titleContent = new GUIContent(WindowTitle);
            window.minSize = new Vector2(600, 300);
            window.Show();
            return window;
        }

        [OnOpenAsset]
        private static bool OnOpenAsset(EntityId entityId, int line)
        {
            string path = AssetDatabase.GetAssetPath(entityId);
            if (!DlgWorkspace.IsDialogueFile(path))
                return false;

            DlgEditorWindow window = Open();
            window.OpenFile(path);
            if (line > 0)
                window.editor.GoTo(line, 1);
            return true;
        }

        [Shortcut("Dialogue Editor/Save", typeof(DlgEditorWindow), KeyCode.S, ShortcutModifiers.Action)]
        private static void SaveShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window && window.editor != null)
                window.editor.RequestSave();
        }

        [Shortcut("Dialogue Editor/Zoom In", typeof(DlgEditorWindow), KeyCode.Equals, ShortcutModifiers.Action)]
        private static void ZoomInShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window)
                window.editor?.ZoomIn();
        }

        [Shortcut("Dialogue Editor/Zoom In (Numpad)", typeof(DlgEditorWindow), KeyCode.KeypadPlus, ShortcutModifiers.Action)]
        private static void ZoomInNumpadShortcut(ShortcutArguments args) => ZoomInShortcut(args);

        [Shortcut("Dialogue Editor/Zoom Out", typeof(DlgEditorWindow), KeyCode.Minus, ShortcutModifiers.Action)]
        private static void ZoomOutShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window)
                window.editor?.ZoomOut();
        }

        [Shortcut("Dialogue Editor/Zoom Out (Numpad)", typeof(DlgEditorWindow), KeyCode.KeypadMinus, ShortcutModifiers.Action)]
        private static void ZoomOutNumpadShortcut(ShortcutArguments args) => ZoomOutShortcut(args);

        [Shortcut("Dialogue Editor/Reset Zoom", typeof(DlgEditorWindow), KeyCode.Alpha0, ShortcutModifiers.Action)]
        private static void ResetZoomShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window)
                window.editor?.ResetZoom();
        }

        [Shortcut("Dialogue Editor/Undo", typeof(DlgEditorWindow), KeyCode.Z, ShortcutModifiers.Action)]
        private static void UndoShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window && window.editor != null && window.editor.hasFieldFocus)
                window.editor.Undo();
            else
                Undo.PerformUndo();
        }

        [Shortcut("Dialogue Editor/Redo", typeof(DlgEditorWindow), KeyCode.Y, ShortcutModifiers.Action)]
        private static void RedoShortcut(ShortcutArguments args)
        {
            if (args.context is DlgEditorWindow window && window.editor != null && window.editor.hasFieldFocus)
                window.editor.Redo();
            else
                Undo.PerformRedo();
        }

        private void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.AddToClassList("dlg-root");
            root.AddToClassList(DlgTheme.isDark ? "dlg--dark" : "dlg--light");

            StyleSheet sheet = LoadStyleSheet();
            if (sheet != null)
                root.styleSheets.Add(sheet);

            root.Add(BuildToolbar());

            var split = new TwoPaneSplitView(0, 220, TwoPaneSplitViewOrientation.Horizontal);
            split.AddToClassList("dlg-split");
            split.Add(BuildFilePanel());

            var rightSplit = new TwoPaneSplitView(1, 140, TwoPaneSplitViewOrientation.Vertical);
            rightSplit.Add(BuildEditorPanel());
            rightSplit.Add(BuildProblemsPanel());
            split.Add(rightSplit);
            root.Add(split);

            root.Add(BuildStatusBar());

            analysisJob = root.schedule.Execute(RunAnalysis);
            analysisJob.Pause();

            DlgWorkspace.changed -= RefreshFileList;
            DlgWorkspace.changed += RefreshFileList;
            RefreshFileList();
            RestoreState();
        }

        private void OnDisable()
        {
            DlgWorkspace.changed -= RefreshFileList;
        }

        private void OnFocus()
        {
            if (!hasFile || editor == null || isDirty || !File.Exists(currentPath))
                return;

            if (File.GetLastWriteTimeUtc(currentPath) != lastWriteTime)
                LoadFromDisk(currentPath);
        }

        private static StyleSheet LoadStyleSheet()
        {
            var packaged = AssetDatabase.LoadAssetAtPath<StyleSheet>($"Packages/com.rin.dialoguesystem/Editor/DialogueEditor/{StyleSheetName}.uss");
            if (packaged != null)
                return packaged;

            foreach (string guid in AssetDatabase.FindAssets($"{StyleSheetName} t:StyleSheet", new[] { "Assets", "Packages" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == StyleSheetName)
                    return AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            }
            return null;
        }

        private VisualElement BuildToolbar()
        {
            var toolbar = new Toolbar();

            var fileMenu = new ToolbarMenu { text = "File" };
            fileMenu.menu.AppendAction("New Dialogue (.dlg)...", _ => CreateNewFile(false));
            fileMenu.menu.AppendAction("New Header (.dlgh)...", _ => CreateNewFile(true));
            fileMenu.menu.AppendSeparator();
            fileMenu.menu.AppendAction("Save", _ => Save(), _ => hasFile ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            fileMenu.menu.AppendAction("Reload From Disk", _ => ReloadWithPrompt(), _ => hasFile ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            fileMenu.menu.AppendAction("Show In Project", _ => PingCurrent(), _ => hasFile ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            toolbar.Add(fileMenu);

            toolbar.Add(new ToolbarButton(Save) { text = "Save" });
            toolbar.Add(new ToolbarButton(() => { DlgWorkspace.Invalidate(); RunAnalysis(); }) { text = "Refresh", tooltip = "Rescan dialogue files, headers and commands" });

            pathLabel = new Label();
            pathLabel.AddToClassList("dlg-toolbar-path");
            toolbar.Add(pathLabel);

            return toolbar;
        }

        private VisualElement BuildFilePanel()
        {
            var panel = new VisualElement();
            panel.AddToClassList("dlg-files");

            var search = new ToolbarSearchField();
            search.AddToClassList("dlg-files__search");
            search.SetValueWithoutNotify(searchFilter);
            search.RegisterValueChangedCallback(evt =>
            {
                searchFilter = evt.newValue ?? string.Empty;
                RefreshFileList();
            });
            panel.Add(search);

            fileList = new ListView(visibleFiles, 22, MakeFileItem, BindFileItem)
            {
                selectionType = SelectionType.Single
            };
            fileList.AddToClassList("dlg-files__list");
            fileList.selectionChanged += selection =>
            {
                string path = selection.OfType<string>().FirstOrDefault();
                if (path != null && path != currentPath)
                    OpenFile(path);
            };
            panel.Add(fileList);

            return panel;
        }

        private static VisualElement MakeFileItem()
        {
            var row = new VisualElement();
            row.AddToClassList("dlg-file");
            var name = new Label();
            name.AddToClassList("dlg-file__name");
            var folder = new Label();
            folder.AddToClassList("dlg-file__folder");
            row.Add(name);
            row.Add(folder);
            return row;
        }

        private void BindFileItem(VisualElement element, int index)
        {
            string path = visibleFiles[index];
            element.Q<Label>(className: "dlg-file__name").text = Path.GetFileName(path);
            element.Q<Label>(className: "dlg-file__folder").text = Path.GetDirectoryName(path)?.Replace('\\', '/');
            element.tooltip = path;
            element.EnableInClassList("dlg-file--header", DlgWorkspace.IsHeader(path));
        }

        private VisualElement BuildEditorPanel()
        {
            var panel = new VisualElement();
            panel.AddToClassList("dlg-editor-panel");

            editor = new DlgCodeEditor();
            editor.textChanged += OnEditorTextChanged;
            editor.caretMoved += (line, column) => caretLabel.text = $"Ln {line}, Col {column}";
            editor.saveRequested += Save;
            editor.zoomChanged += percent => UpdateZoomLabel();
            panel.Add(editor);

            emptyHint = new Label("Open a .dlg / .dlgh file from the list on the left, double-click one in the Project window, or create a new one via File.");
            emptyHint.AddToClassList("dlg-empty-hint");
            panel.Add(emptyHint);

            return panel;
        }

        private VisualElement BuildProblemsPanel()
        {
            var panel = new VisualElement();
            panel.AddToClassList("dlg-problems");

            problemsHeader = new Label("Problems");
            problemsHeader.AddToClassList("dlg-problems__header");
            panel.Add(problemsHeader);

            problemList = new ListView(problems, 20, () =>
            {
                var label = new Label();
                label.AddToClassList("dlg-problem");
                label.enableRichText = true;
                return label;
            }, (element, index) =>
            {
                DlgDiagnostic d = problems[index];
                string severity = d.Severity.ToString().ToLowerInvariant();
                ((Label)element).text =
                    $"<color={DlgTheme.Severity(d.Severity)}>● {severity}</color>  Ln {d.Line}, Col {d.Column}   <noparse>{d.Message.Replace("</noparse>", "")}</noparse>";
            })
            {
                selectionType = SelectionType.Single
            };
            problemList.AddToClassList("dlg-problems__list");
            problemList.selectionChanged += selection =>
            {
                DlgDiagnostic d = selection.OfType<DlgDiagnostic>().FirstOrDefault();
                if (d == null)
                    return;
                editor.GoTo(d.Line, d.Column);
                problemList.schedule.Execute(() => problemList.ClearSelection());
            };
            panel.Add(problemList);

            return panel;
        }

        private VisualElement BuildStatusBar()
        {
            var bar = new VisualElement();
            bar.AddToClassList("dlg-status");

            caretLabel = new Label("Ln 1, Col 1");
            caretLabel.AddToClassList("dlg-status__item");
            bar.Add(caretLabel);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            bar.Add(spacer);

            summaryLabel = new Label();
            summaryLabel.AddToClassList("dlg-status__item");
            summaryLabel.enableRichText = true;
            bar.Add(summaryLabel);

            zoomLabel = new Label();
            zoomLabel.AddToClassList("dlg-status__item");
            zoomLabel.AddToClassList("dlg-status__zoom");
            zoomLabel.tooltip = "Ctrl + Mouse Wheel or Ctrl +/- to zoom. Click to reset.";
            zoomLabel.RegisterCallback<ClickEvent>(_ => editor?.ResetZoom());
            bar.Add(zoomLabel);
            UpdateZoomLabel();

            var hint = new Label("Ctrl+Space: complete · Ctrl+/: comment · Ctrl+Wheel: zoom");
            hint.AddToClassList("dlg-status__item");
            hint.AddToClassList("dlg-status__hint");
            bar.Add(hint);

            return bar;
        }

        private void UpdateZoomLabel()
        {
            if (zoomLabel != null && editor != null)
                zoomLabel.text = $"{Mathf.RoundToInt(editor.zoomPercent)}%";
        }

        private void RestoreState()
        {
            if (hasFile && File.Exists(currentPath))
            {
                editor.ownerPath = currentPath;
                string disk = ReadDisk(currentPath);
                if (buffer != null && savedText != null && (disk == savedText || buffer != savedText))
                {
                    editor.SetText(buffer);
                    if (disk == savedText)
                        lastWriteTime = File.GetLastWriteTimeUtc(currentPath);
                }
                else
                {
                    LoadFromDisk(currentPath);
                }
            }
            else
            {
                currentPath = null;
                editor.SetText(string.Empty);
            }

            UpdateChrome();
            RunAnalysis();
        }

        private void RefreshFileList()
        {
            if (fileList == null)
                return;

            visibleFiles.Clear();
            foreach (string path in DlgWorkspace.DialogueFiles)
            {
                if (string.IsNullOrEmpty(searchFilter) || path.IndexOf(searchFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                    visibleFiles.Add(path);
            }

            fileList.RefreshItems();
            SyncFileSelection();
        }

        private void SyncFileSelection()
        {
            int index = hasFile ? visibleFiles.IndexOf(currentPath) : -1;
            if (index >= 0)
                fileList.SetSelectionWithoutNotify(new[] { index });
            else
                fileList.ClearSelection();
        }

        public void OpenFile(string path)
        {
            if (path == currentPath && hasFile)
                return;

            if (!ConfirmDiscardOrSave())
            {
                SyncFileSelection();
                return;
            }

            LoadFromDisk(path);
        }

        private void LoadFromDisk(string path)
        {
            string raw;
            try
            {
                raw = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                Debug.LogError($"Dialogue Editor: can't read '{path}': {ex.Message}");
                return;
            }

            usesCrlf = raw.Contains("\r\n");
            string text = raw.Replace("\r\n", "\n");

            currentPath = path;
            savedText = text;
            buffer = text;
            lastWriteTime = File.GetLastWriteTimeUtc(path);

            editor.ownerPath = path;
            editor.SetText(text);
            editor.FocusCode();

            SyncFileSelection();
            UpdateChrome();
            RunAnalysis();
        }

        private bool ConfirmDiscardOrSave()
        {
            if (!isDirty)
                return true;

            int choice = EditorUtility.DisplayDialogComplex(
                WindowTitle,
                $"Save changes to '{Path.GetFileName(currentPath)}'?",
                "Save", "Cancel", "Don't Save");

            switch (choice)
            {
                case 0: Save(); return true;
                case 2: return true;
                default: return false;
            }
        }

        private void ReloadWithPrompt()
        {
            if (!hasFile)
                return;

            if (isDirty && !EditorUtility.DisplayDialog(WindowTitle, "Discard unsaved changes and reload the file from disk?", "Reload", "Cancel"))
                return;

            LoadFromDisk(currentPath);
        }

        private void Save()
        {
            if (!hasFile || editor == null)
                return;

            string disk = File.Exists(currentPath) ? ReadDisk(currentPath) : null;
            if (disk != null && savedText != null && disk != savedText)
            {
                int choice = EditorUtility.DisplayDialogComplex(
                    WindowTitle,
                    $"'{Path.GetFileName(currentPath)}' was changed outside the Dialogue Editor. Overwrite it with your version?",
                    "Overwrite", "Cancel", "Reload From Disk");

                if (choice == 1)
                    return;

                if (choice == 2)
                {
                    LoadFromDisk(currentPath);
                    return;
                }
            }

            AssignLineIds();
            string text = editor.text;
            string output = usesCrlf ? text.Replace("\n", "\r\n") : text;

            try
            {
                File.WriteAllText(currentPath, output, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Debug.LogError($"Dialogue Editor: can't save '{currentPath}': {ex.Message}");
                return;
            }

            savedText = text;
            buffer = text;
            lastWriteTime = File.GetLastWriteTimeUtc(currentPath);
            AssetDatabase.ImportAsset(currentPath);
            UpdateChrome();
        }

        private static string ReadDisk(string path)
        {
            try
            {
                return File.ReadAllText(path).Replace("\r\n", "\n");
            }
            catch (IOException)
            {
                return null;
            }
        }

        private void AssignLineIds()
        {
            var taken = DlgLineIds.ProjectIds(currentPath);
            DlgLineIds.AddIds(editor.text, taken);
            if (DlgLineIds.TryAssign(editor.text, DlgLineIds.IsHeaderPath(currentPath), taken, out string result, out int added, out var inserted) && added > 0)
                editor.ApplyEdit(result, index => DlgLineIds.MapIndex(index, inserted));
        }

        public override void SaveChanges()
        {
            Save();
            base.SaveChanges();
        }

        private void CreateNewFile(bool header)
        {
            if (!ConfirmDiscardOrSave())
                return;

            string extension = header ? "dlgh" : "dlg";
            string path = EditorUtility.SaveFilePanelInProject(
                header ? "New Dialogue Header" : "New Dialogue",
                header ? "NewHeader" : "NewDialogue",
                extension,
                header ? "Headers are imported with: import \"name.dlgh\"" : "Choose where to create the dialogue file",
                DefaultFolder(header));

            if (string.IsNullOrEmpty(path))
                return;

            File.WriteAllText(path, string.Empty, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path);
            DlgWorkspace.Invalidate();
            LoadFromDisk(path);
        }

        private static string DefaultFolder(bool header)
        {
            string marker = header ? "Resources/" + FilePaths.resources_dialogueHeadersFile : "Resources/" + FilePaths.resources_dialogueFile;
            foreach (string path in DlgWorkspace.DialogueFiles)
            {
                int index = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                    return path.Substring(0, index + marker.Length).TrimEnd('/');
            }
            return "Assets";
        }

        private void PingCurrent()
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(currentPath);
            if (asset != null)
                EditorGUIUtility.PingObject(asset);
        }

        private void OnEditorTextChanged(string text)
        {
            if (hasFile)
                buffer = text;

            UpdateChrome();
            analysisJob?.ExecuteLater(AnalysisDelayMs);
        }

        private void UpdateChrome()
        {
            bool dirty = isDirty;
            hasUnsavedChanges = dirty;
            saveChangesMessage = hasFile ? $"Save changes to '{Path.GetFileName(currentPath)}'?" : string.Empty;

            string name = hasFile ? Path.GetFileName(currentPath) : null;
            titleContent = new GUIContent(name == null ? WindowTitle : (dirty ? name + " *" : name));

            if (pathLabel != null)
                pathLabel.text = hasFile ? currentPath + (dirty ? "  (modified)" : string.Empty) : "No file open";

            if (emptyHint != null)
                emptyHint.style.display = hasFile ? DisplayStyle.None : DisplayStyle.Flex;

            editor?.SetEditable(hasFile);
        }

        private void RunAnalysis()
        {
            if (editor == null)
                return;

            problems.Clear();

            if (hasFile)
            {
                string text = editor.text;
                DlgSymbols symbols = DlgAnalyzer.CollectSymbols(text, currentPath);
                problems.AddRange(DlgAnalyzer.Analyze(text, currentPath, symbols)
                    .OrderBy(d => d.Line).ThenBy(d => d.Column).ThenBy(d => d.Severity));
            }

            editor.SetDiagnostics(problems.ToList());
            problemList?.RefreshItems();

            int errors = problems.Count(d => d.Severity == DlgSeverity.Error);
            int warnings = problems.Count(d => d.Severity == DlgSeverity.Warning);
            int infos = problems.Count(d => d.Severity == DlgSeverity.Info);

            if (problemsHeader != null)
                problemsHeader.text = problems.Count == 0 ? "Problems" : $"Problems ({problems.Count})";

            if (summaryLabel != null)
            {
                summaryLabel.text = !hasFile ? string.Empty :
                    problems.Count == 0 ? "No problems" :
                    $"<color={DlgTheme.Severity(DlgSeverity.Error)}>{errors} error(s)</color>  " +
                    $"<color={DlgTheme.Severity(DlgSeverity.Warning)}>{warnings} warning(s)</color>  " +
                    $"<color={DlgTheme.Severity(DlgSeverity.Info)}>{infos} info</color>";
            }
        }
    }
}
