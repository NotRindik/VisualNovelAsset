using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;
using UITextElement = UnityEngine.UIElements.TextElement;

namespace DIALOGUE.EditorTools
{
    internal class DlgCodeEditor : VisualElement
    {
        private const int IndentSize = 4;
        public const float DefaultFontSize = 13f;
        private const float MinFontSize = 7f;
        private const float MaxFontSize = 40f;
        private const string FontSizePrefKey = "Rin.DialogueEditor.FontSize";
        private const double UndoMergeSeconds = 1.0;
        private const double ShortcutDedupeSeconds = 0.15;
        private const int MaxUndo = 500;

        private struct EditState
        {
            public string Text;
            public int Cursor;
            public int Select;
        }

        private static Font codeFont;

        private const float ScrollerSize = 13f;

        private readonly Scroller verticalScroller;
        private readonly Scroller horizontalScroller;
        private Vector2 scrollOffset;
        private readonly VisualElement row;
        private readonly Label gutter;
        private readonly VisualElement codeArea;
        private readonly VisualElement markerLayer;
        private readonly VisualElement currentLineMarker;
        private readonly Label highlight;
        private readonly TextField field;
        private readonly DlgCompletionPopup popup;
        private readonly List<VisualElement> markerPool = new List<VisualElement>();

        private readonly List<EditState> undoStack = new List<EditState>();
        private readonly List<EditState> redoStack = new List<EditState>();
        private readonly HashSet<char> swallowChars = new HashSet<char>();

        private IReadOnlyList<DlgDiagnostic> diagnostics = Array.Empty<DlgDiagnostic>();
        private DlgCompletionResult completion;
        private float fontSize = DefaultFontSize;
        private float lineHeight = DefaultFontSize * 1.3f;
        private float charWidth = DefaultFontSize * 0.6f;
        private UITextElement innerText;
        private ScrollView innerScroll;
        private int lastCursor;
        private int lastSelect;
        private double lastEditTime;
        private bool lastEditWasTyping;
        private string lastShortcut;
        private double lastShortcutTime;

        public string ownerPath { get; set; }
        public string text => field.value;
        public bool hasFieldFocus => focusController != null && focusController.focusedElement == field;

        public event Action<string> textChanged;
        public event Action<int, int> caretMoved;
        public event Action saveRequested;
        public event Action<float> zoomChanged;

        public float zoomPercent => fontSize / DefaultFontSize * 100f;

