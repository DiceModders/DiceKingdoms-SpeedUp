using System.Globalization;
using DiceModders.ModCore;
using DiceModders.UiKit;
using DiceModders.UiKit.Custom;
using DiceModders.UiKit.Native;
using UnityEngine;

namespace DiceModders.SpeedUp;

using Core = DiceModders.ModCore.ModCore;

/// <summary>
/// The Speed-up window and its top-bar button: the current speed, the vote's question with Yes / No for the voters, the countdown and tally
/// (once a second while voting), the result, and for the current game host a "vote for xN" / "vote for normal speed" button with the reason
/// when it cannot (cooldown, a vote running). The button is the host's (it follows a host change); the others see it while a vote is open or
/// while the game runs at another speed. The window opens by itself for every new vote. Display only: the host decides.
/// </summary>
internal static class SpeedWindow
{
    private static UiScope _ui;
    private static TopBarButtonHandle _button;
    private static UiWindow _window;
    private static UiText _speed, _question, _status, _why;
    private static UiContainer _ballot;
    private static UiButton _start;
    private static int _shownSeq = -1;
    private static Sprite _icon;

    internal static void Install(UiScope ui)
    {
        _ui = ui;
        _ui?.WhenReady(s => { _button = s.Native.TopBar.AddIconButton(Icon(), Tooltip(), Toggle, 24); Refresh(); });
        Core.Texts.LanguageChanged += () => { _button?.SetTooltip(Tooltip()); if (_window != null) { _window.Close(); Open(); } };
        Core.Match.Started += () => { _shownSeq = -1; Refresh(); };
        Core.Match.Ended += () => { _window?.Close(); Refresh(); };
        Core.Match.Rejoined += Refresh;
        Core.Match.PhaseEntered += _ => { Refresh(); Redraw(); };
        Core.Lobby.Changed += Redraw;
        SpeedUp.Changed += OnState;
        SpeedUp.BallotsChanged += Redraw;
    }

    private static string Tooltip() => Tx.T("button.tooltip", Speed(SpeedUp.CurrentFactor));

    private static string Speed(float factor) => factor.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Shown to the current game host while the rule is on; to everybody while a vote is open or the game runs at another speed.</summary>
    internal static void Refresh()
    {
        bool running = SpeedUp.On && Core.Match.Running;
        var s = SpeedUp.Current;
        bool changed = SpeedUp.Synced && SpeedUp.CurrentFactor != 1f;
        bool show = (running && (SpeedUp.IsHost || (s != null && s.Stage == SpeedStage.Vote))) || changed;
        _button?.SetTooltip(Tooltip());
        _button?.SetVisible(show);
        if (!running && !changed) _window?.Close();
    }

    private static void Toggle()
    {
        if (_window != null) { _window.Close(); return; }
        Open();
    }

    private static void OnState()
    {
        Refresh();
        var s = SpeedUp.Current;
        if (!SpeedUp.Synced) { _window?.Close(); return; }
        // a new vote opens the window by itself (once per vote)
        if (s != null && s.Stage == SpeedStage.Vote && _shownSeq != s.Seq)
        {
            _shownSeq = s.Seq;
            Open();
        }
        Redraw();
        Clock.Tick = s != null && s.Stage == SpeedStage.Vote && _window != null ? Redraw : null;
    }

    private static void Open()
    {
        if (!SpeedUp.Synced || _window != null) return;
        _window = _ui?.Custom.Window(w =>
        {
            w.Title(Tx.T("window.title")).Size(460f, 520f).Position(60f, 80f).Draggable().Closable();
            w.OnClose(() => { _window = null; _speed = _question = _status = _why = null; _ballot = null; _start = null; Clock.Tick = null; });
            _speed = w.Body.Paragraph("");
            _question = w.Body.Paragraph("");
            _ballot = w.Body.Row(r =>
            {
                r.Button(Tx.T("window.yes"), () => SpeedUp.Cast(true));
                r.Button(Tx.T("window.no"), () => SpeedUp.Cast(false));
            })?.Height(36f);   // without a height the row takes the window's free space and stretches the buttons
            _status = w.Body.Paragraph("");
            w.Body.Separator();
            _start = w.Body.Button(Tx.T("window.start"), () => { SpeedUp.StartVote(); Redraw(); });
            _why = w.Body.Paragraph("");
            w.Body.Paragraph(Tx.T("window.help", SpeedUp.AutoVoteTurn, SpeedUp.CooldownTurns));
        });
        var now = SpeedUp.Current;
        Clock.Tick = now != null && now.Stage == SpeedStage.Vote && _window != null ? Redraw : null;
        Redraw();
    }

