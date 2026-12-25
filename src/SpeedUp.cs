using System;
using System.Collections.Generic;
using System.Globalization;
using DiceModders.ModCore;
using UnityEngine;

namespace DiceModders.SpeedUp;

using Core = DiceModders.ModCore.ModCore;

/// <summary>
/// The players vote to run the match faster: one automatic vote when the rule's turn (20 by default) starts, whatever the speed is then (the same
/// question as the host's button would ask, <see cref="NextTarget"/>), and the CURRENT game host (after a host change the new
/// host) can start a vote at any time, once every 2 turns (from the last vote). Voters = the connected human players; more than half yes passes,
/// half or more no fails, no answer in 30 s fails. A passed vote switches the phase clock (<see cref="GameClock"/>) and Time.timeScale to the
/// lobby rule's factor (x2 by default) at a network time the host picks 2 s ahead, the same on every computer: the host publishes the clock's
/// pieces with their exact float bits (<see cref="SpeedState"/>). Combat stays fixed-step (one tick per 0.1 s of phase time), so results do not
/// change - only how fast they play. While faster, the vote is about going back to normal speed. The host's console command <c>speed N</c>
/// sets the speed for everybody through the same switch. After a host change the speed is normal again (the new host starts a fresh state).
/// </summary>
internal static class SpeedUp
{
    internal const string StateKey = "speedup.state";
    internal const string BallotKey = "speedup.ballot";
    /// <summary>The turn of the automatic vote (the lobby rule speedup.autoTurn, 20 by default; fixed for the match).</summary>
    internal static int AutoVoteTurn => Rules.AutoTurn;
    internal const int CooldownTurns = 2;
    internal const int VoteSeconds = 30;
    /// <summary>How far ahead (network seconds) the host puts a switch, so the state reaches every computer first.</summary>
    internal const float SwitchLead = 2f;

    private sealed class Vote
    {
        public int Seq;
        public int Target;
        public ulong Starter;
        public List<ulong> Voters = new List<ulong>();
        public readonly Dictionary<ulong, bool> Ballots = new Dictionary<ulong, bool>();
        public bool Open = true;
    }

    // host
    private static readonly System.Random Rng = new System.Random();
    private static Vote _vote;
    private static int _seq;
    private static int _lastVoteTurn = int.MinValue / 2;
    private static bool _autoDone;
    private static float _voteEndsAt = -1f;
    private static string _matchKey = string.Empty;
    private static string _lastForeign;
    private static ulong _readFrom;     // the host whose state this computer follows
    private static ulong _hostSeen;     // the game host at the last look (a change resets the speed)

    // every computer
    private static readonly Dictionary<int, bool> Mine = new Dictionary<int, bool>();
    private static float _receivedAt;

    /// <summary>The mod is on and the rule is on for this match: votes (turn 20, the host's button).</summary>
    internal static bool On => Plugin.On && Rules.Value;

    /// <summary>The mod is on here and a match runs: this computer follows the game host's speed state (votes or the host's console command).</summary>
    internal static bool Synced => Plugin.On && Core.Match.Running;

    /// <summary>The rule's factor (1..3).</summary>
    internal static int Factor => Rules.Factor;

    /// <summary>The factor the phase clock runs with now (1 = normal).</summary>
    internal static float CurrentFactor => GameClock.Factor;

    /// <summary>The last state the host published in this match (or this host's own), or null.</summary>
    internal static SpeedState Current { get; private set; }

    /// <summary>A new vote, a stage change or a speed change.</summary>
    internal static event Action Changed;

    /// <summary>Somebody's ballot changed while a vote is open.</summary>
    internal static event Action BallotsChanged;

    internal static void Install()
    {
        Core.Match.Started += OnStarted;
        Core.Match.Rejoined += OnRejoined;
        Core.Match.Ended += OnEnded;
        Core.Match.GameOver += OnGameOver;
        Core.Match.PhaseEntered += OnPhase;
        Core.Lobby.PlayerValues.Changed += OnValues;
        Core.Lobby.Changed += OnLobby;
        GameClock.Switched += () => Raise(Changed);
    }

