using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using DiceModders.ModCore.Tools;

namespace DiceModders.SpeedUp;

using Core = DiceModders.ModCore.ModCore;   // inside DiceModders.* the bare name would be the namespace
using Ui = DiceModders.UiKit.UiKit;

/// <summary>
/// DiceKingdoms Speed-up: a lobby rule (off by default). The players vote to run the match faster - every timer, the disasters and the fights -
/// once at turn 20 and whenever the host starts a vote (every 2 turns); while faster, a vote can bring it back to normal. The host's console
/// command <c>speed N</c> sets the speed for everybody. Every computer switches at the same network time the host picks.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("DiceModders.ModCore")]
[BepInDependency("DiceModders.UiKit")]
[BepInProcess("Dice-Kingdoms.exe")]
public sealed class Plugin : BasePlugin
{
    // identity, rule keys and the player values are a protocol: every implementation of Speed-up uses the same ones
    public const string Guid = "org.dicemodders.dicekingdoms.speedup";
    public const string Name = "DiceKingdoms Speed-up";
    public const string Version = "1.0.0";

    internal static ManualLogSource L;
    /// <summary>The mod's own switch ([General] Enabled).</summary>
    internal static bool On;

    private static readonly HashSet<string> Logged = new();

    public override void Load()
    {
        Tx.Load();
        L = Log;
        Rules.Install();
        SpeedUp.Install();
        var patcher = new Patcher(Guid, Log);
        Hooks.Install(patcher);
        patcher.Summary();
        SpeedWindow.Install(Ui.CreateScope(Guid));

        Core.Mods.Switch(Config, affectsSimulation: true, description: "Turns the Speed-up rule of this mod on or off.")
            .WhenOn(() => { On = true; SpeedWindow.Refresh(); }, () => { On = false; SpeedWindow.Refresh(); });
    }

    /// <summary>Logs a problem once per key.</summary>
    internal static void Once(string key, string message)
    {
        if (Logged.Add(key)) L?.LogError(message);
    }
}
