using System;

namespace Xrcade.Play;

/// <summary>
/// Reed-Solomon code over GF(256) with a Cauchy matrix: any lost pieces of a block can be calculated from as many
/// repair pieces. A block has at most 255 pieces in all.
/// </summary>
public static class RepairCode
{
    private static readonly byte[] Exp = new byte[512], Log = new byte[256];

    static RepairCode()
    {
        const int polynomial = 0x11d;
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            Exp[i] = Exp[i + 255] = (byte)x;
            Log[x] = (byte)i;
            x = x << 1 ^ (x >= 128 ? polynomial : 0);
        }
    }

    private static byte Inverse(int a) => Exp[255 - Log[a]];
    private static byte Factor(int count, int repair, int piece) => Inverse(count + repair ^ piece);

    private static void AddTimes(Span<byte> to, ReadOnlySpan<byte> from, byte factor)
    {
        if (factor == 0)
            return;
        int log = Log[factor];
        for (int i = 0; i < to.Length; i++)
        {
            if (from[i] != 0)
                to[i] ^= Exp[log + Log[from[i]]];
        }
    }

    public static byte[] Repair(ReadOnlySpan<byte[]> pieces, int repair)
    {
        var made = new byte[pieces[0].Length];
        for (int j = 0; j < pieces.Length; j++)
            AddTimes(made, pieces[j], Factor(pieces.Length, repair, j));
        return made;
    }

    /// <summary>Fills the gaps (null) in <paramref name="pieces"/>. False when there are too few repair pieces.</summary>
    public static bool Fill(byte[][] pieces, byte[][] repairs)
    {
        var lost = new System.Collections.Generic.List<int>();
        for (int j = 0; j < pieces.Length; j++)
        {
            if (pieces[j] == null)
                lost.Add(j);
        }
        int n = lost.Count;
        if (n == 0)
            return true;
        var rows = new byte[n][];
        var right = new byte[n][];
        int have = 0;
        for (int r = 0; r < repairs.Length && have < n; r++)
        {
            if (repairs[r] == null)
                continue;
            var sum = (byte[])repairs[r].Clone();
            for (int j = 0; j < pieces.Length; j++)
            {
                if (pieces[j] != null)
                    AddTimes(sum, pieces[j], Factor(pieces.Length, r, j));
            }
            rows[have] = new byte[n];
            for (int c = 0; c < n; c++)
                rows[have][c] = Factor(pieces.Length, r, lost[c]);
            right[have++] = sum;
        }
        if (have < n)
            return false;
        for (int c = 0; c < n; c++)
        {
            int pivot = c;
            while (rows[pivot][c] == 0)
                pivot++;
            (rows[c], rows[pivot]) = (rows[pivot], rows[c]);
            (right[c], right[pivot]) = (right[pivot], right[c]);
            byte scale = Inverse(rows[c][c]);
            Scale(rows[c], scale);
            Scale(right[c], scale);
            for (int r = 0; r < n; r++)
            {
                byte factor = rows[r][c];
                if (r == c || factor == 0)
                    continue;
                AddTimes(rows[r], rows[c], factor);
                AddTimes(right[r], right[c], factor);
            }
        }
        for (int c = 0; c < n; c++)
            pieces[lost[c]] = right[c];
        return true;
    }

    private static void Scale(byte[] row, byte factor)
    {
        int log = Log[factor];
        for (int i = 0; i < row.Length; i++)
        {
            if (row[i] != 0)
                row[i] = Exp[log + Log[row[i]]];
        }
    }
}
