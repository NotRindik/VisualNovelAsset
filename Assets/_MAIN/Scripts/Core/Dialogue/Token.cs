using System;

namespace DIALOGUE.Lang
{
    public enum TokenType
    {
        // literals
        Number,
        Ident,
        DollarIdent,        // $name

        // string interpolation pieces (a "string" is StringStart, (StringText | InterpStart expr InterpEnd)*, StringEnd)
        StringStart,
        StringText,
        StringEnd,
        InterpStart,        // '{' inside a string
        InterpEnd,          // '}' that closes that interpolation

        // punctuation
        Colon,              // :
        LBracket,           // [
        RBracket,           // ]
        LBrace,             // {
        RBrace,             // }
        LParen,             // (
        RParen,             // )
        Comma,              // ,
        Dot,                // .
        Arrow,              // ->

        // operators
        Plus, Minus, Star, Slash,
        Assign,              // =
        PlusEq, MinusEq, StarEq, SlashEq,
        EqEq, NotEq,
        Less, Greater, LessEq, GreaterEq,
        AndAnd, OrOr, Bang,

        // keywords
        KwIf, KwElse, KwChoice, KwFunc, KwWhile, KwImport, KwTrue, KwFalse,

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