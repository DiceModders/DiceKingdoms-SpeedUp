using System;
using Steamworks;

namespace DiceModders.SpeedUp;

using Core = DiceModders.ModCore.ModCore;

/// <summary>
/// Which lobby members have this mod: every ModCore publishes its rule tags in its Steam member data <c>modcore.mods</c>
/// ("v1;id|name|version|key,key;..."); a member has the rule when "speedup.on" is listed with this version. Read only when asked (the host's
/// console command, a player joining while the speed is changed), never polled.
/// </summary>
internal static class Members
{
    private const string ModsKey = "modcore.mods";

    /// <summary>The name of the first other lobby member who has not published <paramref name="tag"/> ("key@version"), or null when everybody has it.</summary>
    internal static string FirstMissing(string tag)
    {
        if (!Core.Lobby.InLobby) return null;
        foreach (var m in Core.Lobby.Members)
            if (!m.IsLocal && !Has(m.SteamId, tag)) return m.Name;
        return null;
    }

    /// <summary>The member published the rule tag (in the same mod version).</summary>
    internal static bool Has(ulong steamId, string tag)
    {
        string raw = Data(steamId);
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("v1", StringComparison.Ordinal)) return false;
        var parts = raw.Split(';');
        for (int i = 1; i < parts.Length; i++)
        {
            var fields = parts[i].Split('|');
            if (fields.Length < 4 || fields[3].Length == 0) continue;
            foreach (var key in fields[3].Split(','))
                if (key + "@" + fields[2] == tag) return true;
        }
        return false;
    }

    private static string Data(ulong steamId)
    {
        try
        {
            var current = Core.Lobby.Current;
            if (!current.HasValue) return null;
            var lobby = current.Value;
            // the generic enumerator only exposes Current; MoveNext lives on the non-generic interface
            var members = lobby.Members.GetEnumerator();
            var cursor = members.Cast<Il2CppSystem.Collections.IEnumerator>();
            while (cursor.MoveNext())
            {
                Friend friend = members.Current;
                if (friend.Id.Value == steamId) return lobby.GetMemberData(friend, ModsKey);
            }
        }
        catch (Exception e) { Plugin.Once("members", "speed-up: could not read a lobby member's mods: " + e.Message); }
        return null;
    }
}
