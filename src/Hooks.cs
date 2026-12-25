using System;
using System.Globalization;
using CommandTerminal;
using DiceKingdoms.Game;
using DiceKingdoms.Meta;
using DiceModders.ModCore.Tools;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DiceModders.SpeedUp;

/// <summary>
/// Two small hooks:
/// <list type="bullet">
/// <item>The console command <c>speed</c> (<c>Cheats.FrontCommandSpeed</c>): in a match with two or more human players, or with the Speed-up
/// rule on, it goes to <see cref="SpeedUp.ConsoleSpeed"/> (the host's speed for everybody); otherwise the game's own local command runs
/// unchanged. The game's command takes <c>CommandArg[]</c> (a struct holding a string): the array is only read natively, never through the
/// interop wrappers.</item>
/// <item>The host's join approval (<c>GameState.&lt;StartNetworking&gt;b__69_5</c>, the same place ModCore's match guard uses): while the speed is
/// changed, a player without this mod is refused (their game would run another clock). The game is handed client id 0, so it takes its own
/// "no such player" branch.</item>
/// </list>
/// </summary>
internal static class Hooks
{
    internal static void Install(Patcher patcher)
    {
        patcher.Patch(typeof(Cheats), nameof(Cheats.FrontCommandSpeed), typeof(Hooks), prefix: nameof(SpeedCommand));
        patcher.Patch(typeof(GameState), nameof(GameState._StartNetworking_b__69_5), typeof(Hooks), prefix: nameof(Approval));
    }

    // ------------------------------------------------------------------ console

    // the interop declares the argument as Il2CppReferenceArray<CommandArg> (it treats the inline structs as references): only its Pointer is used
    public static bool SpeedCommand(Il2CppReferenceArray<CommandArg> args)
    {
        try
        {
            if (!SpeedUp.HandlesConsole()) return true;   // the game's own command (solo without the rule)
            IntPtr array = args != null ? args.Pointer : IntPtr.Zero;
            // CommandArg is { string String }: element i of the native array is the string pointer itself
            string text = Mem.ArrayLength(array) > 0 ? Mem.Str(Mem.ArrayElem(array, 0)) : "";
            if (!float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float factor))
            {
                Print(TerminalLogType.Error, "speed needs a number, for example: speed 2");
                return false;
            }
            bool ok = SpeedUp.ConsoleSpeed(factor, out string message);
            Print(ok ? TerminalLogType.ShellMessage : TerminalLogType.Error, message);
        }
        catch (Exception e) { Plugin.Once("console", "speed-up (console): " + e); }
        return false;
    }

    private static void Print(TerminalLogType type, string text)
    {
        var values = new Il2CppReferenceArray<Il2CppSystem.Object>(1);
        values[0] = (Il2CppSystem.String)text;
        Terminal.Log(type, "{0}", values);
        Plugin.L.LogInfo("speed-up (console): " + text);
    }

    // ------------------------------------------------------------------ join approval

    public static void Approval(ref ulong clientId)
    {
        try
        {
            if (clientId == 0 || !GameClock.InUse || !SpeedUp.IsHost || clientId == SpeedUp.LocalId) return;
            if (Members.Has(clientId, Rules.Tag)) return;
            Plugin.L.LogWarning($"{clientId} cannot join this match: the game speed was changed and they do not have {Plugin.Name} {Plugin.Version}.");
            clientId = 0;   // no player has this id: the game refuses and skips its rejoin
        }
        catch (Exception e) { Plugin.Once("approval", "speed-up (join check): " + e); }
    }
}
