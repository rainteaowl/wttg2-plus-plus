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
    /// WTTG2+ Delfalco adapter (plus-plan P2, step 6):
    /// - Reads DelfalcoBehaviour lifecycle (Absent on Casual, Removed via TarotVengeance, Visiting, Released with short or
    ///   normal countdown timer, or Waiting until his site is visited).
    /// - Mirrors the pre-spawned DelfalcoBehaviour figure ("PlusDelfalco": pose, saw/body renderers, helperLight, Animator
    ///   parameters, and DelfalcoFootstepController running/dismissFootsteps via Flags bits 0-1).
    /// - Replays spatial cues (whistle in hallway/alley, chase voice line) and console-view chase/ambush jump audio.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class DelfalcoAdapter : IPlusEnemyAdapter
    {
        public const string ActorFigureId = "PlusDelfalco";

        /// <summary>DeSpawn parks him at the world origin; anything within this radius is not in the building.</summary>
        internal const float ParkedRadius = 5f;

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];

        static bool bound;
        static Type behType, footType, vengeanceType, soundLookupType;
        static FieldInfo behInsField;
        static AccessTools.FieldRef<object, Animator> behAnimRef;
        static AccessTools.FieldRef<object, AudioHubObject> behAhoRef, behAlleyAhoRef;
        static AccessTools.FieldRef<object, object> behFootRef;
        static AccessTools.FieldRef<object, bool> behReleasedRef, behFireActiveRef, behShortActiveRef;
        static AccessTools.FieldRef<object, float> behFireStampRef, behFireWindowRef, behShortStampRef, behShortWindowRef;
        static AccessTools.FieldRef<object, bool> behChasingRef, behAlleyChaseRef, behPatrolRef, behCamsTrapRef, behAppearedCamsRef;
        static AccessTools.FieldRef<object, bool> behInAptRef, behNoticedAlleyRef, behDuringChaseKillRef, behStagedKillRef, behDuringKillRef;
        static AccessTools.FieldRef<object, bool> behStageKillRef, behAlleyPatrolRef, behDumpsterRef;
        static AccessTools.FieldRef<object, bool> footRunningRef, footDismissRef;
        static MethodInfo behReleaseMethod, behCalledMethod, behTimerChangeMethod, vengeanceKilledMethod;
        static FieldInfo sndChaseLine, sndChaseJump, sndChaseJumpB, sndWhistle, sndBehindJump, sndJumpA;
        static ENEMY_STATE delfEnemyEnum = (ENEMY_STATE)EnemySet.Delfalco;
        /// <summary>The argument of TarotVengeance.Killed, built once (m3: read every host frame).</summary>
        static readonly object[] vengeanceArgs = { delfEnemyEnum };

        ActorDef hostFigDef;
        Component boundHostFig;

        public ThreatKind Kind { get { return ThreatKind.Delfalco; } }
        public byte EnemyStateValue { get { return EnemySet.Delfalco; } }
        public string Name { get { return "Delfalco"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            behType = GameCompat.TypeOf("DelfalcoBehaviour");
            footType = GameCompat.TypeOf("DelfalcoFootstepController");
            vengeanceType = GameCompat.TypeOf("TarotVengeance");
            soundLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            if (behType != null)
            {
                behInsField = AccessTools.Field(behType, "Ins");
                behAnimRef = Ref<Animator>(behType, "myAnimator");
                behAhoRef = Ref<AudioHubObject>(behType, "myAho");
                behAlleyAhoRef = Ref<AudioHubObject>(behType, "alleywayCueAHO");
                behFootRef = Ref<object>(behType, "myFootstepController");
                behReleasedRef = Ref<bool>(behType, "released");
                behFireActiveRef = Ref<bool>(behType, "fireWindowActive");
                behShortActiveRef = Ref<bool>(behType, "shortFireWindowActive");
                behFireStampRef = Ref<float>(behType, "fireTimeStamp");
                behFireWindowRef = Ref<float>(behType, "fireWindow");
                behShortStampRef = Ref<float>(behType, "shortFireTimeStamp");
                behShortWindowRef = Ref<float>(behType, "shortFireWindow");
                behChasingRef = Ref<bool>(behType, "chasingPlayer");
                behAlleyChaseRef = Ref<bool>(behType, "alleywayChase");
                behPatrolRef = Ref<bool>(behType, "patrolStarted");
                behCamsTrapRef = Ref<bool>(behType, "stagedCamsTrap");
                behAppearedCamsRef = Ref<bool>(behType, "hasAppearedOnCams");
                behInAptRef = Ref<bool>(behType, "inApartment");
                behNoticedAlleyRef = Ref<bool>(behType, "noticedPlayerAlleyway");
                behDuringChaseKillRef = Ref<bool>(behType, "duringChaseKill");
                behStagedKillRef = Ref<bool>(behType, "stagedKill");
                behDuringKillRef = Ref<bool>(behType, "duringKill");
                behStageKillRef = Ref<bool>(behType, "stageKill");
                behAlleyPatrolRef = Ref<bool>(behType, "alleywayPatrolActive");
                behDumpsterRef = Ref<bool>(behType, "canStageDumpsterJump");
                behReleaseMethod = AccessTools.Method(behType, "ReleaseMe");
                behCalledMethod = AccessTools.Method(behType, "CalledDelfalco");
                behTimerChangeMethod = AccessTools.Method(behType, "DevEnemyTimerChange", new[] { typeof(float) });
            }
            if (footType != null)
            {
                footRunningRef = Ref<bool>(footType, "running");
                footDismissRef = Ref<bool>(footType, "dismissFootsteps");
            }
            if (vengeanceType != null) vengeanceKilledMethod = AccessTools.Method(vengeanceType, "Killed", new[] { typeof(ENEMY_STATE) });
            if (soundLookupType != null)
            {
                sndChaseLine = AccessTools.Field(soundLookupType, "delfalcoChaseLine");
                sndChaseJump = AccessTools.Field(soundLookupType, "delfalcoChaseJump");
                sndChaseJumpB = AccessTools.Field(soundLookupType, "delfalcoChaseJumpB");
                sndWhistle = AccessTools.Field(soundLookupType, "delfalcoWhistle");
                sndBehindJump = AccessTools.Field(soundLookupType, "delfalcoBehindJump");
                sndJumpA = AccessTools.Field(soundLookupType, "delfalcoJumpA");
            }
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        // Helpers for DelfalcoPatches
        static bool ReadFlag(object inst, AccessTools.FieldRef<object, bool> r)
        {
            EnsureBound();
            var uo = inst as UnityEngine.Object;
            return uo != null && r != null && r(inst);
        }

        /// <summary>
        /// His camera trap is shown: staged, and CamsOpened has put him in the hallway. hasAppearedOnCams is never reset by
        /// the game, so a second trap is told apart by his position (DeSpawn parks him at the origin, the hallway is y 39).
        /// </summary>
        internal static bool CamTrapShown(object inst)
        {
            var c = inst as Component;
            return c != null && ReadFlag(inst, behCamsTrapRef) && ReadFlag(inst, behAppearedCamsRef)
                && c.transform.position.sqrMagnitude > ParkedRadius * ParkedRadius;
        }

        /// <summary>Host: the camera trap holds his visit without the enemy mutex (ThreatTracker.Reconcile backing, R172).</summary>
        internal static bool CamTrapBacked()
        {
            return CamTrapShown(BehaviourInstance());
        }
        internal static bool PatrolStarted(object inst) { return ReadFlag(inst, behPatrolRef); }
        internal static bool InApartment(object inst) { return ReadFlag(inst, behInAptRef); }
        internal static bool NoticedAlley(object inst) { return ReadFlag(inst, behNoticedAlleyRef); }
        internal static bool DuringChaseKill(object inst) { return ReadFlag(inst, behDuringChaseKillRef); }
        internal static bool StagedKill(object inst) { return ReadFlag(inst, behStagedKillRef); }
        internal static bool DuringKill(object inst) { return ReadFlag(inst, behDuringKillRef); }

        internal static bool IsVengeanceKilled()
        {
            EnsureBound();
            if (vengeanceKilledMethod == null) return false;
            return (bool)vengeanceKilledMethod.Invoke(null, vengeanceArgs);
        }

        static Component BehaviourInstance()
        {
            EnsureBound();
            if (behInsField == null) return null;
            var c = behInsField.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostFigDef = null;
            boundHostFig = null;
            StopAudio();
        }

        public EnemyLifecycleEntry ReadState(ThreatTracker tracker)
        {
            EnsureBound();
            var entry = new EnemyLifecycleEntry
            {
                EnemyState = EnemySet.Delfalco,
                Phase = EnemyPhase.Absent,
                Step = ThreatStep.None,
                TimerSeconds = -1f,
            };
            Component fig = BehaviourInstance();
            if (fig == null || GameCompat.Difficulty == GameDifficulty.Casual) return entry;
            if (IsVengeanceKilled())
            {
                entry.Phase = EnemyPhase.Removed;
                return entry;
            }
            bool visiting = GameCompat.HasEnemy(delfEnemyEnum)
                || (behChasingRef != null && behChasingRef(fig))
                || (behAlleyChaseRef != null && behAlleyChaseRef(fig))
                || (behPatrolRef != null && behPatrolRef(fig))
                || CamTrapShown(fig);
            if (visiting)
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.Delfalco) : ThreatStep.None;
                return entry;
            }
            if (behReleasedRef != null && behReleasedRef(fig))
            {
                entry.Phase = EnemyPhase.Released;
                if (behShortActiveRef != null && behShortActiveRef(fig) && behShortWindowRef != null && behShortStampRef != null)
                {
                    float left = behShortWindowRef(fig) - (Time.time - behShortStampRef(fig));
                    entry.TimerSeconds = left > 0f ? left : 0f;
                }
                else if (behFireActiveRef != null && behFireActiveRef(fig) && behFireWindowRef != null && behFireStampRef != null)
                {
                    float left = behFireWindowRef(fig) - (Time.time - behFireStampRef(fig));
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
            hostFigDef = new ActorDef
            {
                Id = ActorFigureId,
                DrivenOnHost = () => hostFigDef != null && hostFigDef.Root != null,
                ReadFlags = () => ReadFootFlags(boundHostFig),
                Depth = 0,
            };
            into.Add(hostFigDef);
            RefreshHostActors();
        }

        static byte ReadFootFlags(Component fig)
        {
            if (fig == null || behFootRef == null) return 0;
            object fc = behFootRef(fig);
            if ((fc as UnityEngine.Object) == null) return 0;
            int bits = 0;
            if (footRunningRef != null && footRunningRef(fc)) bits |= 1;
            if (footDismissRef != null && footDismissRef(fc)) bits |= 2;
            return (byte)bits;
        }

        static void WriteFootFlags(Component fig, byte flags)
        {
            if (fig == null || behFootRef == null) return;
            object fc = behFootRef(fig);
            if ((fc as UnityEngine.Object) == null) return;
            if (footRunningRef != null) footRunningRef(fc) = (flags & 1) != 0;
            if (footDismissRef != null) footDismissRef(fc) = (flags & 2) != 0;
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostFigDef == null) return;
            Component fig = BehaviourInstance();
            if (fig != boundHostFig)
            {
                boundHostFig = fig;
                if (fig != null)
                {
                    Animator anim = behAnimRef != null ? behAnimRef(fig) : fig.GetComponent<Animator>();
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
            if (fig == null) return;
            Animator anim = behAnimRef != null ? behAnimRef(fig) : fig.GetComponent<Animator>();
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
                WriteFlags = f => WriteFootFlags(fig, f),
                Depth = 0,
            });
        }

        public void TickGuest(bool hostPaused) { }

        public void StopAudio()
        {
            Component fig = BehaviourInstance();
            if (fig == null) return;
            AudioHubObject hub = behAhoRef != null ? behAhoRef(fig) : null;
            AudioHubObject alleyHub = behAlleyAhoRef != null ? behAlleyAhoRef(fig) : null;
            KillClip(hub, sndWhistle);
            KillClip(hub, sndChaseLine);
            KillClip(alleyHub, sndWhistle);
        }

        static void KillClip(AudioHubObject hub, FieldInfo f)
        {
            AudioFileDefinition afd = Sound(f);
            if (hub != null && afd != null && afd.AudioClip != null) hub.KillSound(afd.AudioClip);
        }

        public string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            EnsureBound();
            if (phase == ThreatPhase.End || phase == ThreatPhase.Kill)
            {
                StopAudio();
                return phase == ThreatPhase.End ? "delfalco quiet" : null;
            }
            if (phase != ThreatPhase.Step) return null;

            Component fig = BehaviourInstance();
            AudioHubObject hub = fig != null && behAhoRef != null ? behAhoRef(fig) : null;
            AudioHubObject alleyHub = fig != null && behAlleyAhoRef != null ? behAlleyAhoRef(fig) : null;

            switch (step)
            {
                case ThreatStep.DelfalcoChase:
                case ThreatStep.DelfalcoAlleyChase:
                {
                    AudioFileDefinition line = Sound(sndChaseLine);
                    if (hub != null && line != null)
                    {
                        if (step == ThreatStep.DelfalcoAlleyChase) hub.PlaySoundCustomDelay(line, 0.5f);
                        else hub.PlaySound(line);
                    }
                    if (consoleView && GameManager.AudioSlinger != null)
                    {
                        AudioFileDefinition jump = Sound(sndChaseJump);
                        if (jump != null) GameManager.AudioSlinger.PlaySound(jump);
                    }
                    return "delfalco chase";
                }
                case ThreatStep.DelfalcoAlleyPatrol:
                {
                    AudioFileDefinition whistle = Sound(sndWhistle);
                    if (alleyHub == null || whistle == null) return null;
                    alleyHub.PlaySoundCustomDelay(whistle, 2f);
                    return "delfalco alley whistle";
                }
                case ThreatStep.DelfalcoHomeApproach:
                {
                    AudioFileDefinition whistle = Sound(sndWhistle);
                    if (hub == null || whistle == null) return null;
                    hub.PlaySound(whistle);
                    return "delfalco hall whistle";
                }
                case ThreatStep.DelfalcoChaseKill:
                    return PlayConsoleSound(consoleView, sndChaseJumpB, "delfalco chase kill");
                case ThreatStep.DelfalcoBehindKill:
                    return PlayConsoleSound(consoleView, sndBehindJump, "delfalco behind kill");
                case ThreatStep.DelfalcoDoorKill:
                    return PlayConsoleSound(consoleView, sndJumpA, "delfalco door kill");
                default:
                    return null;
            }
        }

        static string PlayConsoleSound(bool consoleView, FieldInfo snd, string label)
        {
            if (!consoleView || GameManager.AudioSlinger == null) return null;
            AudioFileDefinition afd = Sound(snd);
            if (afd == null) return null;
            GameManager.AudioSlinger.PlaySound(afd);
            return label;
        }

        public string Backing()
        {
            EnsureBound();
            Component fig = BehaviourInstance();
            if (fig != null && fig.transform.position.sqrMagnitude > 25f) return "DelfalcoBehaviour at " + fig.transform.position;
            // parked at the origin while a trap, kill or alley patrol is staged
            if (ReadFlag(fig, behChasingRef) || ReadFlag(fig, behPatrolRef) || ReadFlag(fig, behInAptRef) || ReadFlag(fig, behCamsTrapRef)
                || ReadFlag(fig, behAlleyChaseRef) || ReadFlag(fig, behNoticedAlleyRef) || ReadFlag(fig, behAlleyPatrolRef) || ReadFlag(fig, behDumpsterRef)
                || ReadFlag(fig, behDuringChaseKillRef) || ReadFlag(fig, behStageKillRef) || ReadFlag(fig, behStagedKillRef) || ReadFlag(fig, behDuringKillRef))
                return "Delfalco staged or chasing";
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            Component fig = BehaviourInstance();
            if (fig == null) return EnemyStartResult.No("Delfalco is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if (IsVengeanceKilled()) return EnemyStartResult.No("removed by Vengeance");
            if (GameCompat.HasEnemy(delfEnemyEnum)) return EnemyStartResult.No("already active");
            bool released = behReleasedRef != null && behReleasedRef(fig);
            if (!released)
            {
                if (behReleaseMethod == null) return EnemyStartResult.No("release hook missing");
                behReleaseMethod.Invoke(fig, null);
                if (hurryOnly) return EnemyStartResult.Yes();
            }
            if (behShortActiveRef != null && behShortActiveRef(fig) && behShortWindowRef != null && behShortStampRef != null)
            {
                behShortWindowRef(fig) = 1f;
                behShortStampRef(fig) = Time.time;
                return EnemyStartResult.Yes();
            }
            if (behFireActiveRef != null && behFireActiveRef(fig) && behTimerChangeMethod != null)
            {
                behTimerChangeMethod.Invoke(fig, new object[] { 1f });
                return EnemyStartResult.Yes();
            }
            if (!hurryOnly && behCalledMethod != null)
            {
                behCalledMethod.Invoke(fig, null);
                return EnemyStartResult.Yes();
            }
            return EnemyStartResult.No("no Delfalco timer is running");
        }
    }
}
