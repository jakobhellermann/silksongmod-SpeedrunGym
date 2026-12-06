using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SpeedrunGym.Source.SkipWait;

/// The rules layer: which fsms a skip may currently target, and how long one that was picked stays skippable.
internal static class SkipRules {
    /// scene events that always skip, identified by object name prefix and fsm name
    private static readonly (string objectPrefix, string fsmName)[] skippableFsms = [
        ("Weakness Scene", "Control"),
        ("Churchkeeper Intro Scene", "Control"),
        ("Silk Heart", "Control"),
        ("door_", "Wake Up"),
        ("door_", "Travel Control"), // the melody lift's arrival cinematic
        ("memory_orb", "Control"),
        ("Memory Control", "Memory Control"),
        ("Silk Heart Memory Return", "Silk Heart Memory Return"),
        ("Bone Beast Corpse", "Death"),
        ("Lace NPC Citadel Meet", "Control"),
        ("Boss Scene", "Sequence"),
        ("Intro Sequence", "First Challenge"), // Grand Mother Silk intro
        ("Death Sequence", "Control"), // Grand Mother Silk's death normal ending
        ("Mapper NPC", "Ring Shout"), // Shakra's entrance before her first meeting
        ("Heart Container UI", "Heart Container UI"), // the mask shard animation
    ];

    /// scene events that skip only while in one of the listed states
    private static readonly (string objectPrefix, string fsmName, string[] states)[] skippableStates = [
        // Grand Mother Silk's stagger into phase 4 and the rubble falling meanwhile
        ("Silk Boss", "Phase Control", ["Stagger Hit", "Stagger Fall", "Stagger Pause", "BG Break Sequence", "Rubble M", "Rubble Sides"]),
        // her rerise up to the roar, whose ATTACK CLEAR ends the rubble
        ("Silk Boss", "Control", ["Move Stop", "Move Stopped", "Rerise Pos", "Rerise Up", "Rerise Roar Antic", "Bound 2", "Unbound 2"]),
        // the mask shard pickup before it spawns its Heart Container UI
        ("Heart Piece", "Heart Container Control", ["Get", "Get And Shift Up"]),
    ];

    /// scene events that skip only while the hero is held, not in their idle loop
    private static readonly (string objectPrefix, string fsmName)[] skippableWhileHeroHeld = [
        ("Bone Beast NPC", "Interaction"), // first encounter, departure and arrival of the Bell Beast
    ];

    /// fsm templates that skip while a state runs them
    private static readonly string[] skippableTemplates = [
        "heart_death_outro", // a memory boss's heart animation and dialogue, then the return out of the memory
    ];

    private const string RoarExit = "ROAR EXIT";

    internal static IEnumerable<PlayMakerFSM> Skippable(IEnumerable<PlayMakerFSM> fsms) =>
        fsms.Where(fsm => IsSkippableThroughout(fsm) || IsInSkippableState(fsm) || IsRunningSkippableTemplate(fsm) || IsHoldingHero(fsm)
                          || IsConversation(fsm) || IsHeldPrompt(fsm) || IsStunningRoar(fsm));

    private static bool IsRunningSkippableTemplate(PlayMakerFSM fsm) =>
        fsm.Fsm.ActiveState is { } state
        && state.Actions.OfType<RunFSM>().Any(r => r.fsmTemplateControl.fsmTemplate is { } template && skippableTemplates.Contains(template.name));

    private static bool IsHoldingHero(PlayMakerFSM fsm) =>
        IsHeroHeld()
        && skippableWhileHeroHeld.Any(s => fsm.FsmName == s.fsmName && fsm.gameObject.name.StartsWith(s.objectPrefix));

    private static bool IsHeroHeld() => !HeroController.instance.acceptingInput || HeroController.instance.IsInputBlocked();

    private static bool IsInSkippableState(PlayMakerFSM fsm) =>
        fsm.isActiveAndEnabled
        && skippableStates.Any(s => fsm.FsmName == s.fsmName
                                    && fsm.gameObject.name.StartsWith(s.objectPrefix)
                                    && s.states.Contains(fsm.ActiveStateName));

    private static bool IsSkippableThroughout(PlayMakerFSM fsm) =>
        skippableFsms.Any(s => fsm.FsmName == s.fsmName && fsm.gameObject.name.StartsWith(s.objectPrefix))
        || (fsm.isActiveAndEnabled && IsPromptFsm(fsm))
        || IsPerformanceAudience(fsm);

