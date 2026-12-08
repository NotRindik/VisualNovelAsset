using System.Text.RegularExpressions;

namespace DIALOGUE.Lang
{
    public static class DialogueMarkup
    {
        public const string PlainOpen = "<plain>";
        public const string PlainClose = "</plain>";
        public const string WordOpenPrefix = "<word=";
        public const string WordClose = "</word>";

        private static readonly Regex Tags = new Regex(@"</?plain>|<word=[^>]*>|</word>");

        public static string Open(MarkExpr mark) =>
            mark.Kind == MarkKind.Word ? $"{WordOpenPrefix}{mark.Concept}>" : PlainOpen;

        public static string Close(MarkExpr mark) =>
            mark.Kind == MarkKind.Word ? WordClose : PlainClose;

        public static string Wrap(MarkExpr mark, string text) => Open(mark) + text + Close(mark);

        public static string Strip(string text) =>
            string.IsNullOrEmpty(text) ? text : Tags.Replace(text, string.Empty);
    }
}
