using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Silksong.AssetHelper.ManagedAssets;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SpeedrunGym.Source;

public enum DummyContactDamage {
    Off,
    EffectOnly,
    Damage,
}

[RequireComponent(typeof(HealthManager))]
public class TrainingDummyBehaviour : MonoBehaviour {
    private const int Hp = 10000;
    private const int RefillBelowHp = 1000;

    private DamageHero[] damageHeroes = null!;
    private float defaultRecoilSpeed;

    private HealthManager healthManager = null!;
    private Recoil recoil = null!;

    private void Awake() {
        healthManager = GetComponent<HealthManager>();
        healthManager.AddHP(Hp, Hp);

        // cached before SetTakesKnockback can zero it via SetRecoilSpeed
        recoil = GetComponent<Recoil>();
        defaultRecoilSpeed = recoil.RecoilSpeedBase;

        gameObject.name = "Training Dummy";

        GetComponent<ConstrainPosition>().enabled = false;

        var control = GetComponents<PlayMakerFSM>().First(x => x.Fsm.Name == "Control");
        control.SetState("Idle");
        foreach (var fsm in GetComponents<PlayMakerFSM>()) {
            fsm.enabled = false;
        }

        GetComponent<tk2dSpriteAnimator>().enabled = false;

        foreach (var persistent in GetComponentsInChildren<PersistentBoolItem>(true)) {
            persistent.enabled = false;
        }

        damageHeroes = GetComponentsInChildren<DamageHero>(true);
    }

    private void Update() {
        if (healthManager.hp < RefillBelowHp) {
            healthManager.RefillHP();
        }
    }

    public void SetContactDamage(DummyContactDamage mode) {
        foreach (var damageHero in damageHeroes) {
            damageHero.enabled = mode != DummyContactDamage.Off;
        }
    }

    public void SetTakesKnockback(bool value) {
        recoil.SetRecoilSpeed(value ? defaultRecoilSpeed : 0f);
    }
}

public class TrainingDummy : IDisposable {
    private const string Section = "Training Dummy";
    private const int SpawnOffset = 4;

    private static ConfigEntry<KeyboardShortcut> spawnDummyShortcut = null!;
    private static ConfigEntry<KeyboardShortcut> despawnDummiesShortcut = null!;
    private static ConfigEntry<DummyContactDamage> contactDamage = null!;
    private static ConfigEntry<bool> takeKnockback = null!;

    private readonly List<TrainingDummyBehaviour> spawnedDummies = [];

    private readonly ManagedAsset<GameObject> trainingDummyAsset = ManagedAsset<GameObject>.FromSceneAsset(
        "Song_25",
        "Black Thread States/Normal World/Song Reed Grand (2)");

    internal static DummyContactDamage ContactDamageMode => contactDamage.Value;

    public void Dispose() {
        GC.SuppressFinalize(this);
        trainingDummyAsset.Unload();
        DespawnTrainingDummies();
    }

    internal void BindConfig(ConfigFile config) {
        spawnDummyShortcut = config.Bind(Section,
            "Spawn training dummy",
            KeyboardShortcut.Empty,
            "Spawn a grand reed as target practice.");
        despawnDummiesShortcut = config.Bind(Section,
            "Despawn training dummies",
            KeyboardShortcut.Empty,
            "Despawn all training dummies.");
        contactDamage = config.Bind(Section,
            "Contact damage",
            DummyContactDamage.EffectOnly,
            "Off: No damage. EffectOnly: knockback etc. Damage: regular contact damage.");
        takeKnockback = config.Bind(Section, "Take knockback", false, "Whether the training dummy takes knockback.");

        contactDamage.SettingChanged += (_, _) => ToggleContactDamage(contactDamage.Value);
        takeKnockback.SettingChanged += (_, _) => ToggleTakeKnockback(takeKnockback.Value);
    }

    private void ToggleContactDamage(DummyContactDamage mode) {
        PruneDestroyed();
        foreach (var dummy in spawnedDummies) {
            dummy.SetContactDamage(mode);
        }
    }

    private void ToggleTakeKnockback(bool value) {
        PruneDestroyed();
        foreach (var dummy in spawnedDummies) {
            dummy.SetTakesKnockback(value);
        }
    }

    private IEnumerator InstantiateTrainingDummy() {
        var hero = HeroController.UnsafeInstance;
        if (!hero) yield break;

        trainingDummyAsset.Load();
        yield return trainingDummyAsset.Handle;
        var go = trainingDummyAsset.InstantiateAsset();

        var dummy = go.AddComponent<TrainingDummyBehaviour>();
        spawnedDummies.Add(dummy);

        dummy.SetContactDamage(contactDamage.Value);
        dummy.SetTakesKnockback(takeKnockback.Value);

        // spawn standing on the ground beside the hero
        float spawnX = hero.transform.position.x + (hero.cState.facingRight ? 1f : -1f) * SpawnOffset;
        float groundY = hero.transform.position.y;
        var groundHit = Physics2D.Raycast(new(spawnX, hero.transform.position.y),
            Vector2.down,
            30f,
            LayerMask.GetMask("Terrain"));
        if (groundHit.collider) groundY = groundHit.point.y;
        var rest = go.transform.Find("Rest Collider").GetComponent<BoxCollider2D>();
        float bottomLocalY = rest.offset.y - rest.size.y * 0.5f;
        go.transform.position = new(spawnX,
            groundY + 0.01f - bottomLocalY * go.transform.localScale.y,
            go.transform.position.z);

        Log.Info("Spawned training dummy");
    }

    private void PruneDestroyed() {
        spawnedDummies.RemoveAll(d => !d);
    }

    private void DespawnTrainingDummies() {
        PruneDestroyed();
        foreach (var dummy in spawnedDummies) {
            Object.Destroy(dummy.gameObject);
        }
        spawnedDummies.Clear();
    }

    internal void Spawn() {
        SpeedrunGymPlugin.StartCoroutine(InstantiateTrainingDummy());
    }

    internal void DespawnAll() {
        DespawnTrainingDummies();
    }

    internal void LateUpdate() {
        if (spawnDummyShortcut.Value.IsDown()) Spawn();
        if (despawnDummiesShortcut.Value.IsDown()) DespawnAll();
    }
}

[HarmonyPatch]
public class Patches {
    // Harpoon disables/enables DamageHero
    [HarmonyPrefix]
    [HarmonyPatch(typeof(DamageHero), nameof(DamageHero.ToggleDamaged))]
    private static bool PreventDamageHeroInDummy(DamageHero damageHero, bool enabled) {
        if (!damageHero || !damageHero.GetComponentInParent<TrainingDummyBehaviour>()) return true;
        if (TrainingDummy.ContactDamageMode == DummyContactDamage.Off) return false;

        return true;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
    private static void PreventTakeDamage(HeroController __instance, GameObject go, ref bool __state) {
        if (TrainingDummy.ContactDamageMode != DummyContactDamage.EffectOnly) return;
        if (!go || !go.GetComponentInParent<TrainingDummyBehaviour>()) return;
        __state = true;
        __instance.SetTakeNoDamage();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
    private static void RestoreTakeNoDamage(HeroController __instance, bool __state) {
        if (__state) __instance.EndTakeNoDamage();
    }
}
