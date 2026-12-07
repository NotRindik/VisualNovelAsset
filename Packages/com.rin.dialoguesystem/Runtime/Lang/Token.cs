using System;

namespace DIALOGUE.Lang
{
    public enum TokenType
    {
        Number,
        Ident,
        DollarIdent,

        StringStart,
        StringText,
        StringEnd,
        InterpStart,
        InterpEnd,

        Colon,
        LBracket,
        RBracket,
        LBrace,
        RBrace,
        LParen,
        RParen,
        Comma,
        Dot,
        Arrow,

        Plus, Minus, Star, Slash,
        Assign,
        PlusEq, MinusEq, StarEq, SlashEq,
        EqEq, NotEq,
        Less, Greater, LessEq, GreaterEq,
        AndAnd, OrOr, Bang,
        Percent,
        Question,
        AltStart,
        AltSep,
        AltEnd,
        Tag,

        KwIf, KwElse, KwChoice, KwFunc, KwWhile, KwImport, KwReturn, KwTrue, KwFalse,
        KwRandom, KwShuffle, KwSequence,

        Eof
    }

    public struct Token
    {
        public TokenType Type;
        public string Text;     // raw / decoded text (identifier name, string segment text, operator lexeme)
        public double Number;   // populated when Type == Number
        public int Line;
        public int Column;

        public Token(TokenType type, string text, int line, int column, double number = 0)
        {
            Type = type;
            Text = text;
            Number = number;
            Line = line;
            Column = column;
        }

        public override string ToString() => $"{Type}('{Text}') @ {Line}:{Column}";
    }
}