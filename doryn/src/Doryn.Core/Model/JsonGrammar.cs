using System.Runtime.CompilerServices;

namespace Doryn.Model;

/// <summary>
/// An incremental JSON pushdown automaton over bytes, for grammar-masked decoding. A value type: <see cref="CanAccept"/>
/// tries a byte on a copy (a query); <see cref="Accept"/> commits it (a command).
/// </summary>
/// <remarks>
/// Strict JSON (RFC 8259) with these limits: strings hold printable ASCII and escapes only (other characters go through
/// \uXXXX), at most <see cref="MaxDepth"/> nesting, <see cref="MaxStringLength"/> characters per string,
/// <see cref="MaxNumberLength"/> per number and <see cref="MaxWhitespaceRun"/> whitespace bytes in a row.
/// <see cref="MinBytesToComplete"/> is the fewest bytes that close the document from here; a decoder that only accepts
/// bytes leaving that within its remaining budget always ends with complete, valid JSON.
/// </remarks>
public struct JsonGrammar
{
    public const int MaxDepth = 16;
    public const int MaxStringLength = 512;
    public const int MaxNumberLength = 24;
    public const int MaxWhitespaceRun = 2;

    private enum Mode : byte { Value, ValueOrEnd, KeyOrEnd, Key, Colon, CommaOrEnd, Done, String, Escape, Hex, Number, Literal, Failed }
    private enum Num : byte { Minus, Zero, Int, Dot, Frac, E, ESign, Exp }

    [InlineArray(MaxDepth)]
    private struct Stack { private byte _element; }   // 'o' object, 'a' array

    private static readonly byte[][] Literals = ["true"u8.ToArray(), "false"u8.ToArray(), "null"u8.ToArray()];

    private Stack _stack;
    private int _depth;
    private Mode _mode;
    private Num _num;
    private bool _keyString;
    private bool _rootObject;
    private byte _literal;
    private int _count;          // chars in the current string / number / literal
    private int _hexLeft;        // hex digits still owed by a \uXXXX escape
    private int _whitespace;

    /// <summary>A fresh automaton. With <paramref name="rootMustBeObject"/> the document must be a JSON object.</summary>
    public JsonGrammar(bool rootMustBeObject)
    {
        _rootObject = rootMustBeObject;
        _mode = Mode.Value;
    }

    /// <summary>The document is complete: nothing more may follow.</summary>
    public readonly bool IsComplete => _mode == Mode.Done || (_mode == Mode.Number && _depth == 0 && NumberCanEnd());

    public readonly bool IsFailed => _mode == Mode.Failed;

    /// <summary>Inside a string (a key's or a value's), where whitespace is text (B-16's plan mask reads it).</summary>
    public readonly bool InString => _mode is Mode.String or Mode.Escape or Mode.Hex;

    /// <summary>Inside a string that is a value, not a key (the plan mask tracks templates in these only).</summary>
    public readonly bool InValueString => InString && !_keyString;

    /// <summary>Whether <paramref name="b"/> may come next.</summary>
    public readonly bool CanAccept(byte b)
    {
        var copy = this;
        return copy.TryAccept(b);
    }

    /// <summary>The fewest bytes that would complete the document if <paramref name="b"/> came next, or −1 if it can't.</summary>
    public readonly int MinBytesToCompleteAfter(byte b)
    {
        var copy = this;
        return copy.TryAccept(b) ? copy.MinBytesToComplete() : -1;
    }

    /// <summary>Appends <paramref name="b"/>; throws if the grammar forbids it.</summary>
    public void Accept(byte b)
    {
        if (!TryAccept(b)) throw new InvalidOperationException($"byte 0x{b:X2} is not valid JSON here");
    }

    /// <summary>Appends <paramref name="b"/> if allowed. On refusal the automaton is left failed.</summary>
    public bool TryAccept(byte b)
    {
        bool ok = Step(b);
        if (!ok) _mode = Mode.Failed;
        return ok;
    }

    /// <summary>The fewest bytes that close the document from here (0 when complete).</summary>
    public readonly int MinBytesToComplete()
    {
        int closers = _depth;
        int keyTail = _keyString ? 2 : 0;    // a key still needs ':' and a one-byte value
        return _mode switch
        {
            Mode.Done => 0,
            Mode.Failed => int.MaxValue,
            Mode.Value => (_depth == 0 && _rootObject ? 2 : 1) + closers,
            Mode.ValueOrEnd or Mode.KeyOrEnd or Mode.CommaOrEnd => closers,
            Mode.Key => 4 + closers,                                   // "" : 0
            Mode.Colon => 2 + closers,                                 // : 0
            Mode.String => 1 + keyTail + closers,
            Mode.Escape => 2 + keyTail + closers,
            Mode.Hex => _hexLeft + 1 + keyTail + closers,
            Mode.Number => (_num is Num.Minus or Num.Dot or Num.E or Num.ESign ? 1 : 0) + closers,
            Mode.Literal => Literals[_literal].Length - _count + closers,
            _ => int.MaxValue,
        };
    }

