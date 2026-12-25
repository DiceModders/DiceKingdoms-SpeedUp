using System;
using System.Collections.Generic;
using System.Globalization;

namespace DiceModders.SpeedUp;

internal enum SpeedStage
{
    None = 0,
    Vote = 1,
    Passed = 2,
    Failed = 3,
    /// <summary>The host set the speed with the console command <c>speed</c> (no vote).</summary>
    Set = 4
}

/// <summary>
/// One piece of the phase clock: phase time = (network time - <see cref="RawAt"/>) * <see cref="Factor"/> + <see cref="ScaledAt"/>. This is
/// exactly the game's own formula (<c>Cheats.NetworkTime</c>: (NetworkTime - networkTimeReference) * speedFactor + scaledNetworkTimeReference,
/// single-precision floats), so a piece is applied by writing its three numbers into the game's fields.
/// </summary>
internal struct SpeedSegment
{
    public float Factor;
    public float RawAt;
    public float ScaledAt;

    public static readonly SpeedSegment Identity = new SpeedSegment { Factor = 1f, RawAt = 0f, ScaledAt = 0f };

    public bool IsIdentity => Factor == 1f && RawAt == 0f && ScaledAt == 0f;

    public float Map(float raw) => (raw - RawAt) * Factor + ScaledAt;

    public bool SameAs(SpeedSegment o) => Bits(Factor) == Bits(o.Factor) && Bits(RawAt) == Bits(o.RawAt) && Bits(ScaledAt) == Bits(o.ScaledAt);

    internal static int Bits(float f) => BitConverter.SingleToInt32Bits(f);
}

/// <summary>
/// The game host's published speed-up state (player value <c>speedup.state</c>):
/// <c>s1|match|seq|stage|target|seconds|voters|yes|no|starter|current|pending</c>. A segment is <c>factor,rawAt,scaledAt</c> as the floats' bits in
/// hex (every computer uses exactly the same numbers); the pending segment is empty when there is none. <c>match</c> ties the state to this match
/// (Steam keeps player values between matches). Voters' ballots are their own player value <c>speedup.ballot</c> = <c>seq|y</c> or <c>seq|n</c>.
/// </summary>
internal sealed class SpeedState
{
    public string Match = string.Empty;
    public int Seq;
    public SpeedStage Stage;
    public int Target = 1;
    public int Seconds;
    public List<ulong> Voters = new List<ulong>();
    public int Yes, No;
    /// <summary>Who started the vote (or set the speed): the host's Steam id, 0 = the vote of turn 20.</summary>
    public ulong Starter;
    public SpeedSegment Current = SpeedSegment.Identity;
    public bool HasPending;
    public SpeedSegment Pending;

    private static string Hex(float f) => SpeedSegment.Bits(f).ToString("x8", CultureInfo.InvariantCulture);

    private static string Write(SpeedSegment s) => Hex(s.Factor) + "," + Hex(s.RawAt) + "," + Hex(s.ScaledAt);

    private static bool TryRead(string raw, out SpeedSegment s)
    {
        s = SpeedSegment.Identity;
        string[] p = raw.Split(',');
        if (p.Length != 3) return false;
        if (!int.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int f)
            || !int.TryParse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r)
            || !int.TryParse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int c)) return false;
        s = new SpeedSegment { Factor = BitConverter.Int32BitsToSingle(f), RawAt = BitConverter.Int32BitsToSingle(r), ScaledAt = BitConverter.Int32BitsToSingle(c) };
        return IsSane(s.Factor) && !float.IsNaN(s.RawAt) && !float.IsInfinity(s.RawAt) && !float.IsNaN(s.ScaledAt) && !float.IsInfinity(s.ScaledAt);
    }

    private static bool IsSane(float factor) => !float.IsNaN(factor) && factor >= 0.25f && factor <= 4f;

    public string Write()
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        var voters = new List<string>(Voters.Count);
        foreach (ulong v in Voters) voters.Add(v.ToString(inv));
        return string.Join("|", "s1", Match ?? string.Empty, Seq.ToString(inv), ((int)Stage).ToString(inv), Target.ToString(inv), Seconds.ToString(inv),
            string.Join(",", voters), Yes.ToString(inv), No.ToString(inv), Starter.ToString(inv), Write(Current), HasPending ? Write(Pending) : string.Empty);
    }

    public static SpeedState Read(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        string[] p = raw.Split('|');
        if (p.Length < 12 || p[0] != "s1") return null;
        CultureInfo inv = CultureInfo.InvariantCulture;
        var s = new SpeedState { Match = p[1] };
        if (!int.TryParse(p[2], NumberStyles.Integer, inv, out s.Seq)) return null;
        if (!int.TryParse(p[3], NumberStyles.Integer, inv, out int stage) || stage < 0 || stage > 4) return null;
        s.Stage = (SpeedStage)stage;
        int.TryParse(p[4], NumberStyles.Integer, inv, out s.Target);
        int.TryParse(p[5], NumberStyles.Integer, inv, out s.Seconds);
        foreach (string v in p[6].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            if (ulong.TryParse(v, NumberStyles.Integer, inv, out ulong id)) s.Voters.Add(id);
        int.TryParse(p[7], NumberStyles.Integer, inv, out s.Yes);
        int.TryParse(p[8], NumberStyles.Integer, inv, out s.No);
        ulong.TryParse(p[9], NumberStyles.Integer, inv, out s.Starter);
        if (!TryRead(p[10], out s.Current)) return null;
        if (p[11].Length > 0)
        {
            if (!TryRead(p[11], out s.Pending)) return null;
            s.HasPending = true;
        }
        return s;
    }
}