    /// skipped only as long as what made it skippable lasts, e.g. a boss intro's roar but not the fight that follows
    internal static Func<bool>? SkipUntil(PlayMakerFSM fsm) {
        if (IsSkippableThroughout(fsm)) return null;
        if (IsInSkippableState(fsm)) return () => !IsInSkippableState(fsm);
        if (IsRunningSkippableTemplate(fsm)) return () => !IsRunningSkippableTemplate(fsm);
        if (IsHoldingHero(fsm)) return () => !IsHeroHeld();
        if (IsConversation(fsm) || IsHeldPrompt(fsm)) return () => HeroController.instance.acceptingInput;
        return () => !IsStunningRoar(fsm);
    }

    /// scenes of a FastTravelCutscene, which skips its video when the static variable SkipCutscene is set
    private static readonly string[] fastTravelCutscenes = ["Cinematic_Stag_travel"];

    internal static bool IsFastTravelCutscene(string scene) => fastTravelCutscenes.Contains(scene);

    /// a video the game never lets you skip, e.g. Cinematic_Ending_A
    internal static bool IsUnskippableVideo(GameManager gm) =>
        gm.skippables?.FirstOrDefault() is CinematicPlayer { skipMode: SkipPromptMode.NOT_SKIPPABLE, videoIsPlaying: true };

    /// an npc conversation holding the hero, e.g. waiting for its shop to close between lines
    private static bool IsConversation(PlayMakerFSM fsm) =>
        fsm.isActiveAndEnabled
        && !HeroController.instance.acceptingInput
        && fsm.FsmStates.Any(state => state.Actions.Any(a => a is RunDialogueBase));

    /// a prompt in the world, e.g. to bind after a boss: one gameplay button continues while the hero is held
    private static bool IsHeldPrompt(PlayMakerFSM fsm) =>
        fsm.isActiveAndEnabled
        && !HeroController.instance.acceptingInput
        && !fsm.transform.IsChildOf(HeroController.instance.transform)
        && fsm.Fsm.ActiveState is { } state
        && ActionCatalog.IsButtonPrompt(state)
        && state.Actions.Any(a => a.Enabled && a is ListenForCast or ListenForJump or ListenForAttack);

    private static bool IsPromptFsm(PlayMakerFSM fsm) =>
        fsm.FsmStates.Any(state => state.Actions.OfType<ListenForPromptContinue>().Any());

    /// reacts to the hero playing the needolin, e.g. a gate whose locks open the longer she plays
    private static bool IsPerformanceAudience(PlayMakerFSM fsm) =>
        HeroPerformanceRegion.IsPerforming
        && fsm.isActiveAndEnabled
        && fsm.FsmStates.Any(state => state.Actions.Any(a => a.Enabled && a is CheckHeroPerformanceRegionBase));

    /// a stunning roar locks the hero until some fsm sends ROAR EXIT
    internal static bool IsRoarLocked(GameObject hero) => hero
        .GetComponents<PlayMakerFSM>()
        .Any(fsm => fsm.Fsm.ActiveState is { } state && state.Transitions.Any(t => t.EventName == RoarExit));

    internal static bool SendsRoarExit(PlayMakerFSM fsm, GameObject hero) =>
        fsm.FsmStates.SelectMany(state => state.Actions).Any(a => a switch {
            SendEventByName send => send.sendEvent.Value == RoarExit && Targets(fsm, send.eventTarget, hero),
            SendEventByNameV2 send => send.sendEvent.Value == RoarExit && Targets(fsm, send.eventTarget, hero),
            // sends ROAR EXIT itself
            CallMethodProper call => call.behaviour.Value == nameof(HeroController)
                && call.methodName.Value == nameof(HeroController.StopRoarLock)
                && fsm.Fsm.GetOwnerDefaultTarget(call.gameObject) == hero,
            _ => false,
        });

    private static bool Targets(PlayMakerFSM fsm, FsmEventTarget target, GameObject go) =>
        target.target is FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM
        && fsm.Fsm.GetOwnerDefaultTarget(target.gameObject) == go;

    /// the roar ends via StartRoarEmitter.OnExit or a StopRoarEmitter in a following state
    private static bool IsStunningRoar(PlayMakerFSM fsm) => fsm.isActiveAndEnabled && IsStunningRoar(fsm.Fsm.ActiveState);

    internal static bool IsStunningRoar(FsmState? state) =>
        state != null && state.Actions.Any(a => a.Enabled && a switch {
            StartRoarEmitter roar => roar.stunHero.Value,
            StartRoarEmitterV2 roar => roar.stunHero.Value,
            _ => false,
        });
}