        public DlgCodeEditor()
        {
            AddToClassList("dlg-editor");

            row = new VisualElement();
            row.AddToClassList("dlg-row");

            gutter = new Label();
            gutter.AddToClassList("dlg-gutter");
            gutter.enableRichText = true;
            gutter.pickingMode = PickingMode.Ignore;

            codeArea = new VisualElement();
            codeArea.AddToClassList("dlg-code-area");

            markerLayer = new VisualElement();
            markerLayer.AddToClassList("dlg-marker-layer");
            markerLayer.pickingMode = PickingMode.Ignore;

            currentLineMarker = new VisualElement();
            currentLineMarker.AddToClassList("dlg-line-marker");
            currentLineMarker.AddToClassList("dlg-line-marker--current");
            currentLineMarker.pickingMode = PickingMode.Ignore;
            markerLayer.Add(currentLineMarker);

            highlight = new Label();
            highlight.AddToClassList("dlg-highlight");
            highlight.enableRichText = true;
            highlight.pickingMode = PickingMode.Ignore;

            field = new TextField { multiline = true };
            field.AddToClassList("dlg-field");
            field.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            field.textSelection.selectAllOnFocus = false;
            field.textSelection.selectAllOnMouseUp = false;

            codeArea.Add(markerLayer);
            codeArea.Add(highlight);
            codeArea.Add(field);
            row.Add(gutter);
            row.Add(codeArea);
            Add(row);

            verticalScroller = new Scroller(0, 0, v => SetScrollOffset(new Vector2(scrollOffset.x, v)), SliderDirection.Vertical);
            verticalScroller.AddToClassList("dlg-scroller");
            verticalScroller.AddToClassList("dlg-scroller--vertical");
            Add(verticalScroller);

            horizontalScroller = new Scroller(0, 0, v => SetScrollOffset(new Vector2(v, scrollOffset.y)), SliderDirection.Horizontal);
            horizontalScroller.AddToClassList("dlg-scroller");
            horizontalScroller.AddToClassList("dlg-scroller--horizontal");
            Add(horizontalScroller);

            verticalScroller.style.display = DisplayStyle.None;
            horizontalScroller.style.display = DisplayStyle.None;

            popup = new DlgCompletionPopup();
            popup.accepted += AcceptCompletion;
            Add(popup);

            fontSize = Mathf.Clamp(EditorPrefs.GetFloat(FontSizePrefKey, DefaultFontSize), MinFontSize, MaxFontSize);
            ConfigureFieldInternals();
            ApplyFonts();

            field.RegisterValueChangedCallback(OnValueChanged);
            field.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationMoveEvent>(OnNavigationMove, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(_ => schedule.Execute(() =>
            {
                if (!hasFieldFocus)
                    popup.Hide();
            }).StartingIn(120));

            RegisterCallback<WheelEvent>(OnWheel, TrickleDown.TrickleDown);
            field.RegisterCallback<GeometryChangedEvent>(_ => schedule.Execute(SyncInnerTextSize));
            highlight.RegisterCallback<GeometryChangedEvent>(OnHighlightGeometryChanged);
            row.RegisterCallback<PointerDownEvent>(OnBackgroundPointerDown);
            row.RegisterCallback<GeometryChangedEvent>(_ => schedule.Execute(UpdateScrollers));
            RegisterCallback<GeometryChangedEvent>(_ => schedule.Execute(UpdateScrollers));
            schedule.Execute(PollCaret).Every(40);

            SetText(string.Empty);
        }

        private void ConfigureFieldInternals()
        {
            VisualElement input = field.Q(className: TextField.inputUssClassName);
            if (input != null)
                ResetBox(input, transparentBackground: true);

            innerText = input?.Q<UITextElement>();
            if (innerText != null)
            {
                ResetBox(innerText, transparentBackground: true);
                innerText.enableRichText = false;
                innerText.style.whiteSpace = WhiteSpace.Pre;
                innerText.style.unityTextAlign = TextAnchor.UpperLeft;
                innerText.style.color = new Color(0, 0, 0, 0);
            }

            innerScroll = field.Q<ScrollView>();
            if (innerScroll != null)
            {
                innerScroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;
                innerScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
                ResetBox(innerScroll, transparentBackground: true);
                ResetBox(innerScroll.contentContainer, transparentBackground: true);
                ResetBox(innerScroll.contentViewport, transparentBackground: true);
            }

            ResetBox(field, transparentBackground: true);
            ResetBox(highlight, transparentBackground: true);
        }

        private static void ResetBox(VisualElement element, bool transparentBackground)
        {
            element.style.paddingLeft = 0;
            element.style.paddingRight = 0;
            element.style.paddingTop = 0;
            element.style.paddingBottom = 0;
            element.style.marginLeft = 0;
            element.style.marginRight = 0;
            element.style.marginTop = 0;
            element.style.marginBottom = 0;
            element.style.borderLeftWidth = 0;
            element.style.borderRightWidth = 0;
            element.style.borderTopWidth = 0;
            element.style.borderBottomWidth = 0;
            if (transparentBackground)
                element.style.backgroundColor = new Color(0, 0, 0, 0);
        }

        private static Font CodeFont
        {
            get
            {
                if (codeFont == null)
                {
                    codeFont = Font.CreateDynamicFontFromOSFont(
                        new[] { "Consolas", "Cascadia Mono", "Menlo", "Monaco", "DejaVu Sans Mono", "Liberation Mono", "Courier New" },
                        (int)DefaultFontSize);
                    codeFont.hideFlags = HideFlags.HideAndDontSave;
                }
                return codeFont;
            }
        }

        private void ApplyFonts()
        {
            ApplyFont(gutter);
            ApplyFont(highlight);
            ApplyFont(field);
            if (innerText != null)
                ApplyFont(innerText);
        }

        private void ApplyFont(VisualElement element)
        {
            element.style.unityFontDefinition = FontDefinition.FromFont(CodeFont);
            element.style.fontSize = fontSize;
        }

        public void SetFontSize(float size)
        {
            size = Mathf.Clamp(Mathf.Round(size), MinFontSize, MaxFontSize);
            if (Mathf.Approximately(size, fontSize))
                return;

            float ratio = size / fontSize;
            fontSize = size;
            lineHeight *= ratio;
            charWidth *= ratio;
            EditorPrefs.SetFloat(FontSizePrefKey, fontSize);

            ApplyFonts();
            UpdateMarkers();
            UpdateCurrentLine();
            popup.Hide();
            zoomChanged?.Invoke(zoomPercent);
            schedule.Execute(EnsureCaretVisible).StartingIn(30);
        }

        public void ZoomIn() => RunShortcut("zoom-in", () => SetFontSize(fontSize + 1f));
        public void ZoomOut() => RunShortcut("zoom-out", () => SetFontSize(fontSize - 1f));
        public void ResetZoom() => RunShortcut("zoom-reset", () => SetFontSize(DefaultFontSize));

        private void OnWheel(WheelEvent evt)
        {
            if (evt.actionKey)
            {
                if (evt.delta.y < 0)
                    SetFontSize(fontSize + 1f);
                else if (evt.delta.y > 0)
                    SetFontSize(fontSize - 1f);

                evt.StopImmediatePropagation();
                return;
            }

            Vector2 delta = evt.shiftKey && Mathf.Approximately(evt.delta.x, 0f)
                ? new Vector2(evt.delta.y, 0f)
                : new Vector2(evt.delta.x, evt.delta.y);

            SetScrollOffset(scrollOffset + delta * lineHeight);
            evt.StopImmediatePropagation();
        }

        private static float Safe(float value) => float.IsNaN(value) ? 0f : value;

        private Vector2 ViewportSize => new Vector2(
            Mathf.Max(0f, Safe(layout.width) - (verticalScroller.style.display == DisplayStyle.Flex ? ScrollerSize : 0f)),
            Mathf.Max(0f, Safe(layout.height) - (horizontalScroller.style.display == DisplayStyle.Flex ? ScrollerSize : 0f)));

        private Vector2 MaxScroll
        {
            get
            {
                Vector2 viewport = ViewportSize;
                return new Vector2(Mathf.Max(0f, Safe(row.layout.width) - viewport.x), Mathf.Max(0f, Safe(row.layout.height) - viewport.y));
            }
        }

        private void SetScrollOffset(Vector2 offset)
        {
            Vector2 max = MaxScroll;
            offset.x = Mathf.Clamp(offset.x, 0f, max.x);
            offset.y = Mathf.Clamp(offset.y, 0f, max.y);
            scrollOffset = offset;

            row.style.translate = new Translate(new Length(-offset.x), new Length(-offset.y));
            verticalScroller.slider.SetValueWithoutNotify(offset.y);
            horizontalScroller.slider.SetValueWithoutNotify(offset.x);

            if (popup.isOpen)
                PositionPopup();
        }

        private void UpdateScrollers()
        {
            float contentWidth = row.layout.width;
            float contentHeight = row.layout.height;
            if (float.IsNaN(contentWidth) || float.IsNaN(contentHeight) || layout.width <= 0f || layout.height <= 0f)
                return;

            bool needVertical = contentHeight > layout.height + 0.5f;
            bool needHorizontal = contentWidth > layout.width - (needVertical ? ScrollerSize : 0f) + 0.5f;
            if (needHorizontal && !needVertical)
                needVertical = contentHeight > layout.height - ScrollerSize + 0.5f;

            verticalScroller.style.display = needVertical ? DisplayStyle.Flex : DisplayStyle.None;
            horizontalScroller.style.display = needHorizontal ? DisplayStyle.Flex : DisplayStyle.None;
            verticalScroller.style.bottom = needHorizontal ? ScrollerSize : 0f;
            horizontalScroller.style.right = needVertical ? ScrollerSize : 0f;

            Vector2 viewport = ViewportSize;
            Vector2 max = MaxScroll;

            verticalScroller.lowValue = 0f;
            verticalScroller.highValue = max.y;
            if (contentHeight > 0f)
                verticalScroller.Adjust(Mathf.Clamp01(viewport.y / contentHeight));

            horizontalScroller.lowValue = 0f;
            horizontalScroller.highValue = max.x;
            if (contentWidth > 0f)
                horizontalScroller.Adjust(Mathf.Clamp01(viewport.x / contentWidth));

            SetScrollOffset(scrollOffset);
        }

        private void SyncInnerTextSize()
        {
            if (innerText != null)
            {
                Rect fieldRect = field.layout;
                if (fieldRect.height > 0f && !float.IsNaN(fieldRect.height))
                    innerText.style.minHeight = fieldRect.height;
                if (fieldRect.width > 0f && !float.IsNaN(fieldRect.width))
                    innerText.style.minWidth = fieldRect.width;
            }

            ResetInnerScroll();
        }

        private void ResetInnerScroll()
        {
            if (innerScroll != null && innerScroll.scrollOffset != Vector2.zero)
                innerScroll.scrollOffset = Vector2.zero;
        }

        public void SetText(string value)
        {
            field.SetValueWithoutNotify(value ?? string.Empty);
            undoStack.Clear();
            redoStack.Clear();
            lastEditWasTyping = false;
            popup.Hide();
            SetSelection(0, 0);
            SetScrollOffset(Vector2.zero);
            AfterTextChanged();
        }

        public void ApplyEdit(string next, Func<int, int> mapIndex)
        {
            if (next == null || next == field.value)
                return;

            PushUndo(CurrentState());
            redoStack.Clear();
            lastEditWasTyping = false;
            popup.Hide();

            int cursor = mapIndex(field.cursorIndex);
            int select = mapIndex(field.selectIndex);
            field.SetValueWithoutNotify(next);
            SetSelection(cursor, select);
            AfterTextChanged();
        }

        public void SetEditable(bool editable)
        {
            field.isReadOnly = !editable;
            field.SetEnabled(editable);
        }

        public void FocusCode() => field.Focus();

        public void SetDiagnostics(IReadOnlyList<DlgDiagnostic> list)
        {
            diagnostics = list ?? Array.Empty<DlgDiagnostic>();
            RefreshGutter();
            UpdateMarkers();
        }

        public void GoTo(int line, int column)
        {
            int index = IndexOf(field.value, line, column);
            field.Focus();
            SetSelection(index, index);
            schedule.Execute(EnsureCaretVisible).StartingIn(20);
        }

        public void Undo() => RunShortcut("undo", UndoInternal);
        public void Redo() => RunShortcut("redo", RedoInternal);
        public void RequestSave() => RunShortcut("save", () => saveRequested?.Invoke());

        private void RunShortcut(string id, Action action)
        {
            double now = EditorApplication.timeSinceStartup;
            if (lastShortcut == id && now - lastShortcutTime < ShortcutDedupeSeconds)
                return;

            lastShortcut = id;
            lastShortcutTime = now;
            action();
        }

        private void OnValueChanged(ChangeEvent<string> evt)
        {
            string previous = evt.previousValue ?? string.Empty;
            string current = evt.newValue ?? string.Empty;

            int diffIndex = CommonPrefix(previous, current);
            bool typing = Math.Abs(current.Length - previous.Length) == 1 && CommonSuffix(previous, current, diffIndex) + diffIndex >= Math.Min(previous.Length, current.Length);
            bool inserted = typing && current.Length > previous.Length;

            double now = EditorApplication.timeSinceStartup;
            if (!(typing && lastEditWasTyping && now - lastEditTime < UndoMergeSeconds))
                PushUndo(new EditState { Text = previous, Cursor = lastCursor, Select = lastSelect });

            redoStack.Clear();
            lastEditTime = now;
            lastEditWasTyping = typing;

            AfterTextChanged();

            if (inserted)
            {
                char typed = current[diffIndex];
                if (DlgScanner.IsIdentChar(typed) || typed == '$')
                    schedule.Execute(() => UpdateCompletion(false));
                else if (typed == '"' && IsImportLine(current, diffIndex))
                    schedule.Execute(() => UpdateCompletion(true));
                else
                    popup.Hide();
            }
            else if (popup.isOpen)
            {
                schedule.Execute(() => UpdateCompletion(false));
            }
        }

        private static bool IsImportLine(string value, int index)
        {
            int start = LineStart(value, index);
            return value.Substring(start, index - start).TrimStart().StartsWith("import");
        }

        private void AfterTextChanged()
        {
            RefreshHighlight();
            RefreshGutter();
            UpdateMarkers();
            textChanged?.Invoke(field.value);
        }

        private void PushUndo(EditState state)
        {
            if (undoStack.Count > 0 && undoStack[undoStack.Count - 1].Text == state.Text)
                return;

            undoStack.Add(state);
            if (undoStack.Count > MaxUndo)
                undoStack.RemoveAt(0);
        }

        private EditState CurrentState() => new EditState { Text = field.value, Cursor = field.cursorIndex, Select = field.selectIndex };

        private void UndoInternal()
        {
            if (undoStack.Count == 0)
                return;

            redoStack.Add(CurrentState());
            EditState state = undoStack[undoStack.Count - 1];
            undoStack.RemoveAt(undoStack.Count - 1);
            ApplyState(state);
        }

        private void RedoInternal()
        {
            if (redoStack.Count == 0)
                return;

            undoStack.Add(CurrentState());
            EditState state = redoStack[redoStack.Count - 1];
            redoStack.RemoveAt(redoStack.Count - 1);
            ApplyState(state);
        }

        private void ApplyState(EditState state)
        {
            lastEditWasTyping = false;
            popup.Hide();
            field.SetValueWithoutNotify(state.Text);
            int length = state.Text.Length;
            SetSelection(Mathf.Clamp(state.Cursor, 0, length), Mathf.Clamp(state.Select, 0, length));
            AfterTextChanged();
        }

        private void Replace(int start, int end, string insert, int cursorAfter, int selectAfter = -1)
        {
            string value = field.value;
            start = Mathf.Clamp(start, 0, value.Length);
            end = Mathf.Clamp(end, start, value.Length);

            PushUndo(CurrentState());
            redoStack.Clear();
            lastEditWasTyping = false;

            string next = value.Substring(0, start) + insert + value.Substring(end);
            field.SetValueWithoutNotify(next);
            SetSelection(cursorAfter, selectAfter < 0 ? cursorAfter : selectAfter);
            AfterTextChanged();
        }

        private void SetSelection(int cursor, int select)
        {
            field.cursorIndex = cursor;
            field.selectIndex = select;
            schedule.Execute(() =>
            {
                int length = field.value.Length;
                field.cursorIndex = Mathf.Clamp(cursor, 0, length);
                field.selectIndex = Mathf.Clamp(select, 0, length);
            });
        }

        private void Swallow(EventBase evt, params char[] followUpChars)
        {
            foreach (char c in followUpChars)
                swallowChars.Add(c);

            evt.StopImmediatePropagation();
            field.focusController?.IgnoreEvent(evt);
        }

        private void OnNavigationMove(NavigationMoveEvent evt)
        {
            if (evt.direction == NavigationMoveEvent.Direction.Next || evt.direction == NavigationMoveEvent.Direction.Previous)
            {
                evt.StopImmediatePropagation();
                field.focusController?.IgnoreEvent(evt);
            }
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (field.isReadOnly)
                return;

            if (evt.keyCode == KeyCode.None)
            {
                if (evt.character == '\0')
                    return;

                if (swallowChars.Remove(evt.character))
                {
                    Swallow(evt);
                    return;
                }

                if (evt.character == '}' && TryDedentForClosingBrace())
                    Swallow(evt);

                return;
            }

            swallowChars.Clear();
            bool action = evt.actionKey;

            if (popup.isOpen)
            {
                switch (evt.keyCode)
                {
                    case KeyCode.UpArrow: popup.Move(-1); Swallow(evt); return;
                    case KeyCode.DownArrow: popup.Move(1); Swallow(evt); return;
                    case KeyCode.PageUp: popup.Move(-8); Swallow(evt); return;
                    case KeyCode.PageDown: popup.Move(8); Swallow(evt); return;
                    case KeyCode.Escape: popup.Hide(); Swallow(evt); return;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                    case KeyCode.Tab:
                        AcceptCompletion(popup.selectedItem);
                        Swallow(evt, '\n', '\r', '\t', '\u0003');
                        return;
                }
            }

            if (action)
            {
                switch (evt.keyCode)
                {
                    case KeyCode.Space: UpdateCompletion(true); Swallow(evt, ' '); return;
                    case KeyCode.S: RequestSave(); Swallow(evt, 's', 'S', '\u0013'); return;
                    case KeyCode.Z:
                        if (evt.shiftKey) Redo(); else Undo();
                        Swallow(evt, 'z', 'Z', '\u001a');
                        return;
                    case KeyCode.Y: Redo(); Swallow(evt, 'y', 'Y', '\u0019'); return;
                    case KeyCode.Slash: ToggleComment(); Swallow(evt, '/', '\u001f'); return;
                    case KeyCode.Equals:
                    case KeyCode.Plus:
                    case KeyCode.KeypadPlus:
                        ZoomIn();
                        Swallow(evt, '=', '+');
                        return;
                    case KeyCode.Minus:
                    case KeyCode.KeypadMinus:
                        ZoomOut();
                        Swallow(evt, '-', '_');
                        return;
                    case KeyCode.Alpha0:
                    case KeyCode.Keypad0:
                        ResetZoom();
                        Swallow(evt, '0', ')');
                        return;
                }
                return;
            }

            switch (evt.keyCode)
            {
                case KeyCode.Tab:
                    if (evt.shiftKey) Unindent(); else Indent();
                    Swallow(evt, '\t');
                    return;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    InsertNewline();
                    Swallow(evt, '\n', '\r', '\u0003');
                    return;
            }
        }

        private (int start, int end) SelectionRange()
        {
            int c = field.cursorIndex, s = field.selectIndex;
            return (Mathf.Min(c, s), Mathf.Max(c, s));
        }

        private void InsertNewline()
        {
            string value = field.value;
            (int a, int b) = SelectionRange();
            int lineStart = LineStart(value, a);
            string indent = LeadingWhitespace(value, lineStart, a);
            bool opensBlock = value.Substring(lineStart, a - lineStart).TrimEnd().EndsWith("{");

            int after = b;
            while (after < value.Length && (value[after] == ' ' || value[after] == '\t'))
                after++;
            bool closesNext = after < value.Length && value[after] == '}';

            string inner = indent + (opensBlock ? new string(' ', IndentSize) : string.Empty);
            if (opensBlock && closesNext)
            {
                string insert = "\n" + inner + "\n" + indent;
                Replace(a, after, insert, a + 1 + inner.Length);
                return;
            }

            Replace(a, b, "\n" + inner, a + 1 + inner.Length);
        }

        private bool TryDedentForClosingBrace()
        {
            string value = field.value;
            (int a, int b) = SelectionRange();
            if (a != b)
                return false;

            int lineStart = LineStart(value, a);
            string before = value.Substring(lineStart, a - lineStart);
            if (before.Length < IndentSize || before.Trim().Length != 0)
                return false;

            string newIndent = before.Substring(0, before.Length - IndentSize);
            Replace(lineStart, a, newIndent + "}", lineStart + newIndent.Length + 1);
            return true;
        }

        private void Indent()
        {
            string value = field.value;
            (int a, int b) = SelectionRange();

            if (a == b || value.IndexOf('\n', a, b - a) < 0)
            {
                int column = a - LineStart(value, a);
                string spaces = new string(' ', IndentSize - column % IndentSize);
                Replace(a, b, spaces, a + spaces.Length);
                return;
            }

            ModifyLines(a, b, line => new string(' ', IndentSize) + line);
        }

        private void Unindent()
        {
            (int a, int b) = SelectionRange();
            ModifyLines(a, b, line =>
            {
                int remove = 0;
                while (remove < IndentSize && remove < line.Length && line[remove] == ' ')
                    remove++;
                if (remove == 0 && line.Length > 0 && line[0] == '\t')
                    remove = 1;
                return line.Substring(remove);
            });
        }

        private void ToggleComment()
        {
            string value = field.value;
            (int a, int b) = SelectionRange();
            int first = LineStart(value, a);
            int last = LineEnd(value, b > a && value[b - 1] == '\n' ? b - 1 : b);
            string[] lines = value.Substring(first, last - first).Split('\n');

            bool allCommented = true;
            int minIndent = int.MaxValue;
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0)
                    continue;
                int indent = line.Length - line.TrimStart().Length;
                minIndent = Math.Min(minIndent, indent);
                if (!line.TrimStart().StartsWith("#"))
                    allCommented = false;
            }

