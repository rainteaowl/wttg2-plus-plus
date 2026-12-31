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
    /// WTTG2+ Tanner adapter (plus-plan P2, step 3):
    /// - Reads TannerManager lifecycle (Absent on Casual, Removed via TarotVengeance, Visiting, Released with timer, or Waiting
    ///   for enough DOS coins spent).
    /// - Mirrors the pre-spawned TannerBehaviour figure ("PlusTanner", including its Normal/Custom rig + AnimatorController swap
    ///   via Flags bit 0, footsteps via Flags bit 1, and both headlights) plus its child syringe Animator ("PlusTannerSyringe").
    /// - Replays spatial cues (window knock, hallway laugh, desk voice line) and console-view jump/needle sounds.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class TannerAdapter : IPlusEnemyAdapter
    {
        public const string ActorFigureId = "PlusTanner";
        public const string ActorSyringeId = "PlusTannerSyringe";

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];

        static bool bound;
        static Type mgrType, behType, vengeanceType;
        static FieldInfo mgrInsField, mgrForceField;
        static AccessTools.FieldRef<object, bool> mgrHuntingRef, mgrActiveRef, mgrPopRef, mgrFireActiveRef;
        static AccessTools.FieldRef<object, float> mgrFireStampRef, mgrFireWindowRef;
        static AccessTools.FieldRef<object, AudioFileDefinition> mgrJumpSfxRef, mgrNeedleSfxRef, mgrWindowKnockRef;
        static MethodInfo mgrCallerMethod;

        static FieldInfo behInsField;
        static AccessTools.FieldRef<object, Animator> behAcRef, behSyringeAcRef;
        static AccessTools.FieldRef<object, GameObject> behSyringeRef;
        static AccessTools.FieldRef<object, AudioHubObject> behVoiceHubRef;
        static AccessTools.FieldRef<object, AudioFileDefinition> behLaughRef, behHavingFunRef;
        static AccessTools.FieldRef<object, bool> behCustomRef, behFootstepsRef;
        static MethodInfo behNormalMethod, behCustomMethod, behFootstepsMethod;

        static MethodInfo vengeanceKilledMethod;
        static ENEMY_STATE tannerEnemyEnum = (ENEMY_STATE)EnemySet.Tanner;
        /// <summary>The argument of TarotVengeance.Killed, built once (m3: read every host frame).</summary>
        static readonly object[] vengeanceArgs = { tannerEnemyEnum };

        // Host dynamic bindings
        ActorDef hostFigDef, hostSyringeDef;
        Component boundHostFig;
        GameObject boundHostSyringe;
        bool hostWasCustom;

        // Guest bindings
        ActorDef guestFigDef;
        bool guestFootstepsOn;

        public ThreatKind Kind { get { return ThreatKind.Tanner; } }
        public byte EnemyStateValue { get { return EnemySet.Tanner; } }
        public string Name { get { return "Tanner"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            mgrType = GameCompat.TypeOf("TannerManager");
            behType = GameCompat.TypeOf("TannerBehaviour");
            vengeanceType = GameCompat.TypeOf("TarotVengeance");

            if (mgrType != null)
            {
                mgrInsField = AccessTools.Field(mgrType, "Ins");
                mgrForceField = AccessTools.Field(mgrType, "ForcefullyReleased");
                mgrHuntingRef = Ref<bool>(mgrType, "IsHunting");
                mgrActiveRef = Ref<bool>(mgrType, "IsActive");
                mgrPopRef = Ref<bool>(mgrType, "tannerPopActivated");
                mgrFireActiveRef = Ref<bool>(mgrType, "fireWindowActive");
                mgrFireStampRef = Ref<float>(mgrType, "fireTimeStamp");
                mgrFireWindowRef = Ref<float>(mgrType, "fireWindow");
                mgrJumpSfxRef = Ref<AudioFileDefinition>(mgrType, "JumpSFX");
                mgrNeedleSfxRef = Ref<AudioFileDefinition>(mgrType, "NeedleSFX");
                mgrWindowKnockRef = Ref<AudioFileDefinition>(mgrType, "WindowKnockSFX");
                mgrCallerMethod = AccessTools.Method(mgrType, "TheCallerTanner");
            }
            if (behType != null)
            {
                behInsField = AccessTools.Field(behType, "Ins");
                behAcRef = Ref<Animator>(behType, "myAC");
                behSyringeRef = Ref<GameObject>(behType, "syringe");
                behSyringeAcRef = Ref<Animator>(behType, "syringeAC");
                behVoiceHubRef = Ref<AudioHubObject>(behType, "voiceHub");
                behLaughRef = Ref<AudioFileDefinition>(behType, "laughSFX");
                behHavingFunRef = Ref<AudioFileDefinition>(behType, "havingFunSFX");
                behCustomRef = Ref<bool>(behType, "TannerIsCustom");
                behFootstepsRef = Ref<bool>(behType, "processingFootSteps");
                behNormalMethod = AccessTools.Method(behType, "SwitchToNormal");
                behCustomMethod = AccessTools.Method(behType, "SwitchToCustom");
                behFootstepsMethod = AccessTools.Method(behType, "ToggleFootSteps", new[] { typeof(bool) });
            }
            if (vengeanceType != null) vengeanceKilledMethod = AccessTools.Method(vengeanceType, "Killed", new[] { typeof(ENEMY_STATE) });
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        internal static bool IsHunting(object mgr)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            return uo != null && mgrHuntingRef != null && mgrHuntingRef(mgr);
        }

        internal static bool IsVengeanceKilled()
        {
            EnsureBound();
            if (vengeanceKilledMethod == null) return false;
            return (bool)vengeanceKilledMethod.Invoke(null, vengeanceArgs);
        }

        static object ManagerInstance()
        {
            EnsureBound();
            if (mgrInsField == null) return null;
            var obj = mgrInsField.GetValue(null) as UnityEngine.Object;
            return obj != null ? (object)obj : null;
        }

        static Component BehaviourInstance()
        {
            EnsureBound();
            if (behInsField == null) return null;
            var c = behInsField.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static bool IsCustomModel(Component fig)
        {
            return fig != null && behCustomRef != null && behCustomRef(fig);
        }

        static bool AreFootstepsOn(Component fig)
        {
            return fig != null && behFootstepsRef != null && behFootstepsRef(fig);
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostFigDef = null;
            hostSyringeDef = null;
            boundHostFig = null;
            boundHostSyringe = null;
            hostWasCustom = false;
            guestFigDef = null;
            StopAudio();
        }

        public EnemyLifecycleEntry ReadState(ThreatTracker tracker)
        {
            EnsureBound();
            var entry = new EnemyLifecycleEntry
            {
                EnemyState = EnemySet.Tanner,
                Phase = EnemyPhase.Absent,
                Step = ThreatStep.None,
                TimerSeconds = -1f,
            };
            object mgr = ManagerInstance();
            if (mgr == null || GameCompat.Difficulty == GameDifficulty.Casual) return entry;
            if (IsVengeanceKilled())
            {
                entry.Phase = EnemyPhase.Removed;
                return entry;
            }
            bool visiting = (mgrActiveRef != null && mgrActiveRef(mgr)) || GameCompat.HasEnemy(tannerEnemyEnum);
            if (visiting)
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.Tanner) : ThreatStep.None;
                return entry;
            }
            if (mgrFireActiveRef != null && mgrFireActiveRef(mgr))
            {
                entry.Phase = EnemyPhase.Released;
                if (mgrFireWindowRef != null && mgrFireStampRef != null)
                {
                    float left = mgrFireWindowRef(mgr) - (Time.time - mgrFireStampRef(mgr));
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
            boundHostSyringe = null;
            hostWasCustom = false;
            hostFigDef = new ActorDef
            {
                Id = ActorFigureId,
                DrivenOnHost = () => hostFigDef != null && hostFigDef.Root != null,
                ReadFlags = () =>
                {
                    Component f = boundHostFig;
                    if (f == null) return 0;
                    return (byte)((IsCustomModel(f) ? 1 : 0) | (AreFootstepsOn(f) ? 2 : 0));
                },
                Depth = 0,
            };
            hostSyringeDef = new ActorDef
            {
                Id = ActorSyringeId,
                Local = true,
                DrivenOnHost = () => hostSyringeDef != null && hostSyringeDef.Root != null,
                Depth = 1,
            };
            into.Add(hostFigDef);
            into.Add(hostSyringeDef);
            RefreshHostActors();
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostFigDef == null || hostSyringeDef == null) return;

            Component fig = BehaviourInstance();
            if (fig != boundHostFig)
            {
                boundHostFig = fig;
                if (fig != null)
                {
                    Animator anim = behAcRef != null ? behAcRef(fig) : fig.GetComponent<Animator>();
                    hostFigDef.Root = fig.transform;
                    hostFigDef.Animator = anim;
                    hostFigDef.Renderers = fig.GetComponentsInChildren<Renderer>(true);
                    hostFigDef.Lights = fig.GetComponentsInChildren<Light>(true);
                    hostFigDef.Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, anim);
                    hostWasCustom = IsCustomModel(fig);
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
            else if (boundHostFig != null)
            {
                bool custom = IsCustomModel(boundHostFig);
                if (custom != hostWasCustom)
                {
                    hostWasCustom = custom;
                    hostFigDef.Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, hostFigDef.Animator);
                }
            }

            GameObject syr = boundHostFig != null && behSyringeRef != null ? behSyringeRef(boundHostFig) : null;
            if (syr != boundHostSyringe)
            {
                boundHostSyringe = syr;
                if (syr != null)
                {
                    Animator sac = behSyringeAcRef != null ? behSyringeAcRef(boundHostFig) : syr.GetComponent<Animator>();
                    hostSyringeDef.Root = syr.transform;
                    hostSyringeDef.Animator = sac;
                    hostSyringeDef.Params = ActorRegistry.ReadAnimatorParams(ActorSyringeId, sac);
                }
                else
                {
                    ClearDef(hostSyringeDef);
                }
            }
            else if (boundHostSyringe == null && !object.ReferenceEquals(hostSyringeDef.Root, null))
            {
                boundHostSyringe = null;
                ClearDef(hostSyringeDef);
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
            Animator anim = behAcRef != null ? behAcRef(fig) : fig.GetComponent<Animator>();
            if (anim != null) anim.applyRootMotion = false;

            guestFigDef = new ActorDef
            {
                Id = ActorFigureId,
                Root = fig.transform,
                Animator = anim,
                Renderers = fig.GetComponentsInChildren<Renderer>(true),
                Lights = fig.GetComponentsInChildren<Light>(true),
                Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, anim),
                RootMotionOff = true,
                WriteFlags = f => ApplyGuestFlags(fig, f),
                Depth = 0,
            };
            into.Add(guestFigDef);

            GameObject syr = behSyringeRef != null ? behSyringeRef(fig) : null;
            if (syr != null)
            {
                Animator sac = behSyringeAcRef != null ? behSyringeAcRef(fig) : syr.GetComponent<Animator>();
                if (sac != null) sac.applyRootMotion = false;
                into.Add(new ActorDef
                {
                    Id = ActorSyringeId,
                    Local = true,
                    Root = syr.transform,
                    Animator = sac,
                    Params = ActorRegistry.ReadAnimatorParams(ActorSyringeId, sac),
                    RootMotionOff = true,
                    Depth = 1,
                });
            }
        }

        void ApplyGuestFlags(Component fig, byte flags)
        {
            if (fig == null) return;
            bool wantCustom = (flags & 1) != 0;
            if (IsCustomModel(fig) != wantCustom)
            {
                MethodInfo sw = wantCustom ? behCustomMethod : behNormalMethod;
                if (sw != null) sw.Invoke(fig, null);
                if (guestFigDef != null)
                    guestFigDef.Params = ActorRegistry.ReadAnimatorParams(ActorFigureId, guestFigDef.Animator);
            }
            bool wantFootsteps = (flags & 2) != 0;
            if (guestFootstepsOn != wantFootsteps)
            {
                guestFootstepsOn = wantFootsteps;
                if (behFootstepsMethod != null) behFootstepsMethod.Invoke(fig, new object[] { wantFootsteps });
            }
        }

        public void TickGuest(bool hostPaused) { }

        public void StopAudio()
        {
            Component fig = BehaviourInstance();
            if (fig == null)
            {
                guestFootstepsOn = false;
                return;
            }
            if (guestFootstepsOn)
            {
                guestFootstepsOn = false;
                if (behFootstepsMethod != null)
                {
                    try { behFootstepsMethod.Invoke(fig, new object[] { false }); }
                    catch (Exception) { }
                }
            }
            StopWindowKnock(fig);
        }

        void StopWindowKnock(Component fig)
        {
            AudioHubObject hub = fig != null && behVoiceHubRef != null ? behVoiceHubRef(fig) : null;
            object mgr = ManagerInstance();
            AudioFileDefinition knock = mgr != null && mgrWindowKnockRef != null ? mgrWindowKnockRef(mgr) : null;
            if (hub != null && knock != null && knock.AudioClip != null) hub.KillSound(knock.AudioClip);
        }

        public string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            EnsureBound();
            Component fig = BehaviourInstance();
            object mgr = ManagerInstance();
            AudioHubObject hub = fig != null && behVoiceHubRef != null ? behVoiceHubRef(fig) : null;

            if (phase == ThreatPhase.End)
            {
                StopAudio();
                return "tanner quiet";
            }
            if (phase == ThreatPhase.Kill)
            {
                StopAudio();
                if (!consoleView || GameManager.AudioSlinger == null || mgr == null || mgrNeedleSfxRef == null) return null;
                AudioFileDefinition needle = mgrNeedleSfxRef(mgr);
                if (needle == null) return null;
                GameManager.AudioSlinger.PlaySound(needle);
                return "tanner needle";
            }
            if (phase != ThreatPhase.Step) return null;

            switch (step)
            {
                case ThreatStep.TannerWindowKnock:
                {
                    AudioFileDefinition knock = mgr != null && mgrWindowKnockRef != null ? mgrWindowKnockRef(mgr) : null;
                    if (hub == null || knock == null) return null;
                    hub.PlaySound(knock);
                    return "tanner window knock";
                }
                case ThreatStep.TannerWindowPeek:
                case ThreatStep.TannerWindowLeave:
                    StopWindowKnock(fig);
                    return "tanner window knock off";
                case ThreatStep.TannerHallApproach:
                {
                    AudioFileDefinition laugh = fig != null && behLaughRef != null ? behLaughRef(fig) : null;
                    if (hub == null || laugh == null) return null;
                    hub.PlaySound(laugh);
                    return "tanner laugh";
                }
                case ThreatStep.TannerDeskJump:
                {
                    AudioFileDefinition having = fig != null && behHavingFunRef != null ? behHavingFunRef(fig) : null;
                    if (hub != null && having != null) hub.PlaySoundCustomDelay(having, 0.22f);
                    if (consoleView && GameManager.AudioSlinger != null && mgr != null && mgrJumpSfxRef != null)
                    {
                        AudioFileDefinition jump = mgrJumpSfxRef(mgr);
                        if (jump != null) GameManager.AudioSlinger.PlaySound(jump);
                    }
                    return "tanner desk jump";
                }
                case ThreatStep.TannerDoorJump:
                {
                    if (!consoleView || GameManager.AudioSlinger == null || mgr == null || mgrJumpSfxRef == null) return null;
                    AudioFileDefinition jump = mgrJumpSfxRef(mgr);
                    if (jump == null) return null;
                    GameManager.AudioSlinger.PlaySound(jump);
                    return "tanner door jump";
                }
                default:
                    return null;
            }
        }

        public string Backing()
        {
            EnsureBound();
            object mgr = ManagerInstance();
            if (mgr != null && mgrActiveRef != null && mgrActiveRef(mgr)) return "TannerManager active";
            Component fig = BehaviourInstance();
            if (fig != null && fig.transform.position.y > 0f) return "TannerBehaviour at " + fig.transform.position;
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            object mgr = ManagerInstance();
            if (mgr == null) return EnemyStartResult.No("Tanner is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if (IsVengeanceKilled()) return EnemyStartResult.No("removed by Vengeance");
            if ((mgrActiveRef != null && mgrActiveRef(mgr)) || GameCompat.HasEnemy(tannerEnemyEnum))
                return EnemyStartResult.No("already active");
            bool fireActive = mgrFireActiveRef != null && mgrFireActiveRef(mgr);
            if (!fireActive)
            {
                if (mgrCallerMethod == null) return EnemyStartResult.No("release hook missing");
                mgrCallerMethod.Invoke(mgr, null);
                if (hurryOnly) return EnemyStartResult.Yes();
            }
            if (mgrFireWindowRef == null || mgrFireStampRef == null || mgrFireActiveRef == null)
                return EnemyStartResult.No("timer hook missing");
            mgrFireWindowRef(mgr) = 1f;
            mgrFireStampRef(mgr) = Time.time;
            mgrFireActiveRef(mgr) = true;
            return EnemyStartResult.Yes();
        }
    }
}
