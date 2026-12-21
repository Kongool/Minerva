using System.Globalization;
using System.Text;

namespace Minerva;

/// <summary>What a <see cref="WorldState.Operation"/> writes itself into: a 4-char tag, then its fields as text.</summary>
public sealed class OperationOutput
{
    private readonly StringBuilder sb = new();
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public OperationOutput Tag(string fourCC)
    {
        if (this.sb.Length > 0)
            this.sb.Append(' ');
        this.sb.Append(fourCC);
        return this;
    }

    public OperationOutput Emit(string? v) => this.Token(Quote(v ?? ""));
    public OperationOutput Emit(bool v) => this.Token(v ? "1" : "0");
    public OperationOutput Emit(int v) => this.Token(v.ToString(Inv));
    public OperationOutput Emit(uint v, string? format = null) => this.Token(v.ToString(format, Inv));
    public OperationOutput Emit(ulong v, string? format = null) => this.Token(v.ToString(format, Inv));
    public OperationOutput Emit(float v, string format = "f3") => this.Token(v.ToString(format, Inv));
    public OperationOutput Emit(WPos v) => this.Token($"[{v.X.ToString("f3", Inv)},{v.Z.ToString("f3", Inv)}]");
    public OperationOutput Emit(WDir v) => this.Token($"({v.X.ToString("f3", Inv)},{v.Z.ToString("f3", Inv)})");
    public OperationOutput Emit(Angle v) => this.Token(v.Deg.ToString("f3", Inv));
    public OperationOutput Emit(Vector4 v) => this.Token($"({v.X.ToString("f3", Inv)},{v.Y.ToString("f3", Inv)},{v.Z.ToString("f3", Inv)},{v.W.ToString("f3", Inv)})");

    private OperationOutput Token(string s)
    {
        this.sb.Append(' ').Append(s);
        return this;
    }

    // Only strings can contain spaces, so they are quoted when needed for the parser's whitespace split; "" is empty.
    private static string Quote(string s)
    {
        if (s.Length > 0 && s.IndexOfAny([' ', '"', '\\', '\t']) < 0)
            return s;
        var b = new StringBuilder(s.Length + 2);
        b.Append('"');
        foreach (var ch in s)
        {
            if (ch is '"' or '\\')
                b.Append('\\');
            b.Append(ch);
        }
        b.Append('"');
        return b.ToString();
    }

    public override string ToString() => this.sb.ToString();
}