            if (minIndent == int.MaxValue)
                return;

            ModifyLines(a, b, line =>
            {
                if (line.Trim().Length == 0)
                    return line;

                if (allCommented)
                {
                    int hash = line.IndexOf('#');
                    int removeCount = hash + 1 < line.Length && line[hash + 1] == ' ' ? 2 : 1;
                    return line.Remove(hash, removeCount);
                }

                return line.Insert(Math.Min(minIndent, line.Length), "# ");
            });
        }

        private void ModifyLines(int a, int b, Func<string, string> transform)
        {
            string value = field.value;
            int first = LineStart(value, a);
            int lastEnd = LineEnd(value, b > a && value[b - 1] == '\n' ? b - 1 : b);

            string[] lines = value.Substring(first, lastEnd - first).Split('\n');
            for (int i = 0; i < lines.Length; i++)
                lines[i] = transform(lines[i]);

            string replaced = string.Join("\n", lines);
            Replace(first, lastEnd, replaced, first + replaced.Length, first);
        }

        private void UpdateCompletion(bool explicitRequest)
        {
            if (field.isReadOnly || field.cursorIndex != field.selectIndex)
            {
                popup.Hide();
                return;
            }

            completion = DlgCompletion.Get(field.value, field.cursorIndex, ownerPath, explicitRequest);
            if (completion == null)
            {
                popup.Hide();
                return;
            }

            popup.Show(completion.Items);
            PositionPopup();
        }

