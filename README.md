# DiceKingdoms Speed-up

A lobby rule for Dice Kingdoms (off by default): the players vote to make the match run faster - every timer, the disasters and the fights. Useful
when the combat or disaster phases of a long match take too long.

## The vote

- **Automatic vote:** when turn 20 starts (the turn is a lobby setting, 1 to 100), a vote opens by itself on every screen: "Should the game run at x2?",
  or "Back to normal speed?" when the game already runs faster by then (a vote the host started, or the console).
- **The host's button:** the host has a Speed-up button in the top bar. Its window starts a vote at any time, once every **2 turns** (counted from
  the last vote). After a host change the new host gets the button.
- The connected human players vote **Yes** or **No**, the host too (starting a vote does not count as a yes). More than half yes: the vote
  passes. Half or more no, or no answer in **30 s**: it fails. A player who leaves during the vote no longer counts.
- While the game runs faster, the next vote is about going **back to normal speed**.
- The window opens by itself for every vote and shows the current speed, the question, the count and the result. Every step is also a line in
  the game's log.
- After a host change the game runs at normal speed again; the new host can speed it up with a vote or the console.

## The console

The host can type `speed 2` (any speed from 0.25 to 4, `speed 1` = normal) in the game's console (F1) to set the speed for everybody, without a
vote. The window then shows "<host> set the game speed to x2". It is refused for players who are not the host, while a vote is running, and
when somebody in the lobby does not have this mod. Alone against computer players without the rule, `speed` is the game's own command.

## Lobby rules

| Rule | Default |
| --- | --- |
| Speed-up | off |
| Speed (x) | 2 (1 to 3): the speed a passed vote switches to |
| Automatic vote at turn | 20 (1 to 100): the turn of the automatic vote |

Every player in the match needs this mod (ModCore compares the mods in the lobby); with a player who does not have it the rule is off for the
match. While the speed is changed, a player without the mod cannot rejoin.

## Install

Needs BepInEx 6 (IL2CPP), [ModCore](https://github.com/DiceModders/DiceKingdoms-ModCore) 1.3.3 or newer, [UiKit](https://github.com/DiceModders/UiKit) 1.2.0
and [ModBridge](https://github.com/DiceModders/DiceKingdoms-ModBridge) 1.2.0 or newer. Put `DiceModders.SpeedUp.dll` into `BepInEx\plugins`, with the
game closed.

## Build

```
.\scripts\build.ps1 -GameDir "<your Dice-Kingdoms folder>"   # first time
.\scripts\build.ps1                                           # afterwards
```

The script builds the mod and copies it into the game's `BepInEx\plugins` folder (close the game first).

## How it works

- The game measures every phase, timer and combat tick in one clock: `Cheats.NetworkTime` = (network time - reference) x factor + scaled
  reference (the same clock its console command `speed` changes, together with Unity's time scale). The network time is the same on every
  computer (it is not scaled).
- When a vote passes (or the host types `speed`), the host picks a network time 2 s ahead and the clock's new reference values there, so the
  clock stays continuous. It publishes them as the floats' exact bits; every computer writes the same numbers into the game's clock fields and sets
  the time scale when the network time reaches that moment. Fights stay fixed-step, so their results do not change - only how fast they play.
- The vote and the clock are the host's values in the Steam lobby; every player's ballot is their own value there (ModCore's player values).
  Values left over from an earlier match are recognised and ignored.
- Two game methods are patched: the console command `speed` (it is taken over only in a match with two or more human players, or with the rule
  on) and the host's join approval (the same place ModCore's match guard uses; it refuses only while the speed is changed).

## Texts

`texts.json` holds the texts in English, German, French, Russian, Ukrainian and Chinese. A `DiceModders.SpeedUp.texts.json` next to the DLL wins
line by line.

## License

MIT
