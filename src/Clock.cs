using System;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace DiceModders.SpeedUp;

/// <summary>
/// A hidden object that runs only while a speed switch waits for its network time (it applies it on time, also when nothing else happens) or
/// while a vote is open (the window's countdown once a second; on the host: the vote's timeout). Otherwise it is switched off and nothing runs.
/// </summary>
internal static class Clock
{
    private static GameObject _go;
    private static bool _watching, _voting;
    private static float _nextTick;

    /// <summary>Called once a second while a vote is open (the window's countdown); null when nobody listens.</summary>
    internal static Action Tick;

    internal static void Watch()
    {
        _watching = true;
        Wake();
    }

    internal static void StartVote()
    {
        _voting = true;
        _nextTick = 0f;
        Wake();
    }

    internal static void StopVote() => _voting = false;

    private static void Wake()
    {
        if (_go == null)
        {
            if (!ClassInjector.IsTypeRegisteredInIl2Cpp<SpeedUpClock>()) ClassInjector.RegisterTypeInIl2Cpp<SpeedUpClock>();
            _go = new GameObject("DiceModders Speed-up Clock") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(_go);
            _go.AddComponent<SpeedUpClock>();
        }
        _go.SetActive(true);
    }

    internal static void Update()
    {
        if (_watching)
        {
            try { _watching = GameClock.CheckPending(); }
            catch (Exception e) { _watching = false; Plugin.Once("clock", "speed-up clock: " + e); }
        }
        if (_voting)
        {
            try
            {
                SpeedUp.CheckTimeout();
                float now = Time.unscaledTime;
                if (now >= _nextTick)
                {
                    _nextTick = now + 1f;
                    Tick?.Invoke();
                }
            }
            catch (Exception e) { Plugin.Once("tick", "speed-up vote clock: " + e); }
            if (SpeedUp.Current == null || SpeedUp.Current.Stage != SpeedStage.Vote) _voting = false;
        }
        if (!_watching && !_voting && _go != null) _go.SetActive(false);
    }
}

internal sealed class SpeedUpClock : MonoBehaviour
{
    public SpeedUpClock(IntPtr ptr) : base(ptr) { }
    private void Update() => Clock.Update();
}
