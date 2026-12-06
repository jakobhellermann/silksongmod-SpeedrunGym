using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace SpeedrunGym.Source.SkipWait;

/// Entry point of the skip feature, plus the session state that outlives a single request.
internal static class SkipWaitFeature {
    private const float HoldRepeatAfter = 0.1f;

    private static ConfigEntry<KeyboardShortcut> shortcut = null!;

    internal static SkipRequest? Current { get; private set; }

    // a scene load can't be skipped, but the request goes on once the hero has entered the scene it loaded
    private static SceneLoad? pendingContinuation;

    // a scene from GameManager.LoadScene has no hero entering it; the request goes on once it registers its skippable
    private static LoadContinuation loadContinuation;

    private enum LoadContinuation {
        None,
        // the credits load the completion screen only after the fade of their skip, Cinematic_Stag_travel loads the
        // destination only once it has loaded itself
        NextLoad,
        Registration,
        // EndingSequence.Start begins its cards only after registering
        Update,
    }

    // Time.time of the press; -1 while no hold is tracked
    private static float holdSince = -1f;

    // a roar takes a press of its own, so a hold stops repeating at one
    private static bool holdStoppedAtRoar;

    // the last request's outcome, so a held key only reports to the console when it changes
    private static string? lastOutcome;

    internal static void BindConfig(ConfigFile config) {
        shortcut = config.Bind("Skip Wait",
            "Skip wait",
            KeyboardShortcut.Empty,
            "Skip cutscenes, dialogue and any wait time.");
    }

    internal static void Update() {
        if (IsShortcut(UnityInput.Current.GetKeyDown)) RequestSkip();
        UpdateHold();
        ContinueAfterSkippableRegistered();
    }

    internal static void RequestSkip() {
        SkipLog log = new();
        log.Line($"Skip requested (frame {Time.frameCount})");
        if (Current != null) {
            log.Line("Still skipping");
            return;
        }
        holdSince = Time.time;
        Report(RunSkip(log));
    }

    private static void UpdateHold() {
        if (holdSince < 0f) return;

        if (!IsShortcut(UnityInput.Current.GetKey)) {
            holdSince = -1f;
            holdStoppedAtRoar = false;
            // a fresh press always reports its outcome
            lastOutcome = null;
            return;
        }
        if (!holdStoppedAtRoar && Time.time - holdSince >= HoldRepeatAfter) Report(RunSkip());
    }

    /// unlike KeyboardShortcut.IsDown/IsPressed, other held keys don't block it, e.g. moving while skipping
    private static bool IsShortcut(Func<KeyCode, bool> mainKey) =>
        shortcut.Value.MainKey != KeyCode.None
        && mainKey(shortcut.Value.MainKey)
        && shortcut.Value.Modifiers.All(UnityInput.Current.GetKey);

    private static void Report(string outcome) {
        if (outcome == lastOutcome) return;
        lastOutcome = outcome;
        if (DebugModInterop.Installed) DebugModInterop.LogConsole(outcome);
    }

    internal static string RunSkip(SkipLog? log = null) {
        RequestPatches.Ensure();

        log ??= new SkipLog();
        SkipRequest request = new(log);
        Current = request;
        try {
            string outcome = request.Run();
            if (request.StoppedAtRoar) holdStoppedAtRoar = true;
            return outcome;
        } finally {
            Current = null;
        }
    }

    internal static void ContinueAfterSceneLoad(SceneLoad load) {
        Log($"waiting for the load of {load.TargetSceneName} to continue");
        pendingContinuation = load;
    }

    internal static void ContinueWithNextLoad() => loadContinuation = LoadContinuation.NextLoad;

    internal static void SceneTransitionBegun(SceneLoad load) {
        if (loadContinuation != LoadContinuation.NextLoad) return;
        loadContinuation = LoadContinuation.None;
        ContinueAfterSceneLoad(load);
    }

    internal static void LoadingFastTravelCutscene(string scene) {
        if (Current == null || !SkipRules.IsFastTravelCutscene(scene)) return;
        Log($"{scene} skips its video");
        StaticVariableList.SetValue("SkipCutscene", true);
        ContinueWithNextLoad();
    }

    internal static void LoadedWithoutEntry(SceneLoad load) {
        if (Current == null && loadContinuation != LoadContinuation.NextLoad) return;
        Log($"waiting for {load.TargetSceneName} to register its skippable to continue");
        loadContinuation = LoadContinuation.Registration;
    }

    internal static void SkippableRegistered() {
        if (loadContinuation == LoadContinuation.Registration) loadContinuation = LoadContinuation.Update;
    }

    private static void ContinueAfterSkippableRegistered() {
        if (loadContinuation != LoadContinuation.Update) return;
        loadContinuation = LoadContinuation.None;
        Log("continuing after the scene registered its skippable");
        Report(RunSkip());
    }

    /// after the entry gate's AfterEntry, which sends FINISH ENTRY to custom entry fsms like waking up on the ground
    internal static void ContinueOnceEntered() {
        if (pendingContinuation is not { } load) return;
        pendingContinuation = null;
        if (GameManager.instance.LastSceneLoad != load) {
            Log($"not continuing, another scene load replaced the one of {load.TargetSceneName}");
            return;
        }
        Log($"continuing after entering {load.TargetSceneName}");
        if (Current == null) Report(RunSkip());
    }

    private static void Log(string message) => (Current?.Log ?? new SkipLog()).Line(message);
}
