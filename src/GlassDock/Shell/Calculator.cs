using System.Globalization;

namespace GlassDock.Shell;

/// <summary>
/// A pocket calculator like the Mac's: numbers and + − × ÷ worked out as they're
/// chained (12 + 3 × 2 = 30, left to right), = repeats the last step, % divides by a
/// hundred, ± flips the sign, ⌫ takes back a digit, C clears.
/// </summary>
public sealed class Calculator
{
    double total;
    char op;              // the operation waiting for its second number, or '\0'
    char lastOp;          // for = pressed again: repeat the last step
    double lastOperand;
    bool fresh = true;    // the next digit starts a new number

    /// <summary>The number being typed or the last result.</summary>
    public string Display { get; private set; } = "0";
    /// <summary>What's waiting, e.g. "12 ×" (empty when nothing is).</summary>
    public string Pending => op == '\0' ? "" : $"{Format(total)} {op}";
    /// <summary>The operation waiting for its second number (lit on the keypad).</summary>
    public char Op => fresh ? op : '\0';

    double Value => double.TryParse(Display, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    /// <summary>A key: 0-9 . + − × ÷ = % ± ⌫ C (also the keyboard's - * / and Enter).</summary>
    public void Press(char key)
    {
        switch (key)
        {
            case >= '0' and <= '9': Digit(key); break;
            case '.' or ',': Digit('.'); break;
            case '+': Operation('+'); break;
            case '-' or '−': Operation('−'); break;
            case '*' or 'x' or 'X' or '×': Operation('×'); break;
            case '/' or '÷': Operation('÷'); break;
            case '=' or '\r': Equals(); break;
            case '%': Display = Format(Value / 100); fresh = true; break;
            case '±': if (Display != "0") Display = Display.StartsWith('-') ? Display[1..] : "-" + Display; break;
            case '⌫' or '\b':
                if (fresh || Display.Length <= 1 || Display.Length == 2 && Display.StartsWith('-')) { Display = "0"; fresh = true; }
                else Display = Display[..^1];
                break;
            case 'C' or 'c': total = 0; op = lastOp = '\0'; Display = "0"; fresh = true; break;
        }
    }

    void Digit(char d)
    {
        if (fresh) { Display = d == '.' ? "0." : d.ToString(); fresh = false; return; }
        if (d == '.' && Display.Contains('.')) return;
        if (Display.TrimStart('-').Replace(".", "").Length >= 15) return;
        Display = Display == "0" && d != '.' ? d.ToString() : Display + d;
    }

    void Operation(char next)
    {
        if (op != '\0' && !fresh) total = Apply(total, op, Value);
        else if (op == '\0') total = Value;
        op = next;
        Display = Format(total);
        fresh = true;
    }

    void Equals()
    {
        if (op != '\0')
        {
            lastOperand = fresh ? total : Value;
            lastOp = op;
            total = Apply(total, op, lastOperand);
            op = '\0';
        }
        else if (lastOp != '\0') total = Apply(Value, lastOp, lastOperand);   // = again: once more
        else total = Value;
        Display = Format(total);
        fresh = true;
    }

    static double Apply(double a, char op, double b) => op switch
    {
        '+' => a + b,
        '−' => a - b,
        '×' => a * b,
        '÷' => b == 0 ? double.NaN : a / b,
        _ => b,
    };

    /// <summary>Up to 12 significant digits, no trailing zeros, "Error" for 1 ÷ 0.</summary>
    public static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "Error";
        if (v != 0 && (Math.Abs(v) >= 1e15 || Math.Abs(v) < 1e-9)) return v.ToString("0.#####E+0", CultureInfo.InvariantCulture);
        string s = Math.Round(v, 10).ToString("G12", CultureInfo.InvariantCulture);
        return s.Contains('E') ? v.ToString("0.#####E+0", CultureInfo.InvariantCulture) : s;
    }
}
