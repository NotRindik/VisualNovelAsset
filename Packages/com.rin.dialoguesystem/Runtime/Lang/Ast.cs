using System.Collections.Generic;

namespace DIALOGUE.Lang
{
    // ===================== Expressions =====================
    // These are what gets Evaluate()'d later by the interpreter you'll write next.
    // The parser only builds this tree - it does not execute anything.

    public abstract class Expr
    {
        public int Line;
        public int Column;
    }

    public class LiteralExpr : Expr
    {
        public object Value; // double, bool, or string
        public LiteralExpr(object value) { Value = value; }
    }

    public class VarExpr : Expr
    {
        public string Name; // without the leading '$'
        public VarExpr(string name) { Name = name; }
    }

    public class BinaryExpr : Expr
    {
        public Expr Left;
        public string Op; // "+", "-", "*", "/", "==", "!=", "<", ">", "<=", ">=", "&&", "||"
        public Expr Right;
        public BinaryExpr(Expr left, string op, Expr right) { Left = left; Op = op; Right = right; }
    }

    public class UnaryExpr : Expr
    {
        public string Op; // "-" or "!"
        public Expr Operand;
        public UnaryExpr(string op, Expr operand) { Op = op; Operand = operand; }
    }

    // Covers both user-defined functions (declared with `func`) and calls that should
    // fall through to the existing CommandManager/reflection layer at interpret time.
    // "Character.MoveTo(x, y)" is stored with Name = "Character.MoveTo".
    public class CallExpr : Expr
    {
        public string Name;
        public List<Expr> Args;
        public bool Wait; // true if the call was written as Command()! - wait for it to finish
        public CallExpr(string name, List<Expr> args, bool wait = false) { Name = name; Args = args; Wait = wait; }
    }

    // A string literal, possibly with {expr} pieces inside it.
    // Each element of Parts is either a string (literal text) or an Expr (to be
    // evaluated and ToString()'d at interpret time).
    public class InterpolatedStringExpr : Expr
    {
        public List<object> Parts = new List<object>();
    }

    public class ConditionalExpr : Expr
    {
        public Expr Condition;
        public Expr WhenTrue;
        public Expr WhenFalse;
        public ConditionalExpr(Expr condition, Expr whenTrue, Expr whenFalse) { Condition = condition; WhenTrue = whenTrue; WhenFalse = whenFalse; }
    }

    public class AlternativesExpr : Expr
    {
        public RandomMode Mode;
        public string Key;
        public List<InterpolatedStringExpr> Options = new List<InterpolatedStringExpr>();
    }

    // A bare inline tag with no parens, e.g. {c} or {wa 0.5} - NOT a value to
    // interpolate, but a print-control marker for the text-reveal system
    // (TextArchitect). Distinguished from a call at parse time: an identifier
    // inside {} that is NOT immediately followed by '(' or '.' is a tag, not
    // an expression. Arg is null for a bare tag like {c}.
    public class MarkExpr : Expr
    {
        public MarkKind Kind;
        public string Concept;
        public InterpolatedStringExpr Content;
    }

    public enum MarkKind
    {
        Plain,
        Word
    }

    public class InlineTagExpr : Expr
    {
        public string Name;
        public Expr Arg;
        public InlineTagExpr(string name, Expr arg) { Name = name; Arg = arg; }
    }

    public class ExpressionStmt : Stmt
    {
        public List<Expr> Expressions;
    }
    
    // ===================== Statements =====================

    public abstract class Stmt
    {
        public int Line;
        public int Column;
    }

    public class DialogueStmt : Stmt
    {
        public string Speaker;                 // null/empty for narration with no speaker
        public InterpolatedStringExpr Text;
        public List<CallExpr> InlineCommands = new List<CallExpr>(); // the [Cmd(args)] tail
        public LineTags Tags = new LineTags();
    }

    public class LineTags
    {
        public string Id;
        public string Source;
        public List<string> Flags = new List<string>();
        public int EndLine;
        public int EndColumn;
        public List<TextSpan> TextSpans = new List<TextSpan>();
        public bool Has(string flag) => Flags.Contains(flag);
    }

    public struct TextSpan
    {
        public int StartLine;
        public int StartColumn;
        public int EndLine;
        public int EndColumn;
    }

    // ~ $var = expr   /  ~ $var += expr  etc.
    public class VarAssignStmt : Stmt
    {
        public string VarName;
        public string Op; // "=", "+=", "-=", "*=", "/="
        public Expr Value;
    }

    public class IfStmt : Stmt
    {
        public Expr Condition;
        public List<Stmt> ThenBlock;
        public List<Stmt> ElseBlock; // null if there's no else
    }

    public class ChoiceOption
    {
        public bool Once;
        public string OnceKey;
        public Expr Condition;
        public Expr Title;
        public LineTags Tags = new LineTags();
        public List<Stmt> Block;
    }

    public class ChoiceStmt : Stmt
    {
        public bool Loop;
        public Expr Title;
        public LineTags TitleTags = new LineTags();
        public List<ChoiceOption> Options = new List<ChoiceOption>();
    }

    public class DefaultStmt : Stmt
    {
        public string VarName;
        public Expr Value;
    }

    public class BreakStmt : Stmt
    {
    }

    public class OnceMarkStmt : Stmt
    {
        public string Key;
    }

    public enum RandomMode { Random, Shuffle, Sequence }

    public class RandomOption
    {
        public Expr Condition;
        public double? Chance;
        public List<Stmt> Block;
        public int Line;
        public int Column;
    }

    public class RandomStmt : Stmt
    {
        public RandomMode Mode;
        public string Key;
        public List<RandomOption> Options = new List<RandomOption>();
    }

    public class FuncDeclStmt : Stmt
    {
        public string Name;
        public List<string> Parameters = new List<string>();
        public List<Stmt> Body;
    }

    public class WhileStmt : Stmt
    {
        public Expr Condition;
        public List<Stmt> Body;
    }

    public class ReturnStmt : Stmt
    {
        public Expr Value;
        public ReturnStmt(Expr value) { Value = value; }
    }

    public class ImportStmt : Stmt
    {
        public string Path;
        public ImportStmt(string path) { Path = path; }
    }
}