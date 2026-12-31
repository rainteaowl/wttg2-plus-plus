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
    /// WTTG2+ Kidnapper adapter (plus-plan P2, step 2):
    /// - Reads KidnapperManager lifecycle (Absent on Casual or Halloween event, Removed via TarotVengeance, Visiting,
    ///   Released with timer, or Waiting for first key).
    /// - Mirrors the pre-spawned KidnapperNewBehaviour figure ("PlusKidnapper", including Animator and myHelperLight) and
    ///   KidnapperManager's moving floor-8 hallway AudioHubObject ("PlusKidnapperSound") through ActorRegistry.
    /// - Replays spatial hallway sounds (TheSource, 20 timed footsteps along floor 8, NothingHere) and jump/punch cues.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class KidnapperAdapter : IPlusEnemyAdapter
    {
        public const string ActorFigureId = "PlusKidnapper";
        public const string ActorSoundId = "PlusKidnapperSound";

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];

        static bool bound;
        static Type mgrType, behType, vengeanceType, soundLookupType;
        static PropertyInfo mgrProp;
        static FieldInfo mgrTimeField, mgrCanDoomField, mgrLeftHidingField, mgrStairwayField;
        static AccessTools.FieldRef<object, bool> mgrReleasedRef, mgrTimerActiveRef;
        static AccessTools.FieldRef<object, float> mgrTimeStampRef, mgrWindowRef;
        static AccessTools.FieldRef<object, GameObject> mgrAhoObjRef;
        static AccessTools.FieldRef<object, AudioHubObject> mgrAhoHubRef;
        static MethodInfo mgrReleaseMethod, mgrTimerChangeMethod;

        static FieldInfo behInsField;
        static AccessTools.FieldRef<object, Animator> behAnimatorRef;
        static AccessTools.FieldRef<object, AudioHubObject> behAhoRef;

        static MethodInfo vengeanceKilledMethod;
        static FieldInfo sndTheSource, sndNothingHere, sndStep1, sndStep2, sndStep3, sndJump, sndLine, sndPunch;
        static ENEMY_STATE kidEnemyEnum = (ENEMY_STATE)EnemySet.Kidnapper;
        /// <summary>The argument of TarotVengeance.Killed, built once (m3: read every host frame).</summary>
        static readonly object[] vengeanceArgs = { kidEnemyEnum };

        // Host dynamic bindings & polled transition flags
        ActorDef hostFigDef, hostSoundDef;
        Component boundHostFig;
        GameObject boundHostAho;
        bool lastCanDoom;
        bool lastLeftHiding;
        // Guest: last applied sound-active bit (flag bit 0) of the hallway hub; audio stops only when it falls (M3).
        bool guestSoundOn;
        static bool blackoutWalkSeen;

        // Guest bindings & timed footstep playback
        AudioHubObject guestWalkHub;
        GameObject guestWalkGo;
        int guestStepsLeft;
        float guestStepTimer;
        int guestStepIndex;

        public ThreatKind Kind { get { return ThreatKind.Kidnapper; } }
        public byte EnemyStateValue { get { return EnemySet.Kidnapper; } }
        public string Name { get { return "Kidnapper"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            mgrType = GameCompat.TypeOf("KidnapperManager");
            behType = GameCompat.TypeOf("KidnapperNewBehaviour");
            vengeanceType = GameCompat.TypeOf("TarotVengeance");
            soundLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            mgrProp = AccessTools.Property(typeof(EnemyManager), "KidnapperManager");
            if (mgrType != null)
            {
                mgrReleasedRef = Ref<bool>(mgrType, "kidnapperReleased");
                mgrTimerActiveRef = Ref<bool>(mgrType, "kidnapperTimerActive");
                mgrTimeStampRef = Ref<float>(mgrType, "kidnapperTimeStamp");
                mgrWindowRef = Ref<float>(mgrType, "kidnapperWindow");
                mgrAhoObjRef = Ref<GameObject>(mgrType, "theAho");
                mgrAhoHubRef = Ref<AudioHubObject>(mgrType, "myAho");
                mgrTimeField = AccessTools.Field(mgrType, "KidnapperTime");
                mgrCanDoomField = AccessTools.Field(mgrType, "CanDoom");
                mgrLeftHidingField = AccessTools.Field(mgrType, "LeftHiding");
                mgrStairwayField = AccessTools.Field(mgrType, "stairwayVector");
                mgrReleaseMethod = AccessTools.Method(mgrType, "ReleaseKidnapper");
                mgrTimerChangeMethod = AccessTools.Method(mgrType, "DevEnemyTimerChange", new[] { typeof(float) });
            }
            if (behType != null)
            {
                behInsField = AccessTools.Field(behType, "Ins");
                behAnimatorRef = Ref<Animator>(behType, "myAnimator");
                behAhoRef = Ref<AudioHubObject>(behType, "myAHO");
            }
            if (vengeanceType != null) vengeanceKilledMethod = AccessTools.Method(vengeanceType, "Killed", new[] { typeof(ENEMY_STATE) });
            if (soundLookupType != null)
            {
                sndTheSource = AccessTools.Field(soundLookupType, "TheSource");
                sndNothingHere = AccessTools.Field(soundLookupType, "NothingHere");
                sndStep1 = AccessTools.Field(soundLookupType, "KidnapperFootstep1");
                sndStep2 = AccessTools.Field(soundLookupType, "KidnapperFootstep2");
                sndStep3 = AccessTools.Field(soundLookupType, "KidnapperFootstep3");
                sndJump = AccessTools.Field(soundLookupType, "kidnapperjump");
                sndLine = AccessTools.Field(soundLookupType, "kidnapperline");
                sndPunch = AccessTools.Field(soundLookupType, "punch");
            }
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        internal static bool IsDisabled()
        {
            return GameCompat.Difficulty == GameDifficulty.Casual || (GameCompat.Events & DateEvents.Halloween) != 0;
        }

        internal static bool IsVengeanceKilled()
        {
            EnsureBound();
            if (vengeanceKilledMethod == null) return false;
            return (bool)vengeanceKilledMethod.Invoke(null, vengeanceArgs);
        }

        internal static bool ConsumeBlackoutWalkSeen()
        {
            bool v = blackoutWalkSeen;
            blackoutWalkSeen = false;
            return v;
        }

        internal static void ResetBlackoutWalkSeen()
        {
            blackoutWalkSeen = false;
        }

        static object ManagerInstance()
        {
            EnsureBound();
            if (mgrProp == null) return null;
            var obj = mgrProp.GetValue(null, null) as UnityEngine.Object;
            return obj != null ? (object)obj : null;
        }

        static Component BehaviourInstance()
        {
            EnsureBound();
            if (behInsField == null) return null;
            var c = behInsField.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static bool StaticFlag(FieldInfo f)
        {
            return f != null && (bool)f.GetValue(null);
        }

        static Vector3 StairwaySpot()
        {
            EnsureBound();
            if (mgrStairwayField != null)
            {
                object v = mgrStairwayField.GetValue(null);
                if (v is Vector3) return (Vector3)v;
            }
            return Vector3.zero;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostFigDef = null;
            hostSoundDef = null;
            boundHostFig = null;
            boundHostAho = null;
            lastCanDoom = false;
            lastLeftHiding = false;
            blackoutWalkSeen = false;
            guestSoundOn = false;
            StopAudio();
            guestWalkHub = null;
            guestWalkGo = null;
        }

        public EnemyLifecycleEntry ReadState(ThreatTracker tracker)
        {
            EnsureBound();
            var entry = new EnemyLifecycleEntry
            {
                EnemyState = EnemySet.Kidnapper,
                Phase = EnemyPhase.Absent,
                Step = ThreatStep.None,
                TimerSeconds = -1f,
            };
            object mgr = ManagerInstance();
            if (mgr == null || IsDisabled()) return entry;
            if (IsVengeanceKilled())
            {
                entry.Phase = EnemyPhase.Removed;
                return entry;
            }
            bool visiting = GameCompat.HasEnemy(kidEnemyEnum) || StaticFlag(mgrTimeField) || StaticFlag(mgrCanDoomField);
            if (visiting)
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.Kidnapper) : ThreatStep.None;
                return entry;
            }
            if (mgrTimerActiveRef != null && mgrTimerActiveRef(mgr))
            {
                entry.Phase = EnemyPhase.Released;
                if (mgrWindowRef != null && mgrTimeStampRef != null)
                {
                    float left = mgrWindowRef(mgr) - (Time.time - mgrTimeStampRef(mgr));
                    entry.TimerSeconds = left > 0f ? left : 0f;
                }
                return entry;
            }
            entry.Phase = EnemyPhase.Waiting;
            return entry;
        }

        public void RegisterHostActors(List<ActorDef> into)
        {
            EnsureBound();
            boundHostFig = null;
            boundHostAho = null;
            hostFigDef = new ActorDef
            {
                Id = ActorFigureId,
                DrivenOnHost = () => hostFigDef != null && hostFigDef.Root != null,
                Depth = 0,
            };
            hostSoundDef = new ActorDef
            {
                Id = ActorSoundId,
                DrivenOnHost = () => hostSoundDef != null && hostSoundDef.Root != null && hostSoundDef.Root.gameObject.activeSelf,
                ReadFlags = () => (byte)(StaticFlag(mgrCanDoomField) && boundHostAho != null && boundHostAho.activeSelf ? 1 : 0),
                Depth = 0,
            };
            into.Add(hostFigDef);
            into.Add(hostSoundDef);
            RefreshHostActors();
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostFigDef == null || hostSoundDef == null) return;

            // 1. Pre-spawned KidnapperNewBehaviour figure
            Component fig = BehaviourInstance();
            if (fig != boundHostFig)
            {
                boundHostFig = fig;
                if (fig != null)
                {
                    Animator anim = behAnimatorRef != null ? behAnimatorRef(fig) : fig.GetComponent<Animator>();
                    hostFigDef.Root = fig.transform;
                    hostFigDef.Animator = anim;
                    hostFigDef.Renderers = fig.GetComponentsInChildren<Renderer>(true);
                    hostFigDef.Lights = fig.GetComponentsInChildren<Light>(true);
                    hostFigDef.Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, anim);
                }
                else
                {
                    ClearDef(hostFigDef);
                }
            }
            else if (boundHostFig == null && !object.ReferenceEquals(hostFigDef.Root, null))
            {
                boundHostFig = null;
                ClearDef(hostFigDef);
            }

            // 2. Moving hallway audio hub (KidnapperManager.theAho)
            object mgr = ManagerInstance();
            GameObject aho = mgr != null && mgrAhoObjRef != null ? mgrAhoObjRef(mgr) : null;
            if (aho != boundHostAho)
            {
                boundHostAho = aho;
                hostSoundDef.Root = aho != null ? aho.transform : null;
            }
            else if (boundHostAho == null && !object.ReferenceEquals(hostSoundDef.Root, null))
            {
                boundHostAho = null;
                hostSoundDef.Root = null;
            }

            // 3. Poll CanDoom / LeftHiding transitions (set inside lambdas / Update without dedicated methods)
            bool canDoom = StaticFlag(mgrCanDoomField);
            bool leftHiding = StaticFlag(mgrLeftHidingField);
            if (Patches.OperatorFeed.HostActive())
            {
                if (canDoom && !lastCanDoom)
                {
                    blackoutWalkSeen = true;
                    Patches.OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperBlackoutWalk);
                }
                if (leftHiding && !lastLeftHiding)
                    Patches.OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperSpotted);
            }
            lastCanDoom = canDoom;
            lastLeftHiding = leftHiding;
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
            Component fig = BehaviourInstance();
            if (fig != null)
            {
                Animator anim = behAnimatorRef != null ? behAnimatorRef(fig) : fig.GetComponent<Animator>();
                if (anim != null) anim.applyRootMotion = false;
                into.Add(new ActorDef
                {
                    Id = ActorFigureId,
                    Root = fig.transform,
                    Animator = anim,
                    Renderers = fig.GetComponentsInChildren<Renderer>(true),
                    Lights = fig.GetComponentsInChildren<Light>(true),
                    Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, anim),
                    RootMotionOff = true,
                    Depth = 0,
                });
            }

            object mgr = ManagerInstance();
            guestWalkGo = mgr != null && mgrAhoObjRef != null ? mgrAhoObjRef(mgr) : null;
            guestWalkHub = mgr != null && mgrAhoHubRef != null ? mgrAhoHubRef(mgr) : null;
            if (guestWalkGo != null)
            {
                into.Add(new ActorDef
                {
                    Id = ActorSoundId,
                    Root = guestWalkGo.transform,
                    WriteFlags = f =>
                    {
                        // A cue can arrive before the ActorsMsg that raises the bit: only a fall stops the walk, and it
                        // keeps the NothingHere leave line, which the host plays as the bit drops.
                        bool on = (f & 1) != 0;
                        if (guestSoundOn && !on) StopWalkAudio(false);
                        guestSoundOn = on;
                    },
                    Depth = 0,
                });
            }
        }

        public void TickGuest(bool hostPaused)
        {
            if (guestStepsLeft <= 0 || hostPaused) return;
            if (guestWalkHub == null)
            {
                guestStepsLeft = 0;
                return;
            }
            guestStepTimer -= Time.deltaTime;
            if (guestStepTimer > 0f) return;
            guestStepTimer += 1f;
            guestStepsLeft--;
            AudioFileDefinition step = FootstepSound(guestStepIndex++);
            if (step != null)
            {
                Replay.Begin();
                try { guestWalkHub.PlaySound(step); }
                finally { Replay.End(); }
            }
        }

        static AudioFileDefinition FootstepSound(int i)
        {
            switch (i % 3)
            {
                case 0: return Sound(sndStep1);
                case 1: return Sound(sndStep2);
                default: return Sound(sndStep3);
            }
        }

        public void StopAudio()
        {
            StopWalkAudio(true);
        }

        /// <param name="killLeaveLine">False on a normal departure, so the NothingHere line queued with it plays out.</param>
        void StopWalkAudio(bool killLeaveLine)
        {
            guestStepsLeft = 0;
            guestStepTimer = 0f;
            if (guestWalkHub == null) return;
            KillClip(guestWalkHub, sndTheSource);
            if (killLeaveLine) KillClip(guestWalkHub, sndNothingHere);
            KillClip(guestWalkHub, sndStep1);
            KillClip(guestWalkHub, sndStep2);
            KillClip(guestWalkHub, sndStep3);
        }

        static void KillClip(AudioHubObject hub, FieldInfo f)
        {
            AudioFileDefinition afd = Sound(f);
            if (afd != null && afd.AudioClip != null) hub.KillSound(afd.AudioClip);
        }

        public string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            EnsureBound();
            if (phase == ThreatPhase.End)
            {
                StopWalkAudio(false);
                return "kidnapper quiet";
            }
            if (phase == ThreatPhase.Kill)
            {
                StopWalkAudio(true);
                if (!consoleView || GameManager.AudioSlinger == null) return null;
                AudioFileDefinition punch = Sound(sndPunch);
                if (punch == null) return null;
                GameManager.AudioSlinger.PlaySound(punch);
                return "kidnapper punch";
            }
            if (phase != ThreatPhase.Step) return null;

            switch (step)
            {
                case ThreatStep.KidnapperBlackoutWalk:
                {
                    if (guestWalkGo == null || guestWalkHub == null) return null;
                    guestWalkGo.SetActive(true);
                    guestWalkGo.transform.position = StairwaySpot();
                    AudioFileDefinition src = Sound(sndTheSource);
                    if (src != null) guestWalkHub.PlaySound(src);
                    guestStepsLeft = 20;
                    guestStepTimer = 5f;
                    guestStepIndex = 0;
                    return "kidnapper hallway walk";
                }
                case ThreatStep.KidnapperBlackoutLeave:
                {
                    guestStepsLeft = 0;
                    if (guestWalkHub == null) return null;
                    AudioFileDefinition nothing = Sound(sndNothingHere);
                    if (nothing != null) guestWalkHub.PlaySound(nothing);
                    return "kidnapper hallway leave";
                }
                case ThreatStep.KidnapperSpotted:
                    StopWalkAudio(true);
                    return "kidnapper walk cut";
                case ThreatStep.KidnapperPcJump:
                case ThreatStep.KidnapperDoorJump:
                {
                    StopWalkAudio(true);
                    Component fig = BehaviourInstance();
                    AudioHubObject figHub = fig != null && behAhoRef != null ? behAhoRef(fig) : null;
                    AudioFileDefinition line = Sound(sndLine);
                    if (figHub != null && line != null)
                        figHub.PlaySoundCustomDelay(line, step == ThreatStep.KidnapperPcJump ? 1f : 1.25f);
                    if (consoleView && GameManager.AudioSlinger != null)
                    {
                        AudioFileDefinition jump = Sound(sndJump);
                        if (jump != null) GameManager.AudioSlinger.PlaySound(jump);
                    }
                    return "kidnapper jump";
                }
                default:
                    return null;
            }
        }

        public string Backing()
        {
            EnsureBound();
            if (StaticFlag(mgrCanDoomField)) return "Kidnapper blackout walk";
            if (StaticFlag(mgrTimeField)) return "Kidnapper power event";
            Component fig = BehaviourInstance();
            if (fig != null && fig.transform.position.y > 0f)
                return "KidnapperNewBehaviour at " + fig.transform.position;
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            object mgr = ManagerInstance();
            if (mgr == null) return EnemyStartResult.No("Kidnapper is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if ((GameCompat.Events & DateEvents.Halloween) != 0) return EnemyStartResult.No("disabled during Halloween");
            if (IsVengeanceKilled()) return EnemyStartResult.No("removed by Vengeance");
            if (GameCompat.HasEnemy(kidEnemyEnum) || StaticFlag(mgrTimeField) || StaticFlag(mgrCanDoomField))
                return EnemyStartResult.No("already active");
            bool released = mgrReleasedRef != null && mgrReleasedRef(mgr);
            if (!released)
            {
                if (mgrReleaseMethod == null) return EnemyStartResult.No("release hook missing");
                mgrReleaseMethod.Invoke(mgr, null);
                if (hurryOnly) return EnemyStartResult.Yes();
            }
            if (mgrTimerChangeMethod == null) return EnemyStartResult.No("timer hook missing");
            mgrTimerChangeMethod.Invoke(mgr, new object[] { 1f });
            return EnemyStartResult.Yes();
        }
    }
}