        private void AcceptCompletion(DlgCompletionItem item)
        {
            if (completion == null || item == null)
            {
                popup.Hide();
                return;
            }

            string value = field.value;
            int lineStart = LineStart(value, completion.ReplaceStart);
            string indent = LeadingWhitespace(value, lineStart, completion.ReplaceStart);
            string insert = DlgCompletion.ExpandInsert(item, indent, out int caretOffset);

            int replaceEnd = Mathf.Min(completion.ReplaceEnd, value.Length);
            int paren = insert.IndexOf('(');
            if (paren > 0 && replaceEnd < value.Length && value[replaceEnd] == '(')
            {
                insert = insert.Substring(0, paren);
                caretOffset = insert.Length;
            }

            int start = completion.ReplaceStart;
            popup.Hide();
            completion = null;
            Replace(start, replaceEnd, insert, start + caretOffset);
            field.Focus();

            if (item.Retrigger)
                schedule.Execute(() => UpdateCompletion(true)).StartingIn(30);
        }

        private void PositionPopup()
        {
            if (completion == null)
                return;

            (int line, int column) = LineColumnVisual(field.value, completion.ReplaceStart);
            Vector2 local = new Vector2((column - 1) * charWidth, line * lineHeight);
            Vector2 point = codeArea.ChangeCoordinatesTo(this, local);

            float width = 420f;
            float height = popup.popupHeight;
            Rect bounds = layout;

            float x = Mathf.Clamp(point.x, 0, Mathf.Max(0, bounds.width - width));
            float y = point.y;
            if (y + height > bounds.height && point.y - lineHeight - height >= 0)
                y = point.y - lineHeight - height;

            popup.style.left = x;
            popup.style.top = y;
            popup.style.width = width;
        }

