using System.Linq;
using DIALOGUE.EditorTools;
using NUnit.Framework;

namespace DIALOGUE.Tests
{
    public class DialogueEditorTests
    {
        private static string Kinds(string text) => string.Join(" ", DlgScanner.Highlight(text)
            .Where(s => s.Kind != DlgTokenKind.Plain)
            .Select(s => $"{s.Kind}:{text.Substring(s.Start, s.Length)}"));

        private static DlgContextKind ContextAtMarker(string text)
        {
            int index = text.IndexOf('|');
            return DlgScanner.ContextAt(text.Remove(index, 1), index);
        }

        [Test]
        public void HighlightsArrowAsKeywordAndComparisonAsOperator()
        {
            Assert.AreEqual("Keyword:if Variable:$a Operator:>= Number:2 Operator:{ }", Kinds("if $a >= 2 { }"));
            StringAssert.Contains("Keyword:=>", Kinds("choice \"T\" { => \"A\" { } }"));
        }

        [Test]
        public void HighlightsTagsInsideInterpolation()
        {
            StringAssert.Contains("Tag:wa", Kinds("narrator: \"a{wa 1}b\""));
            StringAssert.Contains("Variable:$name", Kinds("narrator: \"a{$name}b\""));
        }

        [Test]
        public void RichTextEscapesAngleBrackets()
        {
            string text = "\"<b>\"";
            Assert.AreEqual("<color=#fff><noparse>\"<b>\"</noparse></color>", DlgScanner.ToRichText(text, DlgScanner.Highlight(text), _ => "#fff"));
        }

        [Test]
        public void DetectsCaretContext()
        {
            Assert.AreEqual(DlgContextKind.Code, ContextAtMarker("narrator: \"x\"\nLo|"));
            Assert.AreEqual(DlgContextKind.String, ContextAtMarker("narrator: \"he|llo\""));
            Assert.AreEqual(DlgContextKind.Interpolation, ContextAtMarker("narrator: \"a {$na|}\""));
            Assert.AreEqual(DlgContextKind.Comment, ContextAtMarker("# hel|lo"));
            Assert.AreEqual(DlgContextKind.ImportPath, ContextAtMarker("import \"st|"));
        }

        [Test]
        public void ReportsParseErrorWithPosition()
        {
            const string text = "narrator: \"hi\"\nif $a {\n  narrator: \"x\"";
            var diagnostics = DlgAnalyzer.Analyze(text, "test.dlg", DlgAnalyzer.CollectSymbols(text, "test.dlg"));

            Assert.AreEqual(1, diagnostics.Count);
            Assert.AreEqual(DlgSeverity.Error, diagnostics[0].Severity);
            Assert.AreEqual(3, diagnostics[0].Line);
        }

        [Test]
        public void ReportsFuncArityMismatch()
        {
            const string text = "func F($a) { }\nF(1, 2)";
            var diagnostics = DlgAnalyzer.Analyze(text, "test.dlg", DlgAnalyzer.CollectSymbols(text, "test.dlg"));

            Assert.IsTrue(diagnostics.Any(d => d.Severity == DlgSeverity.Error && d.Line == 2));
        }
    }
}
