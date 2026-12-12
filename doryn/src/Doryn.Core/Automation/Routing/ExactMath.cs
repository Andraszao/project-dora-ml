using System.Globalization;

namespace Doryn.Automation.Routing;

/// <summary>An expression ExactMath can't evaluate, with the reason.</summary>
public sealed class MathException(string message) : Exception(message);

/// <summary>
/// Arithmetic on <see cref="decimal"/>: exact for terminating decimals (0.1 + 0.2 = 0.3), 28 significant digits otherwise.
/// Grammar: + − * / % ^ (integer exponents, right-associative), unary ± (looser than ^: -2^2 = -4), parentheses, numbers (with optional exponent),
/// variables, and abs, min, max, round(x[, digits]), floor, ceil. No other names, no assignment, no side effects.
/// </summary>
public static class ExactMath
{
    public const int MaxLength = 1000;

    public static decimal Evaluate(string expression, IReadOnlyDictionary<string, decimal>? variables = null)
    {
        if (expression.Length > MaxLength) throw new MathException($"expression longer than {MaxLength} characters");
        var p = new Parser(expression, variables);
        decimal value = p.Expression();
        p.SkipSpace();
        if (!p.AtEnd) throw new MathException($"unexpected '{p.Current}' at position {p.Position}");
        return value;
    }

    public static bool TryEvaluate(string expression, out decimal value)
    {
        try
        {
            value = Evaluate(expression);
            return true;
        }
        catch (MathException)
        {
            value = 0;
            return false;
        }
    }

    public static string Format(decimal value) => Json.JsonValues.Normalize(value).ToString(CultureInfo.InvariantCulture);

    private sealed class Parser(string text, IReadOnlyDictionary<string, decimal>? variables)
    {
        private int _pos;
        private int _depth;

        public int Position => _pos;
        public bool AtEnd => _pos >= text.Length;
        public char Current => text[_pos];

        public void SkipSpace()
        {
            while (!AtEnd && char.IsWhiteSpace(Current)) _pos++;
        }

        private bool Eat(char c)
        {
            SkipSpace();
            if (!AtEnd && Current == c) { _pos++; return true; }
            return false;
        }

        public decimal Expression()
        {
            if (++_depth > 64) throw new MathException("expression nested too deeply");
            decimal v = Term();
            while (true)
            {
                if (Eat('+')) v = Checked(() => v + Term());
                else if (Eat('-')) v = Checked(() => v - Term());
                else break;
            }
            _depth--;
            return v;
        }

        private decimal Term()
        {
            decimal v = Unary();
            while (true)
            {
                if (Eat('*')) v = Checked(() => v * Unary());
                else if (Eat('/'))
                {
                    decimal d = Unary();
                    if (d == 0) throw new MathException("division by zero");
                    v = Checked(() => v / d);
                }
                else if (Eat('%'))
                {
                    decimal d = Unary();
                    if (d == 0) throw new MathException("modulo by zero");
                    v %= d;
                }
                else break;
            }
            return v;
        }

        /// <summary>Unary signs bind looser than '^', as in mathematics: -2^2 = -4, 2^-2 = 0.25.</summary>
        private decimal Unary()
        {
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            return Power();
        }

        private decimal Power()
        {
            decimal b = Primary();
            if (!Eat('^')) return b;
            decimal e = Unary();
            if (e != decimal.Truncate(e) || Math.Abs(e) > 1000) throw new MathException("exponents must be integers within ±1000");
            return Pow(b, (int)e);
        }

        private decimal Primary()
        {
            SkipSpace();
            if (AtEnd) throw new MathException("unexpected end of expression");
            if (Eat('('))
            {
                decimal v = Expression();
                if (!Eat(')')) throw new MathException($"missing ')' at position {_pos}");
                return v;
            }
            if (char.IsAsciiDigit(Current) || Current == '.') return Number();
            if (char.IsAsciiLetter(Current) || Current == '_') return NameOrCall();
            throw new MathException($"unexpected '{Current}' at position {_pos}");
        }

        private decimal Number()
        {
            int start = _pos;
            while (!AtEnd && (char.IsAsciiDigit(Current) || Current == '.')) _pos++;
            if (!AtEnd && (Current == 'e' || Current == 'E'))
            {
                int mark = _pos++;
                if (!AtEnd && (Current == '+' || Current == '-')) _pos++;
                if (AtEnd || !char.IsAsciiDigit(Current)) _pos = mark;
                else while (!AtEnd && char.IsAsciiDigit(Current)) _pos++;
            }
            string s = text[start.._pos];
            if (!decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                throw new MathException($"'{s}' is not a number decimal can hold");
            return v;
        }

        private decimal NameOrCall()
        {
            int start = _pos;
            while (!AtEnd && (char.IsAsciiLetterOrDigit(Current) || Current == '_')) _pos++;
            string name = text[start.._pos];
            if (!Eat('('))
            {
                if (variables is not null && variables.TryGetValue(name, out var v)) return v;
                throw new MathException($"unknown name '{name}'");
            }
            var args = new List<decimal>();
            if (!Eat(')'))
            {
                do args.Add(Expression()); while (Eat(','));
                if (!Eat(')')) throw new MathException($"missing ')' after the arguments of {name}");
            }
            return (name, args.Count) switch
            {
                ("abs", 1) => Math.Abs(args[0]),
                ("floor", 1) => decimal.Floor(args[0]),
                ("ceil", 1) => decimal.Ceiling(args[0]),
                ("round", 1) => decimal.Round(args[0], 0, MidpointRounding.AwayFromZero),
                ("round", 2) when args[1] == decimal.Truncate(args[1]) && args[1] is >= 0 and <= 28 =>
                    decimal.Round(args[0], (int)args[1], MidpointRounding.AwayFromZero),
                ("min", > 0) => args.Min(),
                ("max", > 0) => args.Max(),
                _ => throw new MathException($"unknown function {name} with {args.Count} argument(s)"),
            };
        }

        private static decimal Pow(decimal b, int e)
        {
            if (e == 0) return 1;
            if (b == 0 && e < 0) throw new MathException("zero to a negative power");
            decimal result = 1, x = b;
            int n = Math.Abs(e);
            while (n > 0)
            {
                if ((n & 1) != 0) result = Checked(() => result * x);
                n >>= 1;
                if (n > 0) x = Checked(() => x * x);
            }
            return e < 0 ? 1 / result : result;
        }

        private static decimal Checked(Func<decimal> f)
        {
            try { return f(); }
            catch (OverflowException) { throw new MathException("the result is too large for decimal (±7.9e28)"); }
        }
    }
}