        private void PollCaret()
        {
            int cursor = field.cursorIndex;
            int select = field.selectIndex;
            if (cursor == lastCursor && select == lastSelect)
                return;

            lastCursor = cursor;
            lastSelect = select;
            ResetInnerScroll();

            UpdateCurrentLine();
            EnsureCaretVisible();

            (int line, int column) = DlgAnalyzer.LineColumn(field.value, cursor);
            caretMoved?.Invoke(line, column);

            if (popup.isOpen && completion != null && (cursor < completion.ReplaceStart || cursor > completion.ReplaceEnd + 1))
                popup.Hide();
        }

        private void EnsureCaretVisible()
        {
            if (!hasFieldFocus)
                return;

            (int line, int column) = LineColumnVisual(field.value, field.cursorIndex);
            float x = codeArea.layout.x + (column - 1) * charWidth;
            float y = codeArea.layout.y + (line - 1) * lineHeight;

            Vector2 offset = scrollOffset;
            Vector2 viewport = ViewportSize;
            if (viewport.x <= 0 || viewport.y <= 0)
                return;

            if (y < offset.y)
                offset.y = y;
            else if (y + lineHeight > offset.y + viewport.y)
                offset.y = y + lineHeight - viewport.y;

            if (x - charWidth * 4 < offset.x)
                offset.x = Mathf.Max(0, x - charWidth * 4 - codeArea.layout.x);
            else if (x + charWidth * 2 > offset.x + viewport.x)
                offset.x = x + charWidth * 2 - viewport.x;

            SetScrollOffset(offset);
        }