    private static void Raise(Action handler)
    {
        try { handler?.Invoke(); }
        catch (Exception e) { Plugin.Once("event:" + handler?.Method.Name, "speed-up (window): " + e); }
    }

    // ------------------------------------------------------------------ players

    /// <summary>The local player hosts the match now (the game host, which follows a host change).</summary>
    internal static bool IsHost => Core.Players.Local?.IsHost == true;

    internal static ulong LocalId => Core.Players.Local?.Id ?? 0UL;

    private static ulong HostId => Core.Players.Host?.Id ?? 0UL;

    internal static MatchPlayer Find(ulong id) => Core.Players.Find(id);

    /// <summary>
    /// This match's key: the islands' places (the host lays them out at random every match; a restored match keeps them), so a state left in Steam
    /// from an earlier match is never taken for this one. FNV-1a over the sorted (round(x) &lt;&lt; 32) ^ (uint)round(z) of every island.
    /// </summary>
    private static string MatchKey()
    {
        var players = Core.Players.All;
        var gs = players.Count > 0 ? players[0].Game.GameState : null;
        if (gs == null || !gs.islandsSpawned || players.Count == 0) return "0";
        var places = new List<long>(players.Count);
        foreach (var p in players)
        {
            var island = p.Island;
            if (island == null) continue;
            Vector3 pos = island.transform.position;
            places.Add(((long)Mathf.RoundToInt(pos.x) << 32) ^ (uint)Mathf.RoundToInt(pos.z));
        }
        places.Sort();
        ulong h = 1469598103934665603UL;
        foreach (long place in places)
        {
            h ^= (ulong)place;
            h *= 1099511628211UL;
        }
        return h.ToString("x16", CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ match events

    private static void OnStarted()
    {
        GameClock.Reset();
        Current = null;
        Mine.Clear();
        _vote = null;
        _voteEndsAt = -1f;
        Clock.StopVote();
        _matchKey = MatchKey();
        _autoDone = Core.Match.Turn > AutoVoteTurn;
        _lastVoteTurn = int.MinValue / 2;
        _hostSeen = HostId;
        if (Core.Lobby.InLobby) Core.Lobby.PlayerValues.Set(BallotKey, string.Empty);
        // every computer with the mod follows the host's clock (votes need the lobby rule; the host's console `speed` does not)
        if (!Plugin.On) return;
        if (IsHost) PublishFresh();
        else ReadHost();
        Raise(Changed);
    }

    /// <summary>The host's state at the start of a match or after it took the match over: normal speed, no vote, a new number range.</summary>
    private static void PublishFresh()
    {
        _seq = Rng.Next(1, 1_000_000) * 100;
        Publish(new SpeedState { Match = _matchKey, Seq = _seq });
    }

    private static void OnRejoined()
    {
        if (!Plugin.On) return;
        _matchKey = MatchKey();
        _hostSeen = HostId;
        if (!IsHost) ReadHost();
        Raise(Changed);
    }

    private static void OnEnded()
    {
        bool published = !string.IsNullOrEmpty(Core.Lobby.PlayerValues.Get(Core.Lobby.LocalSteamId, StateKey));
        GameClock.Reset();
        Current = null;
        Mine.Clear();
        _vote = null;
        _voteEndsAt = -1f;
        _hostSeen = 0;
        Clock.StopVote();
        if (Core.Lobby.InLobby)
        {
            Core.Lobby.PlayerValues.Set(BallotKey, string.Empty);
            // the last computer that published a state clears it (the game host may be gone already at the match end)
            if (published) Core.Lobby.PlayerValues.Set(StateKey, string.Empty);
        }
        Raise(Changed);
    }

    private static void OnGameOver()
    {
        if (_vote != null) _vote.Open = false;
        _voteEndsAt = -1f;
        Clock.StopVote();
    }

    /// <summary>
    /// The game host changed (it left and another player took the match over): the speed is normal again. The new host starts a fresh state
    /// (and can set the speed again by a vote or the console); the others follow it as soon as it is published. True when it changed.
    /// </summary>
    private static bool CheckHost()
    {
        ulong host = HostId;
        if (host == 0 || host == _hostSeen) return false;
        bool first = _hostSeen == 0;
        _hostSeen = host;
        if (first) return false;
        Plugin.L.LogInfo("speed-up: the game host changed; the game runs at normal speed again");
        if (host == LocalId)
        {
            _matchKey = MatchKey();
            GameClock.Reset();
            _vote = null;
            _voteEndsAt = -1f;
            Clock.StopVote();
            _autoDone = Core.Match.Turn > AutoVoteTurn;
            _lastVoteTurn = int.MinValue / 2;
            PublishFresh();
            Raise(Changed);
        }
        else ReadHost();
        return true;
    }

    private static void OnPhase(MatchPhase phase)
    {
        if (!Synced) return;
        try
        {
            CheckHost();
            if (!IsHost)
            {
                if (HostId != _readFrom) ReadHost();
                return;
            }
            if (!On) return;   // the automatic vote needs the lobby rule
            if (!_autoDone && Core.Match.Turn >= AutoVoteTurn)
            {
                _autoDone = true;
                bool nothingToAsk = NextTarget == 1 && CurrentFactor == 1f;   // the lobby set the speed to x1 and the game runs at x1
                if (nothingToAsk) Plugin.L.LogInfo($"speed-up: turn {AutoVoteTurn}, no vote: the rule's speed is x1 and the game runs at x1");
                else if (_vote == null || !_vote.Open) Begin(NextTarget, 0UL);
            }
        }
        catch (Exception e) { Plugin.Once("phase", "speed-up (phase): " + e); }
    }

    private static void OnLobby()
    {
        if (!Synced) return;
        try
        {
            CheckHost();
            if (On && IsHost && _vote != null && _vote.Open) Decide(_vote);   // a voter left: the vote may be decided now
        }
        catch (Exception e) { Plugin.Once("lobby", "speed-up (lobby change): " + e); }
    }

    // ------------------------------------------------------------------ following the host (every computer)

    private static void OnValues(ulong steamId)
    {
        if (!Synced) return;
        CheckHost();
        if (!IsHost && steamId == HostId) ReadHost();
        if (Current != null && Current.Stage == SpeedStage.Vote)
        {
            if (IsHost && _vote != null && _vote.Open && _vote.Voters.Contains(steamId))
            {
                bool? b = BallotOf(steamId);
                if (b.HasValue) Receive(steamId, _vote.Seq, b.Value);
            }
            Raise(BallotsChanged);
        }
    }

    /// <summary>The current game host's state for this match: its clock and vote (another match's or none: the game's own clock).</summary>
    private static void ReadHost()
    {
        if (IsHost) return;
        _matchKey = MatchKey();   // islands that arrived late count too
        _readFrom = HostId;
        var s = SpeedState.Read(Core.Lobby.PlayerValues.Get(_readFrom, StateKey));
        if (s != null && s.Match != _matchKey && s.Match != _lastForeign)
        {
            _lastForeign = s.Match;
            Plugin.L.LogInfo($"speed-up: the host's state belongs to another match ({s.Match}, this one {_matchKey}); the game's own clock is used.");
        }
        if (s == null || s.Match != _matchKey)
        {
            if (GameClock.InUse) GameClock.Reset();
            if (Current != null)
            {
                Current = null;
                Raise(Changed);
            }
            return;
        }
        Apply(s);
    }

    private static void Apply(SpeedState s)
    {
        GameClock.Set(s.Current, s.HasPending, s.Pending);
        bool news = Current == null || Current.Seq != s.Seq || Current.Stage != s.Stage;
        Current = s;
        if (!news) return;
        _receivedAt = Time.unscaledTime;
        if (s.Stage == SpeedStage.Vote) Clock.StartVote();
        else Clock.StopVote();
        Raise(Changed);
    }

    // ------------------------------------------------------------------ ballots (every computer)

    internal static int SecondsLeft => Current == null || Current.Stage != SpeedStage.Vote ? 0
        : Math.Max(0, (int)Math.Ceiling(Current.Seconds - (Time.unscaledTime - _receivedAt)));

    internal static bool CanVote
    {
        get
        {
            var s = Current;
            return s != null && s.Stage == SpeedStage.Vote && s.Voters.Contains(LocalId) && !Mine.ContainsKey(s.Seq) && SecondsLeft > 0;
        }
    }

    internal static bool? MyBallot => Current != null && Mine.TryGetValue(Current.Seq, out bool yes) ? yes : (bool?)null;

    internal static bool? BallotOf(ulong id)
    {
        var s = Current;
        if (s == null) return null;
        if (id == LocalId && Mine.TryGetValue(s.Seq, out bool my)) return my;
        string raw = Core.Lobby.PlayerValues.Get(id, BallotKey);
        if (string.IsNullOrEmpty(raw)) return null;
        string[] p = raw.Split('|');
        if (p.Length < 2 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n != s.Seq) return null;
        return p[1] == "y" ? true : p[1] == "n" ? false : (bool?)null;
    }

    internal static (int yes, int no) Count()
    {
        int yes = 0, no = 0;
        if (Current == null) return (0, 0);
        foreach (ulong id in Current.Voters)
        {
            bool? b = BallotOf(id);
            if (b == true) yes++;
            else if (b == false) no++;
        }
        return (yes, no);
    }

    internal static void Cast(bool yes)
    {
        if (!CanVote) return;
        int n = Current.Seq;
        Mine[n] = yes;
        Core.Lobby.PlayerValues.Set(BallotKey, n.ToString(CultureInfo.InvariantCulture) + "|" + (yes ? "y" : "n"));
        if (IsHost) Receive(LocalId, n, yes);
        Raise(BallotsChanged);
    }

    // ------------------------------------------------------------------ the host's button

    /// <summary>Why the host cannot start a vote now (null: it can). Text in the current language.</summary>
    internal static string WhyNot()
    {
        if (!On || !Core.Match.Running) return Tx.T("window.off");
        if (!IsHost) return Tx.T("window.hostOnly");
        if (_vote != null && _vote.Open) return Tx.T("window.busy");
        if (Factor <= 1 && CurrentFactor == 1f) return Tx.T("window.factorOne");
        int turn = Core.Match.Turn;
        if (turn - _lastVoteTurn < CooldownTurns) return Tx.T("window.cooldown", _lastVoteTurn + CooldownTurns);
        return null;
    }

    /// <summary>What the next vote would be about: the rule's factor, or 1 (back to normal) while faster.</summary>
    internal static int NextTarget => CurrentFactor == 1f ? Factor : 1;

    /// <summary>The host starts a vote; it votes Yes / No in the window like everybody else (starting a vote is not a yes).</summary>
    internal static bool StartVote()
    {
        if (WhyNot() != null) return false;
        Begin(NextTarget, LocalId);
        return true;
    }

    // ------------------------------------------------------------------ host: votes

    private static void Begin(int target, ulong starter)
    {
        var voters = new List<ulong>();
        foreach (var v in Core.Players.All)
            if (!v.IsAI && v.IsConnected) voters.Add(v.Id);
        if (voters.Count == 0) return;
        _lastVoteTurn = Core.Match.Turn;
        _vote = new Vote { Seq = ++_seq, Target = target, Starter = starter, Voters = voters };
        _voteEndsAt = Time.unscaledTime + VoteSeconds + 1f;   // a second more: the clients count from when the state reached them
        var s = State(SpeedStage.Vote, _vote);
        s.Seconds = VoteSeconds;
        Publish(s);
        Post(target == 1 ? "log.voteNormal" : "log.vote", target);
        Plugin.L.LogInfo($"speed-up: vote {_vote.Seq} for x{target} ({(starter == 0 ? "turn " + AutoVoteTurn : "the host")}), {voters.Count} voter(s)");
        // ballots that arrived before (Steam can deliver a voter's value before the host's own state change is applied here)
        foreach (ulong id in voters.ToArray())
        {
            bool? b = BallotOf(id);
            if (b.HasValue) Receive(id, _vote.Seq, b.Value);
        }
    }

    private static SpeedState State(SpeedStage stage, Vote v) => new SpeedState
    {
        Match = _matchKey,
        Seq = v != null ? v.Seq : _seq,
        Stage = stage,
        Target = v != null ? v.Target : 1,
        Voters = v != null ? v.Voters : new List<ulong>(),
        Starter = v != null ? v.Starter : 0UL,
        Current = GameClock.Current,
        HasPending = GameClock.HasPending,
        Pending = GameClock.Pending
    };

    internal static void Receive(ulong voter, int n, bool yes)
    {
        var v = _vote;
        if (v == null || !v.Open || v.Seq != n || !v.Voters.Contains(voter) || v.Ballots.ContainsKey(voter)) return;
        v.Ballots[voter] = yes;
        Decide(v);
    }

    /// <summary>
    /// Passes or fails the open vote once the result is clear. A voter who left counts no more (with two voters and one gone, the other decides);
    /// a ballot cast before leaving still counts.
    /// </summary>
    private static void Decide(Vote v)
    {
        if (v == null || !v.Open) return;
        int n = 0;
        foreach (ulong id in v.Voters)
            if (v.Ballots.ContainsKey(id) || Find(id)?.IsConnected == true) n++;
        int y = 0;
        foreach (bool b in v.Ballots.Values)
            if (b) y++;
        int no = v.Ballots.Count - y;
        if (n == 0) Fail(y, no);
        else if (y * 2 > n) Pass(y, no);
        else if (no * 2 >= n) Fail(y, no);
    }

    /// <summary>Host, every frame while its vote is open (<see cref="Clock"/>): no answer in time fails.</summary>
    internal static void CheckTimeout()
    {
        var v = _vote;
        if (v == null || !v.Open || _voteEndsAt < 0f || Time.unscaledTime < _voteEndsAt) return;
        int y = 0;
        foreach (bool b in v.Ballots.Values)
            if (b) y++;
        Fail(y, v.Ballots.Count - y);
    }

    private static void Pass(int yes, int no)
    {
        var v = _vote;
        v.Open = false;
        _voteEndsAt = -1f;
        float at = PlanSwitch(v.Target);
        var s = State(SpeedStage.Passed, v);
        s.Yes = yes;
        s.No = no;
        Publish(s);
        Post(v.Target == 1 ? "log.passedNormal" : "log.passed", v.Target);
        Plugin.L.LogInfo($"speed-up: vote {v.Seq} passed ({yes} yes, {no} no); x{v.Target} at network time {at.ToString("0.000", CultureInfo.InvariantCulture)}");
    }

    private static void Fail(int yes, int no)
    {
        var v = _vote;
        v.Open = false;
        _voteEndsAt = -1f;
        var s = State(SpeedStage.Failed, v);
        s.Yes = yes;
        s.No = no;
        Publish(s);
        Post("log.failed", yes, no);
        Plugin.L.LogInfo($"speed-up: vote {v.Seq} failed ({yes} yes, {no} no)");
    }

    /// <summary>
    /// Host: plans the switch to <paramref name="factor"/>: a network time 2 s ahead (after a still waiting switch), the phase time the clock gives
    /// it now (continuous), the new factor. Returns the switch's network time.
    /// </summary>
    private static float PlanSwitch(float factor)
    {
        float now = GameClock.NetworkTime;
        float at = now + SwitchLead;
        if (GameClock.HasPending && at <= GameClock.Pending.RawAt) at = GameClock.Pending.RawAt + 0.1f;
        SpeedSegment from = GameClock.HasPending && at >= GameClock.Pending.RawAt ? GameClock.Pending : GameClock.Current;
        var next = new SpeedSegment { Factor = factor, RawAt = at, ScaledAt = from.Map(at) };
        GameClock.Set(from, true, next);
        return at;
    }

    private static void Publish(SpeedState s)
    {
        if (Core.Lobby.InLobby) Core.Lobby.PlayerValues.Set(StateKey, s.Write());
        Apply(s);
    }

    /// <summary>A line in the game's log (the host's language; the game sends it to everybody).</summary>
    private static void Post(string key, params object[] values)
    {
        try { Core.Messages.Post(Tx.T(key, values)); }
        catch (Exception e) { Plugin.Once("post", "speed-up (log line): " + e.Message); }
    }

    // ------------------------------------------------------------------ the console command `speed`

    internal const float MinConsoleFactor = 0.25f, MaxConsoleFactor = 4f;

    /// <summary>
    /// True when `speed` must go through the synced clock instead of the game's local cheat: a match with two or more human players (the game
    /// refuses the cheat there; with another mod forcing it, it would change only this computer's clock), or any match with the Speed-up rule on
    /// (so the window shows it). A solo match without the rule keeps the game's command exactly.
    /// </summary>
    internal static bool HandlesConsole()
    {
        if (!Core.Match.Running) return false;
        int humans = 0;
        foreach (var p in Core.Players.All)
            if (!p.IsAI) humans++;
        if (humans == 0) return false;
        return humans >= 2 || On;
    }

    /// <summary>
    /// The host's `speed N` for everybody: the same synced switch as a passed vote (same state, the window shows it, later votes / commands
    /// continue from it). Refused (with the reason) for a non-host, when this mod is switched off here, when a lobby member lacks this mod (they
    /// could not follow), during a vote, or for a factor outside 0.25 .. 4.
    /// </summary>
    internal static bool ConsoleSpeed(float factor, out string message)
    {
        if (!Plugin.On) { message = $"{Plugin.Name} is switched off on this computer, so the speed cannot change for everyone."; return false; }
        if (!IsHost) { message = "Only the host can change the game speed."; return false; }
        if (float.IsNaN(factor) || factor < MinConsoleFactor || factor > MaxConsoleFactor)
        {
            message = $"The speed must be between {MinConsoleFactor.ToString(CultureInfo.InvariantCulture)} and {MaxConsoleFactor.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }
        string missing = Members.FirstMissing(Rules.Tag);
        if (missing != null) { message = $"{missing} does not have {Plugin.Name} {Plugin.Version}, so the speed cannot change for everyone."; return false; }
        if (_vote != null && _vote.Open) { message = "A speed vote is running; try again when it has ended."; return false; }
        float at = PlanSwitch(factor);
        var s = State(SpeedStage.Set, null);
        s.Seq = ++_seq;   // a new state number: every computer sees a new event, also for a second command in a row
        s.Starter = LocalId;
        s.Target = Mathf.Max(1, Mathf.RoundToInt(factor));
        Publish(s);
        string shown = factor.ToString("0.##", CultureInfo.InvariantCulture);
        Post("log.set", shown);
        Plugin.L.LogInfo($"speed-up: the host set x{shown} at network time {at.ToString("0.000", CultureInfo.InvariantCulture)} (console)");
        message = $"Game speed x{shown} for everyone in {SwitchLead.ToString(CultureInfo.InvariantCulture)} s.";
        return true;
    }
}
