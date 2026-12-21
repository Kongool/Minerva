namespace Minerva;

/// <summary>A 64-bit set of slot indices, matching BossmodReborn's <c>BitMask</c> so ported modules use it directly.</summary>
public struct BitMask(ulong raw = 0)
{
    public ulong Raw = raw;

    /// <summary>A method, not a property, as ported modules call it.</summary>
    public readonly bool None() => this.Raw == 0;
    /// <summary>A method, not a property, so ported code's <c>mask.Any()</c> does not bind to LINQ's.</summary>
    public readonly bool Any() => this.Raw != 0;
    /// <summary>A method, not a property, as ported modules call it.</summary>
    public readonly int NumSetBits() => System.Numerics.BitOperations.PopCount(this.Raw);

    /// <summary>Settable, because ported modules assign to it directly (<c>mask[slot] = true</c>).</summary>
    public bool this[int index]
    {
        readonly get => (this.Raw & (1ul << index)) != 0;
        set
        {
            if (value)
                this.Raw |= 1ul << index;
            else
                this.Raw &= ~(1ul << index);
        }
    }

    public void Set(int index) => this.Raw |= 1ul << index;
    public void Clear(int index) => this.Raw &= ~(1ul << index);
    public void Toggle(int index) => this.Raw ^= 1ul << index;

    public readonly BitMask WithBit(int index) => index >= 0 ? new BitMask(this.Raw | (1ul << index)) : this;

    public readonly BitMask WithoutBit(int index) => index >= 0 ? new BitMask(this.Raw & ~(1ul << index)) : this;

    public readonly int LowestSetBit() => this.Raw == 0 ? -1 : System.Numerics.BitOperations.TrailingZeroCount(this.Raw);

    public readonly int HighestSetBit() => this.Raw == 0 ? -1 : 63 - System.Numerics.BitOperations.LeadingZeroCount(this.Raw);

    public void Reset() => this.Raw = 0;

    public static BitMask Build(params int[] bits)
    {
        var m = default(BitMask);
        foreach (var b in bits)
            m.Set(b);
        return m;
    }

    public static BitMask operator <<(BitMask a, int bits) => new(a.Raw << bits);
    public static BitMask operator >>(BitMask a, int bits) => new(a.Raw >> bits);

    public static BitMask operator &(BitMask a, BitMask b) => new(a.Raw & b.Raw);
    public static BitMask operator |(BitMask a, BitMask b) => new(a.Raw | b.Raw);
    public static BitMask operator ^(BitMask a, BitMask b) => new(a.Raw ^ b.Raw);
    public static BitMask operator ~(BitMask a) => new(~a.Raw);
    public static bool operator ==(BitMask a, BitMask b) => a.Raw == b.Raw;
    public static bool operator !=(BitMask a, BitMask b) => a.Raw != b.Raw;

    public readonly bool Equals(BitMask other) => this.Raw == other.Raw;
    public override readonly bool Equals(object? obj) => obj is BitMask other && this.Raw == other.Raw;
    public override readonly int GetHashCode() => this.Raw.GetHashCode();
    public override readonly string ToString() => $"0x{this.Raw:X}";

    /// <summary>The indices that are set, ascending.</summary>
    public readonly int[] SetBits()
    {
        var n = this.NumSetBits();
        if (n == 0)
            return [];
        var result = new int[n];
        var at = 0;
        for (var i = 0; i < 64 && at < n; ++i)
            if (this[i])
                result[at++] = i;
        return result;
    }

}