    private bool Step(byte b)
    {
        switch (_mode)
        {
            case Mode.Failed:
            case Mode.Done:
                return false;

            case Mode.String:
                if (b == (byte)'"')
                {
                    if (_keyString) _mode = Mode.Colon; else AfterValue();
                    _whitespace = 0;
                    return true;
                }
                if (_count >= MaxStringLength) return false;
                if (b == (byte)'\\') { _mode = Mode.Escape; return true; }
                if (b is >= 0x20 and <= 0x7E) { _count++; return true; }
                return false;

            case Mode.Escape:
                if (b == (byte)'u') { _mode = Mode.Hex; _hexLeft = 4; return true; }
                if (b is (byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t')
                {
                    _mode = Mode.String;
                    _count++;
                    return true;
                }
                return false;

            case Mode.Hex:
                if (!IsHex(b)) return false;
                if (--_hexLeft == 0) { _mode = Mode.String; _count++; }
                return true;

            case Mode.Number:
                if (_count < MaxNumberLength && NumberContinues(b)) { _count++; return true; }
                if (!NumberCanEnd()) return false;
                AfterValue();
                return Step(b);                                        // the terminator belongs to the next state

            case Mode.Literal:
                var lit = Literals[_literal];
                if (b != lit[_count]) return false;
                if (++_count == lit.Length) AfterValue();
                return true;
        }

        if (b is (byte)' ' or (byte)'\n' or (byte)'\t' or (byte)'\r')
            return ++_whitespace <= MaxWhitespaceRun;
        _whitespace = 0;

        switch (_mode)
        {
            case Mode.Value:
                return StartValue(b);
            case Mode.ValueOrEnd:
                return b == (byte)']' ? Close('a') : StartValue(b);
            case Mode.KeyOrEnd:
                if (b == (byte)'}') return Close('o');
                return b == (byte)'"' && StartString(key: true);
            case Mode.Key:
                return b == (byte)'"' && StartString(key: true);
            case Mode.Colon:
                if (b != (byte)':') return false;
                _keyString = false;
                _mode = Mode.Value;
                return true;
            case Mode.CommaOrEnd:
                byte top = _stack[_depth - 1];
                if (b == (byte)',') { _mode = top == (byte)'o' ? Mode.Key : Mode.Value; return true; }
                if (b == (byte)'}') return Close('o');
                if (b == (byte)']') return Close('a');
                return false;
            default:
                return false;
        }
    }

    private bool StartValue(byte b)
    {
        if (_depth == 0 && _rootObject && b != (byte)'{') return false;
        switch (b)
        {
            case (byte)'{': return Push('o', Mode.KeyOrEnd);
            case (byte)'[': return Push('a', Mode.ValueOrEnd);
            case (byte)'"': return StartString(key: false);
            case (byte)'-': _mode = Mode.Number; _num = Num.Minus; _count = 1; return true;
            case (byte)'0': _mode = Mode.Number; _num = Num.Zero; _count = 1; return true;
            case >= (byte)'1' and <= (byte)'9': _mode = Mode.Number; _num = Num.Int; _count = 1; return true;
            case (byte)'t': _mode = Mode.Literal; _literal = 0; _count = 1; return true;
            case (byte)'f': _mode = Mode.Literal; _literal = 1; _count = 1; return true;
            case (byte)'n': _mode = Mode.Literal; _literal = 2; _count = 1; return true;
            default: return false;
        }
    }

    private bool StartString(bool key)
    {
        _mode = Mode.String;
        _keyString = key;
        _count = 0;
        return true;
    }

    private bool Push(char kind, Mode next)
    {
        if (_depth >= MaxDepth) return false;
        _stack[_depth++] = (byte)kind;
        _mode = next;
        return true;
    }

    private bool Close(char kind)
    {
        if (_depth == 0 || _stack[_depth - 1] != (byte)kind) return false;
        _depth--;
        AfterValue();
        return true;
    }

    private void AfterValue()
    {
        _keyString = false;
        _mode = _depth == 0 ? Mode.Done : Mode.CommaOrEnd;
    }

    private bool NumberContinues(byte b)
    {
        bool digit = b is >= (byte)'0' and <= (byte)'9';
        switch (_num)
        {
            case Num.Minus:
                if (b == (byte)'0') { _num = Num.Zero; return true; }
                if (digit) { _num = Num.Int; return true; }
                return false;
            case Num.Zero:
                if (b == (byte)'.') { _num = Num.Dot; return true; }
                if (b is (byte)'e' or (byte)'E') { _num = Num.E; return true; }
                return false;
            case Num.Int:
                if (digit) return true;
                if (b == (byte)'.') { _num = Num.Dot; return true; }
                if (b is (byte)'e' or (byte)'E') { _num = Num.E; return true; }
                return false;
            case Num.Dot:
                if (digit) { _num = Num.Frac; return true; }
                return false;
            case Num.Frac:
                if (digit) return true;
                if (b is (byte)'e' or (byte)'E') { _num = Num.E; return true; }
                return false;
            case Num.E:
                if (b is (byte)'+' or (byte)'-') { _num = Num.ESign; return true; }
                if (digit) { _num = Num.Exp; return true; }
                return false;
            case Num.ESign:
                if (digit) { _num = Num.Exp; return true; }
                return false;
            default:
                return digit;
        }
    }

    private readonly bool NumberCanEnd() => _num is Num.Zero or Num.Int or Num.Frac or Num.Exp;

    private static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';
}
