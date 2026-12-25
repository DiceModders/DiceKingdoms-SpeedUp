using System;
using System.Globalization;
using DiceKingdoms.Meta;
using UnityEngine;

namespace DiceModders.SpeedUp;

/// <summary>
/// The game's phase clock on this computer. The game measures every phase, timer, banner and combat tick in <c>Cheats.NetworkTime</c> =
/// (NetworkTime - networkTimeReference) * speedFactor + scaledNetworkTimeReference (three float fields of the game's Cheats object; its console
/// command <c>speed</c> writes them and Time.timeScale). The speed-up writes a piece's exact numbers into those fields and sets Time.timeScale to its
/// factor, so the game's own clock does the arithmetic and every computer gets the same phase time for the same network time. While nothing is
/// switched the fields are the game's identity (1, 0, 0) and nothing is touched. A switch waits for its network time (<see cref="Clock"/> looks
/// once a frame, only while one waits).
/// </summary>
internal static class GameClock
{
    private static bool _active;
    private static SpeedSegment _current = SpeedSegment.Identity;
    private static bool _hasPending;
    private static SpeedSegment _pending;
    private static bool _timeScaleSet;

    /// <summary>A switch happened or waits (the clock is not the game's own any more): joiners need this mod.</summary>
    internal static bool InUse => _active;

    internal static SpeedSegment Current => _current;
    internal static bool HasPending => _hasPending;
    internal static SpeedSegment Pending => _pending;

    /// <summary>The factor the phase clock runs with now (1 = normal).</summary>
    internal static float Factor => _active ? _current.Factor : 1f;

    /// <summary>A waiting switch was applied, or the clock was set without one.</summary>
    internal static event Action Switched;

    /// <summary>The network time every computer shares (MLAPI: unscaled time + the host's offset).</summary>
    internal static float NetworkTime
    {
        get
        {
            var net = MLAPI.NetworkingManager.Singleton;
            return net != null ? net.NetworkTime : 0f;
        }
    }

    /// <summary>Takes the host's clock (exact floats); a switch whose time has passed is applied at once (the clock jumps to it).</summary>
    internal static void Set(SpeedSegment now, bool withPending, SpeedSegment next)
    {
        bool same = _current.SameAs(now) && _hasPending == withPending && (!withPending || _pending.SameAs(next));
        if (same) return;
        bool was = _active;
        _current = now;
        _hasPending = withPending;
        _pending = next;
        _active = !now.IsIdentity || withPending;
        if (_active || was) Write(_current);
        ApplyTimeScale();
        if (_hasPending)
        {
            if (CheckPending()) Clock.Watch();
        }
        else Raise();
    }

    /// <summary>Back to the game's own clock (match start / end, a host change); the time scale only if the speed-up changed it.</summary>
    internal static void Reset()
    {
        if (_active) Write(SpeedSegment.Identity);
        _active = false;
        _current = SpeedSegment.Identity;
        _hasPending = false;
        _pending = default;
        if (_timeScaleSet)
        {
            Time.timeScale = 1f;
            _timeScaleSet = false;
        }
    }

    /// <summary>Applies a waiting switch whose network time has come; true while one still waits.</summary>
    internal static bool CheckPending()
    {
        if (!_hasPending) return false;
        if (NetworkTime < _pending.RawAt) return true;
        _current = _pending;
        _hasPending = false;
        Write(_current);
        ApplyTimeScale();
        Plugin.L.LogInfo($"speed-up: the game runs at x{_current.Factor.ToString(CultureInfo.InvariantCulture)} now.");
        Raise();
        return false;
    }

    /// <summary>The phase time this clock gives a network time (a waiting switch included), without changing anything.</summary>
    internal static float MapAt(float raw)
    {
        if (!_active) return raw;
        return _hasPending && raw >= _pending.RawAt ? _pending.Map(raw) : _current.Map(raw);
    }

    private static void Write(SpeedSegment s)
    {
        var cheats = Cheats.instance;
        if (cheats == null) { Plugin.Once("clock:none", "speed-up: the game's clock object (Cheats) does not exist; the speed cannot change"); return; }
        cheats.networkTimeReference = s.RawAt;
        cheats.scaledNetworkTimeReference = s.ScaledAt;
        cheats.speedFactor = s.Factor;
    }

    private static void ApplyTimeScale()
    {
        float f = _current.Factor;
        if (f == 1f && !_timeScaleSet) return;
        Time.timeScale = f;
        _timeScaleSet = f != 1f;
    }

    private static void Raise()
    {
        try { Switched?.Invoke(); }
        catch (Exception e) { Plugin.Once("clock:event", "speed-up (clock event): " + e); }
    }
}
