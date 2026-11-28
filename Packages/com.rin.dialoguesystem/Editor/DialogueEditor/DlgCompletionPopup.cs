using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace DIALOGUE.EditorTools
{
    internal class DlgCompletionPopup : VisualElement
    {
        public const float RowHeight = 20f;
        private const int VisibleRows = 10;
        private const int MaxItems = 200;

        private readonly ScrollView list;
        private readonly List<VisualElement> rows = new List<VisualElement>();
        private List<DlgCompletionItem> items = new List<DlgCompletionItem>();
        private int selected;

        public event Action<DlgCompletionItem> accepted;

        public bool isOpen { get; private set; }
        public DlgCompletionItem selectedItem => isOpen && selected >= 0 && selected < items.Count ? items[selected] : null;
        public float popupHeight => Mathf.Min(items.Count, VisibleRows) * RowHeight + 2f;

        public DlgCompletionPopup()
        {
            AddToClassList("dlg-completion");
            focusable = false;
            pickingMode = PickingMode.Position;

            list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("dlg-completion__list");
            list.focusable = false;
            Add(list);

            Hide();
        }

        public void Show(List<DlgCompletionItem> newItems)
        {
            items = newItems.Count > MaxItems ? newItems.GetRange(0, MaxItems) : newItems;
            list.Clear();
            rows.Clear();

            for (int i = 0; i < items.Count; i++)
            {
                VisualElement row = CreateRow(items[i], i);
                rows.Add(row);
                list.Add(row);
            }

            selected = 0;
            isOpen = true;
            style.display = DisplayStyle.Flex;
            style.height = popupHeight;
            UpdateSelection();
        }

        public void Hide()
        {
            isOpen = false;
            style.display = DisplayStyle.None;
        }

        public void Move(int delta)
        {
            if (!isOpen || items.Count == 0)
                return;

            selected = Mathf.Clamp(selected + delta, 0, items.Count - 1);
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            for (int i = 0; i < rows.Count; i++)
                rows[i].EnableInClassList("dlg-completion__row--selected", i == selected);

            if (selected >= 0 && selected < rows.Count)
            {
                float top = selected * RowHeight;
                float viewHeight = Mathf.Min(items.Count, VisibleRows) * RowHeight;
                Vector2 offset = list.scrollOffset;
                if (top < offset.y)
                    offset.y = top;
                else if (top + RowHeight > offset.y + viewHeight)
                    offset.y = top + RowHeight - viewHeight;
                list.scrollOffset = offset;
            }
        }

        private VisualElement CreateRow(DlgCompletionItem item, int index)
        {
            var row = new VisualElement();
            row.AddToClassList("dlg-completion__row");
            row.style.height = RowHeight;
            row.focusable = false;

            var badge = new Label(Badge(item.Kind));
            badge.AddToClassList("dlg-completion__badge");
            badge.style.color = ParseColor(DlgTheme.CompletionKind(item.Kind));
            row.Add(badge);

            var label = new Label(item.Label);
            label.AddToClassList("dlg-completion__label");
            label.enableRichText = false;
            row.Add(label);

            var detail = new Label(item.Detail);
            detail.AddToClassList("dlg-completion__detail");
            detail.enableRichText = false;
            row.Add(detail);

            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                selected = index;
                accepted?.Invoke(item);
                evt.StopPropagation();
            });
            row.RegisterCallback<PointerEnterEvent>(_ =>
            {
                selected = index;
                UpdateSelection();
            });

            return row;
        }

        private static string Badge(DlgCompletionKind kind) => kind switch
        {
            DlgCompletionKind.Keyword => "K",
            DlgCompletionKind.Function => "ƒ",
            DlgCompletionKind.Command => "C",
            DlgCompletionKind.Variable => "$",
            DlgCompletionKind.Speaker => "S",
            DlgCompletionKind.Tag => "T",
            DlgCompletionKind.Path => "P",
            _ => "·"
        };

        public static Color ParseColor(string hex) =>
            ColorUtility.TryParseHtmlString(hex, out Color color) ? color : Color.white;
    }
}
