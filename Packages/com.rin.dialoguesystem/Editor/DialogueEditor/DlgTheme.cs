using System.Collections.Generic;
using UnityEditor;

namespace DIALOGUE.EditorTools
{
    internal static class DlgTheme
    {
        private static readonly Dictionary<DlgTokenKind, string> Dark = new Dictionary<DlgTokenKind, string>
        {
            { DlgTokenKind.Plain, "#D4D4D4" },
            { DlgTokenKind.Keyword, "#C586C0" },
            { DlgTokenKind.Literal, "#569CD6" },
            { DlgTokenKind.Number, "#B5CEA8" },
            { DlgTokenKind.String, "#CE9178" },
            { DlgTokenKind.Escape, "#D7BA7D" },
            { DlgTokenKind.InterpolationBrace, "#FFD700" },
            { DlgTokenKind.Tag, "#4EC9B0" },
            { DlgTokenKind.Variable, "#9CDCFE" },
            { DlgTokenKind.Function, "#DCDCAA" },
            { DlgTokenKind.Speaker, "#4FC1FF" },
            { DlgTokenKind.Comment, "#6A9955" },
            { DlgTokenKind.Operator, "#D4D4D4" },
            { DlgTokenKind.LineId, "#D4D4D41C" },
            { DlgTokenKind.LineFlag, "#4EC9B0" },
        };

        private static readonly Dictionary<DlgTokenKind, string> Light = new Dictionary<DlgTokenKind, string>
        {
            { DlgTokenKind.Plain, "#1F1F1F" },
            { DlgTokenKind.Keyword, "#AF00DB" },
            { DlgTokenKind.Literal, "#0000FF" },
            { DlgTokenKind.Number, "#098658" },
            { DlgTokenKind.String, "#A31515" },
            { DlgTokenKind.Escape, "#EE0000" },
            { DlgTokenKind.InterpolationBrace, "#B8860B" },
            { DlgTokenKind.Tag, "#267F99" },
            { DlgTokenKind.Variable, "#001080" },
            { DlgTokenKind.Function, "#795E26" },
            { DlgTokenKind.Speaker, "#0070C1" },
            { DlgTokenKind.Comment, "#008000" },
            { DlgTokenKind.Operator, "#1F1F1F" },
            { DlgTokenKind.LineId, "#1F1F1F1C" },
            { DlgTokenKind.LineFlag, "#267F99" },
        };

        public static bool isDark => EditorGUIUtility.isProSkin;

        public static string Color(DlgTokenKind kind) => (isDark ? Dark : Light)[kind];

        public static string Severity(DlgSeverity severity) => severity switch
        {
            DlgSeverity.Error => isDark ? "#F14C4C" : "#E51400",
            DlgSeverity.Warning => isDark ? "#CCA700" : "#BF8803",
            _ => isDark ? "#3794FF" : "#1A85FF"
        };

        public static string CompletionKind(DlgCompletionKind kind) => kind switch
        {
            DlgCompletionKind.Keyword => Color(DlgTokenKind.Keyword),
            DlgCompletionKind.Function => Color(DlgTokenKind.Function),
            DlgCompletionKind.Command => Color(DlgTokenKind.Function),
            DlgCompletionKind.Variable => Color(DlgTokenKind.Variable),
            DlgCompletionKind.Speaker => Color(DlgTokenKind.Speaker),
            DlgCompletionKind.Tag => Color(DlgTokenKind.Tag),
            DlgCompletionKind.Path => Color(DlgTokenKind.String),
            _ => Color(DlgTokenKind.Plain)
        };
    }
}
