using System;
using DiceModders.ModCore;

namespace DiceModders.SpeedUp;

using Core = DiceModders.ModCore.ModCore;

/// <summary>
/// The lobby rules, under the heading "Speed-up": the switch (off by default) and the speed a passed vote switches to (x2 by default, 1 to 3).
/// Both change the simulation's timing, so one lobby member without this mod (same version) makes them fall back to the default for the whole
/// match (ModCore). Their keys and defaults are part of the protocol: other implementations of Speed-up use the same ones.
/// </summary>
internal static class Rules
{
    internal const string OnKey = "speedup.on";
    internal const string FactorKey = "speedup.factor";
    internal const string AutoTurnKey = "speedup.autoTurn";
    internal const int AutoTurnDefault = 20;

    private static LobbyRule<bool> _on;
    private static LobbyRule<int> _factor;
    private static LobbyRule<int> _autoTurn;

    /// <summary>The turn of the automatic vote (1..100, 20 by default), as fixed for this match.</summary>
    internal static int AutoTurn => _autoTurn != null ? Math.Clamp(_autoTurn.Value, 1, 100) : AutoTurnDefault;

    /// <summary>The rule as fixed for this match (votes need it).</summary>
    internal static bool Value => _on != null && _on.Value;

    /// <summary>The speed a passed vote switches to (1..3).</summary>
    internal static int Factor => _factor != null ? Math.Clamp(_factor.Value, 1, 3) : 2;

    /// <summary>What a lobby member must have published for the switch rule: "speedup.on@&lt;version&gt;" (ModCore's rule tag).</summary>
    internal static string Tag => OnKey + "@" + (_on?.ModVersion ?? Plugin.Version);

    internal static void Install()
    {
        _on = Core.Lobby.Rules.Toggle(OnKey, "Speed-up", false,
            "The players can vote to make the game run faster (every timer, the disasters and the fights): one automatic vote (at turn 20 unless changed), and the host can start a vote at any time (once every 2 turns). Off when a player does not have it.");
        _factor = Core.Lobby.Rules.Number(FactorKey, "Speed (x)", 2, 1, 3, 1,
            "How many times faster the game runs once a vote passed.", () => _on != null && _on.Live);
        _autoTurn = Core.Lobby.Rules.Number(AutoTurnKey, "Automatic vote at turn", AutoTurnDefault, 1, 100, 1,
            "The turn at which the players vote automatically.", () => _on != null && _on.Live);
        var heading = Core.Lobby.Groups.Get("speedup", "Speed-up");
        _on.InGroup(heading);   // first in the heading: shown as its tick
        _factor.InGroup(heading);
        _autoTurn.InGroup(heading);
    }
}
