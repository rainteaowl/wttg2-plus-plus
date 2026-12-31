using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror.Threats
{
    /// <summary>
    /// WTTG2+ New Noir pair adapter (plus-plan P2, step 5):
    /// - Reads FemaleNoirBehavior / MaleNoirBehavior lifecycle (Absent on Casual, Visiting while ENEMY_STATE.NEWNOIR is held,
    ///   otherwise Waiting; New Noir has no TarotVengeance entry and no countdown timer).
    /// - Mirrors both pre-spawned figures ("PlusNewNoirFemale" with hammer active bit in Flags bit 0, and "PlusNewNoirMale").
    /// - Replays spatial female voice commands (ComeCloser, DontMove, NotThatClose, Boo) on FemaleNoirBehavior.myAho and
    ///   console-view jump scares (JumpHit4 / MaleNoirJump).
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class NewNoirAdapter : IPlusEnemyAdapter
    {
        public const string ActorFemaleId = "PlusNewNoirFemale";
        public const string ActorMaleId = "PlusNewNoirMale";

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];

        static bool bound;
        static Type femType, maleType, soundLookupType;
        static FieldInfo femInsField, maleInsField;
        static AccessTools.FieldRef<object, Animator> femAnimRef, maleAnimRef;
        static AccessTools.FieldRef<object, GameObject> femHammerRef;
        static AccessTools.FieldRef<object, bool> femDontMoveRef, femBehindRef, femRotationRef;
        static FieldInfo powerFemaleNoirField;
        static AccessTools.FieldRef<object, AudioHubObject> femAhoRef;
        static MethodInfo femStage8Method, femSpawn8Method;
        static FieldInfo sndComeCloser, sndNotThatClose, sndDontMove, sndBoo, sndMaleJump;
        static ENEMY_STATE noirEnemyEnum = (ENEMY_STATE)EnemySet.NewNoir;

        // Host dynamic bindings & polled state
        ActorDef hostFemDef, hostMaleDef;
        Component boundHostFem, boundHostMale;
        bool lastDontMove;

        public ThreatKind Kind { get { return ThreatKind.NewNoir; } }
        public byte EnemyStateValue { get { return EnemySet.NewNoir; } }
        public string Name { get { return "New Noir"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            femType = GameCompat.TypeOf("FemaleNoirBehavior");
            maleType = GameCompat.TypeOf("MaleNoirBehavior");
            soundLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            if (femType != null)
            {
                femInsField = AccessTools.Field(femType, "Ins");
                femAnimRef = Ref<Animator>(femType, "animator");
                femHammerRef = Ref<GameObject>(femType, "hammer");
                femDontMoveRef = Ref<bool>(femType, "dontMove");
                femBehindRef = Ref<bool>(femType, "behindJump");
                femRotationRef = Ref<bool>(femType, "checkPlayerRotation");
                powerFemaleNoirField = AccessTools.Field(typeof(PowerBehaviour), "FemaleNoir");
                femAhoRef = Ref<AudioHubObject>(femType, "myAho");
                femStage8Method = AccessTools.Method(femType, "Stage8thFloor");
                femSpawn8Method = AccessTools.Method(femType, "Spawn8thFloor");
            }
            if (maleType != null)
            {
                maleInsField = AccessTools.Field(maleType, "Ins");
                maleAnimRef = Ref<Animator>(maleType, "animator");
            }
            if (soundLookupType != null)
            {
                sndComeCloser = AccessTools.Field(soundLookupType, "ComeCloser");
                sndNotThatClose = AccessTools.Field(soundLookupType, "NotThatClose");
                sndDontMove = AccessTools.Field(soundLookupType, "DontMove");
                sndBoo = AccessTools.Field(soundLookupType, "Boo");
                sndMaleJump = AccessTools.Field(soundLookupType, "MaleNoirJump");
            }
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        static Component FemaleInstance()
        {
            EnsureBound();
            if (femInsField == null) return null;
            var c = femInsField.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static Component MaleInstance()
        {
            EnsureBound();
            if (maleInsField == null) return null;
            var c = maleInsField.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostFemDef = hostMaleDef = null;
            boundHostFem = boundHostMale = null;
            lastDontMove = false;
            StopAudio();
        }

        public EnemyLifecycleEntry ReadState(ThreatTracker tracker)
        {
            EnsureBound();
            var entry = new EnemyLifecycleEntry
            {
                EnemyState = EnemySet.NewNoir,
                Phase = EnemyPhase.Absent,
                Step = ThreatStep.None,
                TimerSeconds = -1f,
            };
            if (FemaleInstance() == null || GameCompat.Difficulty == GameDifficulty.Casual) return entry;
            if (GameCompat.HasEnemy(noirEnemyEnum))
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.NewNoir) : ThreatStep.None;
                return entry;
            }
            entry.Phase = EnemyPhase.Waiting;
            return entry;
        }

        public void RegisterHostActors(List<ActorDef> into)
        {
            EnsureBound();
            boundHostFem = boundHostMale = null;
            hostFemDef = new ActorDef
            {
                Id = ActorFemaleId,
                DrivenOnHost = () => hostFemDef != null && hostFemDef.Root != null,
                ReadFlags = () =>
                {
                    Component f = boundHostFem;
                    if (f == null || femHammerRef == null) return 0;
                    GameObject h = femHammerRef(f);
                    return (byte)(h != null && h.activeSelf ? 1 : 0);
                },
                Depth = 0,
            };
            hostMaleDef = new ActorDef
            {
                Id = ActorMaleId,
                DrivenOnHost = () => hostMaleDef != null && hostMaleDef.Root != null,
                Depth = 0,
            };
            into.Add(hostFemDef);
            into.Add(hostMaleDef);
            RefreshHostActors();
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostFemDef == null || hostMaleDef == null) return;

            BindPreSpawned(FemaleInstance(), ref boundHostFem, hostFemDef, femAnimRef);
            BindPreSpawned(MaleInstance(), ref boundHostMale, hostMaleDef, maleAnimRef);

            // Poll dontMove transition (set inside a 2 s FireTimer lambda in PlayerRotated, cleared 10 s later on survive)
            bool dm = boundHostFem != null && femDontMoveRef != null && femDontMoveRef(boundHostFem);
            if (Patches.OperatorFeed.HostActive())
            {
                if (dm && !lastDontMove)
                    Patches.OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirDontMove);
                else if (!dm && lastDontMove && !GameCompat.HasEnemy(noirEnemyEnum))
                    Patches.OperatorFeed.Add(ThreatKind.NewNoir, ThreatPhase.End);
            }
            lastDontMove = dm;
        }

        static void BindPreSpawned(Component comp, ref Component boundComp, ActorDef def, AccessTools.FieldRef<object, Animator> animRef)
        {
            if (comp != boundComp)
            {
                boundComp = comp;
                if (comp != null)
                {
                    Animator anim = animRef != null ? animRef(comp) : comp.GetComponent<Animator>();
                    def.Root = comp.transform;
                    def.Animator = anim;
                    def.Renderers = comp.GetComponentsInChildren<Renderer>(true);
                    def.Lights = comp.GetComponentsInChildren<Light>(true);
                    def.Params = ActorRegistry.ReadAnimatorParams(def.Id, anim);
                }
                else
                {
                    ClearDef(def);
                }
            }
            else if (boundComp == null && !object.ReferenceEquals(def.Root, null))
            {
                boundComp = null;
                ClearDef(def);
            }
        }

        static void ClearDef(ActorDef d)
        {
            d.Root = null;
            d.Animator = null;
            d.Renderers = EmptyRenderers;
            d.Lights = EmptyLights;
            d.Params = EmptyParams;
        }

        public void RegisterGuestActors(List<ActorDef> into)
        {
            EnsureBound();
            Component fem = FemaleInstance();
            if (fem != null)
            {
                Animator anim = femAnimRef != null ? femAnimRef(fem) : fem.GetComponent<Animator>();
                if (anim != null) anim.applyRootMotion = false;
                into.Add(new ActorDef
                {
                    Id = ActorFemaleId,
                    Root = fem.transform,
                    Animator = anim,
                    Renderers = fem.GetComponentsInChildren<Renderer>(true),
                    Lights = fem.GetComponentsInChildren<Light>(true),
                    Params = ActorRegistry.ReadAnimatorParams(ActorFemaleId, anim),
                    RootMotionOff = true,
                    WriteFlags = f =>
                    {
                        if (fem == null || femHammerRef == null) return;
                        GameObject h = femHammerRef(fem);
                        bool want = (f & 1) != 0;
                        if (h != null && h.activeSelf != want) h.SetActive(want);
                    },
                    Depth = 0,
                });
            }

            Component male = MaleInstance();
            if (male != null)
            {
                Animator anim = maleAnimRef != null ? maleAnimRef(male) : male.GetComponent<Animator>();
                if (anim != null) anim.applyRootMotion = false;
                into.Add(new ActorDef
                {
                    Id = ActorMaleId,
                    Root = male.transform,
                    Animator = anim,
                    Renderers = male.GetComponentsInChildren<Renderer>(true),
                    Lights = male.GetComponentsInChildren<Light>(true),
                    Params = ActorRegistry.ReadAnimatorParams(ActorMaleId, anim),
                    RootMotionOff = true,
                    Depth = 0,
                });
            }
        }

        public void TickGuest(bool hostPaused) { }

        public void StopAudio()
        {
            Component fem = FemaleInstance();
            AudioHubObject hub = fem != null && femAhoRef != null ? femAhoRef(fem) : null;
            if (hub == null) return;
            KillClip(hub, sndComeCloser);
            KillClip(hub, sndNotThatClose);
            KillClip(hub, sndDontMove);
            KillClip(hub, sndBoo);
        }

        static void KillClip(AudioHubObject hub, FieldInfo f)
        {
            AudioFileDefinition afd = Sound(f);
            if (afd != null && afd.AudioClip != null) hub.KillSound(afd.AudioClip);
        }

        public string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            EnsureBound();
            if (phase == ThreatPhase.End || phase == ThreatPhase.Kill)
            {
                StopAudio();
                return phase == ThreatPhase.End ? "new noir quiet" : null;
            }
            if (phase != ThreatPhase.Step) return null;

            Component fem = FemaleInstance();
            AudioHubObject hub = fem != null && femAhoRef != null ? femAhoRef(fem) : null;
            switch (step)
            {
                case ThreatStep.NewNoirComeCloser:
                {
                    AudioFileDefinition afd = Sound(sndComeCloser);
                    if (hub == null || afd == null) return null;
                    hub.PlaySound(afd);
                    return "new noir come closer";
                }
                case ThreatStep.NewNoirDontMove:
                {
                    AudioFileDefinition afd = Sound(sndDontMove);
                    if (hub == null || afd == null) return null;
                    hub.PlaySound(afd);
                    return "new noir dont move";
                }
                case ThreatStep.NewNoirTooClose:
                {
                    AudioFileDefinition afd = Sound(sndNotThatClose);
                    if (hub != null && afd != null) hub.PlaySound(afd);
                    if (consoleView && GameManager.AudioSlinger != null && LookUp.SoundLookUp != null)
                        GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit4);
                    return "new noir too close";
                }
                case ThreatStep.NewNoirFemaleJump:
                {
                    AudioFileDefinition afd = Sound(sndBoo);
                    if (hub != null && afd != null) hub.PlaySound(afd);
                    if (consoleView && GameManager.AudioSlinger != null && LookUp.SoundLookUp != null)
                        GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit4);
                    return "new noir female jump";
                }
                case ThreatStep.NewNoirMaleJump:
                {
                    if (!consoleView || GameManager.AudioSlinger == null) return null;
                    AudioFileDefinition afd = Sound(sndMaleJump);
                    if (afd == null) return null;
                    GameManager.AudioSlinger.PlaySound(afd);
                    return "new noir male jump";
                }
                default:
                    return null;
            }
        }

        public string Backing()
        {
            EnsureBound();
            Component fem = FemaleInstance();
            if (fem != null && fem.transform.position.sqrMagnitude > 25f) return "FemaleNoirBehavior at " + fem.transform.position;
            Component male = MaleInstance();
            if (male != null && male.transform.position.sqrMagnitude > 25f) return "MaleNoirBehavior at " + male.transform.position;
            // staged: the 8th floor visit waits for the power to come back, the behind jump for the player
            PowerBehaviour pb = EnvironmentManager.PowerBehaviour;
            if (pb != null && powerFemaleNoirField != null && (bool)powerFemaleNoirField.GetValue(pb)) return "NewNoir staged for power on";
            if (fem != null && ((femBehindRef != null && femBehindRef(fem)) || (femRotationRef != null && femRotationRef(fem)))) return "NewNoir behind jump staged";
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            Component fem = FemaleInstance();
            if (fem == null) return EnemyStartResult.No("New Noir is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if (GameCompat.HasEnemy(noirEnemyEnum)) return EnemyStartResult.No("already visiting");
            if (hurryOnly) return EnemyStartResult.No("New Noir has no countdown timer");
            if (femStage8Method == null || femSpawn8Method == null) return EnemyStartResult.No("spawn hook missing");
            femStage8Method.Invoke(fem, null);
            femSpawn8Method.Invoke(fem, null);
            return EnemyStartResult.Yes();
        }
    }
}