        private void RecalculateMetrics()
        {
            Vector2 one = highlight.MeasureTextSize("M", 0, MeasureMode.Undefined, 0, MeasureMode.Undefined);
            Vector2 two = highlight.MeasureTextSize("M\nM", 0, MeasureMode.Undefined, 0, MeasureMode.Undefined);
            if (two.y - one.y > 1f)
                lineHeight = two.y - one.y;

            Vector2 wide = highlight.MeasureTextSize(new string('M', 64), 0, MeasureMode.Undefined, 0, MeasureMode.Undefined);
            if (wide.x > 1f)
                charWidth = wide.x / 64f;

            UpdateMarkers();
            UpdateCurrentLine();
        }

        private void OnHighlightGeometryChanged(GeometryChangedEvent evt)
        {
            if (Mathf.Approximately(evt.oldRect.height, evt.newRect.height) && Mathf.Approximately(evt.oldRect.width, evt.newRect.width))
                return;

            schedule.Execute(RecalculateMetrics);
        }

        private void OnBackgroundPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0 || field.isReadOnly)
                return;

            if (evt.target is VisualElement target && (target == field || field.Contains(target)))
                return;

            if (evt.target is VisualElement scrollerPart && scrollerPart.GetFirstAncestorOfType<Scroller>() != null)
                return;

            string value = field.value;
            Vector2 local = codeArea.WorldToLocal(evt.position);
            int lines = LineCount(value);
            int line = Mathf.Clamp(Mathf.FloorToInt(local.y / Mathf.Max(1f, lineHeight)) + 1, 1, lines);
            int column = local.y >= lines * lineHeight
                ? int.MaxValue / 2
                : Mathf.Max(1, Mathf.RoundToInt(local.x / Mathf.Max(1f, charWidth)) + 1);

            int index = IndexOf(value, line, column);
            field.Focus();
            SetSelection(index, index);
            evt.StopPropagation();
        }

        private void RefreshHighlight()
        {
            string value = field.value;
            List<DlgSpan> spans = DlgScanner.Highlight(value);
            highlight.text = DlgScanner.ToRichText(value, spans, DlgTheme.Color) + " ";
        }

        private void RefreshGutter()
        {
            int lines = LineCount(field.value);
            var severities = new Dictionary<int, DlgSeverity>();
            foreach (DlgDiagnostic d in diagnostics)
            {
                if (!severities.TryGetValue(d.Line, out DlgSeverity existing) || d.Severity < existing)
                    severities[d.Line] = d.Severity;
            }

            int digits = Math.Max(3, lines.ToString().Length);
            var sb = new StringBuilder(lines * 4);
            for (int i = 1; i <= lines; i++)
            {
                string number = i.ToString().PadLeft(digits);
                if (severities.TryGetValue(i, out DlgSeverity severity) && severity != DlgSeverity.Info)
                    sb.Append("<color=").Append(DlgTheme.Severity(severity)).Append('>').Append(number).Append("</color>");
                else
                    sb.Append(number);

                if (i < lines)
                    sb.Append('\n');
            }
            gutter.text = sb.ToString();
        }

        private void UpdateMarkers()
        {
            var lines = new Dictionary<int, DlgSeverity>();
            foreach (DlgDiagnostic d in diagnostics)
            {
                if (d.Severity == DlgSeverity.Info)
                    continue;
                if (!lines.TryGetValue(d.Line, out DlgSeverity existing) || d.Severity < existing)
                    lines[d.Line] = d.Severity;
            }

            int used = 0;
            foreach (var pair in lines)
            {
                VisualElement marker;
                if (used < markerPool.Count)
                {
                    marker = markerPool[used];
                }
                else
                {
                    marker = new VisualElement { pickingMode = PickingMode.Ignore };
                    marker.AddToClassList("dlg-line-marker");
                    markerPool.Add(marker);
                    markerLayer.Add(marker);
                }

                marker.style.display = DisplayStyle.Flex;
                marker.style.top = (pair.Key - 1) * lineHeight;
                marker.style.height = lineHeight;
                marker.EnableInClassList("dlg-line-marker--error", pair.Value == DlgSeverity.Error);
                marker.EnableInClassList("dlg-line-marker--warning", pair.Value == DlgSeverity.Warning);
                used++;
            }

            for (int i = used; i < markerPool.Count; i++)
                markerPool[i].style.display = DisplayStyle.None;
        }

        private void UpdateCurrentLine()
        {
            (int line, _) = DlgAnalyzer.LineColumn(field.value, field.cursorIndex);
            currentLineMarker.style.top = (line - 1) * lineHeight;
            currentLineMarker.style.height = lineHeight;
        }

        private static int CommonPrefix(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            int i = 0;
            while (i < n && a[i] == b[i])
                i++;
            return i;
        }

        private static int CommonSuffix(string a, string b, int prefix)
        {
            int i = 0;
            while (i < a.Length - prefix && i < b.Length - prefix && a[a.Length - 1 - i] == b[b.Length - 1 - i])
                i++;
            return i;
        }

        private static int LineCount(string value)
        {
            int count = 1;
            foreach (char c in value)
                if (c == '\n')
                    count++;
            return count;
        }

        private static int LineStart(string value, int index)
        {
            int i = Mathf.Clamp(index, 0, value.Length) - 1;
            while (i >= 0 && value[i] != '\n')
                i--;
            return i + 1;
        }

        private static int LineEnd(string value, int index)
        {
            index = Mathf.Clamp(index, 0, value.Length);
            int i = value.IndexOf('\n', index);
            return i < 0 ? value.Length : i;
        }

        private static string LeadingWhitespace(string value, int lineStart, int limit)
        {
            int i = lineStart;
            while (i < limit && i < value.Length && (value[i] == ' ' || value[i] == '\t'))
                i++;
            return value.Substring(lineStart, i - lineStart);
        }

        private static (int line, int column) LineColumnVisual(string value, int index)
        {
            int line = 1, column = 1;
            for (int i = 0; i < index && i < value.Length; i++)
            {
                if (value[i] == '\n') { line++; column = 1; }
                else if (value[i] == '\t') column += IndentSize - (column - 1) % IndentSize;
                else column++;
            }
            return (line, column);
        }

        private static int IndexOf(string value, int line, int column)
        {
            int index = 0;
            for (int l = 1; l < line && index < value.Length; l++)
            {
                int next = value.IndexOf('\n', index);
                if (next < 0)
                    return value.Length;
                index = next + 1;
            }
            return Mathf.Min(index + Math.Max(0, column - 1), LineEnd(value, index));
        }
    }
}