    private static void Shown(UiElement element, bool shown)
    {
        var root = element?.Root;
        if (root != null && root.gameObject.activeSelf != shown) root.gameObject.SetActive(shown);
    }

    private static string NameOf(ulong id)
    {
        var p = SpeedUp.Find(id);
        if (p == null) return "?";
        return "<color=#" + ColorUtility.ToHtmlStringRGB(p.Color) + ">" + p.Name + "</color>";
    }

    private static void Redraw()
    {
        if (_window == null) return;
        var s = SpeedUp.Current;
        if (_speed != null) _speed.Value = Tx.T("window.now", Speed(SpeedUp.CurrentFactor));
        bool voting = s != null && s.Stage == SpeedStage.Vote;
        bool canVote = SpeedUp.CanVote;
        Shown(_ballot, canVote);

        bool set = s != null && s.Stage == SpeedStage.Set;
        string ask = s == null || s.Stage == SpeedStage.None || set ? ""
            : s.Target == 1 ? Tx.T("window.questionNormal") : Tx.T("window.questionFaster", s.Target);
        string by = s == null || s.Stage == SpeedStage.None ? ""
            : set ? Tx.T("window.set", NameOf(s.Starter), Speed(s.HasPending ? s.Pending.Factor : s.Current.Factor))
            : s.Starter == 0 ? Tx.T("window.byTurn", SpeedUp.AutoVoteTurn)
            : Tx.T("window.byHost", NameOf(s.Starter));
        bool? my = SpeedUp.MyBallot;
        string line = !voting || canVote ? ""
            : my == true ? Tx.T("window.votedYes")
            : my == false ? Tx.T("window.votedNo")
            : Tx.T("window.watch");
        if (_question != null)
        {
            _question.Value = string.Join("\n", new[] { by, ask, line }).Trim('\n');
            Shown(_question, _question.Value.Length > 0);
        }

        string text;
        if (voting)
        {
            var (y, n) = SpeedUp.Count();
            text = Tx.T("window.left", SpeedUp.SecondsLeft) + "\n" + Tx.T("window.tally", y, n, s.Voters.Count);
        }
        else if (s != null && s.Stage == SpeedStage.Passed) text = Tx.T(s.Target == 1 ? "window.passedNormal" : "window.passed", s.Yes, s.Voters.Count, s.Target);
        else if (s != null && s.Stage == SpeedStage.Failed) text = Tx.T("window.failed", s.Yes, s.No);
        else text = "";
        if (_status != null)
        {
            _status.Value = text;
            Shown(_status, text.Length > 0);
        }

        // the host's part
        bool host = SpeedUp.IsHost;
        string reason = host ? SpeedUp.WhyNot() : null;
        if (_start != null)
        {
            Shown(_start, host);
            _start.Text(SpeedUp.NextTarget == 1 ? Tx.T("window.startNormal") : Tx.T("window.startFaster", SpeedUp.NextTarget));
            _start.Interactable(host && reason == null);
        }
        if (_why != null)
        {
            _why.Value = host ? reason ?? "" : Tx.T("window.hostOnly");
            Shown(_why, host ? reason != null : !voting);
        }
    }

    // ------------------------------------------------------------------ the icon: a "fast forward" sign drawn like the game's bar icons

    /// <summary>
    /// Two triangles pointing right in the blue-grey of the game's own bar icons (their sprites are one flat light colour), 128 px with a margin
    /// like theirs; made once.
    /// </summary>
    private static Sprite Icon()
    {
        if (_icon != null) return _icon;
        Color32 colour = new Color(0.752f, 0.796f, 0.862f, 1f);
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "speed-up icon", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        texture.hideFlags = HideFlags.HideAndDontSave;
        var px = new Color32[size * size];
        // two triangles side by side, each 48 wide and 72 high, touching at the middle (4x4 supersampling for clean edges)
        float h = 36f, w = 48f, cx = size * 0.5f, cy = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int hits = 0;
                for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                    {
                        float fx = x + (sx + 0.5f) / 4f, fy = y + (sy + 0.5f) / 4f;
                        float dy = Mathf.Abs(fy - cy);
                        for (int t = 0; t < 2; t++)
                        {
                            float u = fx - (cx - w + t * w);
                            if (u >= 0f && u <= w && dy <= h * (1f - u / w)) { hits++; break; }
                        }
                    }
                px[y * size + x] = new Color32(colour.r, colour.g, colour.b, (byte)Mathf.RoundToInt(hits * 255f / 16f));
            }
        texture.SetPixels32(px);
        texture.Apply(true, false);
        _icon = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        _icon.name = "speed-up";
        _icon.hideFlags = HideFlags.HideAndDontSave;
        return _icon;
    }
}
