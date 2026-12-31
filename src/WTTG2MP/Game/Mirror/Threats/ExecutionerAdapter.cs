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
    /// WTTG2+ Executioner adapter (plus-plan P2, step 1):
    /// - Reads EXEManager lifecycle (Absent on Casual, Removed via TarotVengeance, Visiting, Released with timer, or Waiting for VoIP).
    /// - Mirrors the dynamically instantiated WalkingEXE hallway walker ("PlusExeWalk"), the EXEManager kill figure
    ///   ("PlusExeKill"), and EXEAHOManager's moving hallway AudioHubObject ("PlusExeSound") through ActorRegistry.
    /// - Replays spatial hallway sounds (stairwell door, moving whistling) in Operator, Director and Guard modes, and the
    ///   jump/punch sounds on the console view.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class ExecutionerAdapter : IPlusEnemyAdapter
    {
        public const string ActorWalkId = "PlusExeWalk";
        public const string ActorKillId = "PlusExeKill";
        public const string ActorSoundId = "PlusExeSound";

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];
        static readonly Vector3 ParkedPos = new Vector3(0f, -100f, 0f);

        static bool bound;
        static Type exeType, walkType, ahoType, vengeanceType, objLookupType, soundLookupType;
        static FieldInfo exeInsField, walkWideField, ahoInsField, ahoStairwayField, exePrefabField;
        static FieldInfo sndHallDoor, sndWhistle, sndJump, sndPunch;
        static AccessTools.FieldRef<object, float> exeFireStampRef, exeFireWindowRef;
        static AccessTools.FieldRef<object, bool> exeFireActiveRef, exeIsActiveRef, exeJumpTriggeredRef, exePunchRef;
        static AccessTools.FieldRef<object, Animator> exeAnimatorRef;
        static AccessTools.FieldRef<object, GameObject> ahoObjRef;
        static MethodInfo exeReleaseMethod, exeTimerChangeMethod, vengeanceKilledMethod;
        static ENEMY_STATE exeEnemyEnum = (ENEMY_STATE)EnemySet.Executioner;
        /// <summary>The argument of TarotVengeance.Killed, built once (m3: read every host frame).</summary>
        static readonly object[] vengeanceArgs = { exeEnemyEnum };

        // Host dynamic actor slots and cached bindings
        ActorDef hostWalkDef, hostKillDef, hostSoundDef;
        Component boundWalkComp;
        float nextWalkSearch;
        Animator boundKillAnim;
        GameObject boundAhoGo;

        // Guest passive mirror puppets and moving 3D audio hub
        GameObject guestWalkGo, guestKillGo, guestSoundGo;
        AudioHubObject guestSoundHub;
        bool guestWalkWide;
        // Guest: last applied sound-active bit (flag bit 0) of the hallway hub; audio stops only when it falls (M3).
        bool guestSoundOn;
        bool warnedNoPrefab;

        public ThreatKind Kind { get { return ThreatKind.Executioner; } }
        public byte EnemyStateValue { get { return EnemySet.Executioner; } }
        public string Name { get { return "Executioner"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            exeType = GameCompat.TypeOf("EXEManager");
            walkType = GameCompat.TypeOf("WalkingEXE");
            ahoType = GameCompat.TypeOf("EXEAHOManager");
            vengeanceType = GameCompat.TypeOf("TarotVengeance");
            objLookupType = GameCompat.TypeOf("CustomObjectLookUp");
            soundLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            if (exeType != null)
            {
                exeInsField = AccessTools.Field(exeType, "Ins");
                exeFireStampRef = Ref<float>(exeType, "fireTimeStamp");
                exeFireWindowRef = Ref<float>(exeType, "fireWindow");
                exeFireActiveRef = Ref<bool>(exeType, "fireWindowActive");
                exeIsActiveRef = Ref<bool>(exeType, "IsActive");
                exeJumpTriggeredRef = Ref<bool>(exeType, "jumpTriggered");
                exePunchRef = Ref<bool>(exeType, "PUNCH");
                exeAnimatorRef = Ref<Animator>(exeType, "myAnimator");
                exeReleaseMethod = AccessTools.Method(exeType, "ReleaseExecutor");
                exeTimerChangeMethod = AccessTools.Method(exeType, "DevEnemyTimerChange", new[] { typeof(float) });
            }
            if (walkType != null) walkWideField = AccessTools.Field(walkType, "WIDE");
            if (ahoType != null)
            {
                ahoInsField = AccessTools.Field(ahoType, "Ins");
                ahoObjRef = Ref<GameObject>(ahoType, "theAho");
                ahoStairwayField = AccessTools.Field(ahoType, "stairwayVector");
            }
            if (vengeanceType != null) vengeanceKilledMethod = AccessTools.Method(vengeanceType, "Killed", new[] { typeof(ENEMY_STATE) });
            if (objLookupType != null) exePrefabField = AccessTools.Field(objLookupType, "ExecutionerPrefab");
            if (soundLookupType != null)
            {
                sndHallDoor = AccessTools.Field(soundLookupType, "hallDoorOpenClose");
                sndWhistle = AccessTools.Field(soundLookupType, "whistlingReverb");
                sndJump = AccessTools.Field(soundLookupType, "exeJump");
                sndPunch = AccessTools.Field(soundLookupType, "exePunch1");
            }
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        // Helpers used by ExecutionerPatches
        internal static bool IsManagerActive(object mgr)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            return uo != null && exeIsActiveRef != null && exeIsActiveRef(mgr);
        }

        internal static bool IsJumpTriggered(object mgr)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            return uo != null && exeJumpTriggeredRef != null && exeJumpTriggeredRef(mgr);
        }

        internal static bool IsPunchArmed(object mgr)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            return uo != null && exePunchRef != null && exePunchRef(mgr);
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
            if (exeInsField == null) return null;
            var obj = exeInsField.GetValue(null) as UnityEngine.Object;
            return obj != null ? (object)obj : null;
        }

        static GameObject HostAhoObject()
        {
            EnsureBound();
            if (ahoInsField == null || ahoObjRef == null) return null;
            var ins = ahoInsField.GetValue(null) as UnityEngine.Object;
            if (ins == null) return null;
            GameObject go = ahoObjRef(ins);
            return go != null ? go : null;
        }

        static bool IsWideWalk()
        {
            EnsureBound();
            return walkWideField != null && (bool)walkWideField.GetValue(null);
        }

        static Vector3 StairwaySpot()
        {
            EnsureBound();
            if (ahoStairwayField != null)
            {
                object v = ahoStairwayField.GetValue(null);
                if (v is Vector3) return (Vector3)v;
            }
            return ParkedPos;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostWalkDef = null;
            hostKillDef = null;
            hostSoundDef = null;
            boundWalkComp = null;
            boundKillAnim = null;
            boundAhoGo = null;
            DestroyGo(ref guestWalkGo);
            DestroyGo(ref guestKillGo);
            DestroyGo(ref guestSoundGo);
            guestSoundHub = null;
            guestWalkWide = false;
            guestSoundOn = false;
            warnedNoPrefab = false;
        }

        static void DestroyGo(ref GameObject go)
        {
            if (go != null)
            {
                try { UnityEngine.Object.Destroy(go); }
                catch (Exception) { }
            }
            go = null;
        }

        public EnemyLifecycleEntry ReadState(ThreatTracker tracker)
        {
            EnsureBound();
            var entry = new EnemyLifecycleEntry
            {
                EnemyState = EnemySet.Executioner,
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
            bool visiting = (exeIsActiveRef != null && exeIsActiveRef(mgr)) || GameCompat.HasEnemy(exeEnemyEnum);
            if (visiting)
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.Executioner) : ThreatStep.None;
                return entry;
            }
            if (exeFireActiveRef != null && exeFireActiveRef(mgr))
            {
                entry.Phase = EnemyPhase.Released;
                if (exeFireWindowRef != null && exeFireStampRef != null)
                {
                    float left = exeFireWindowRef(mgr) - (Time.time - exeFireStampRef(mgr));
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
            boundWalkComp = null;
            boundKillAnim = null;
            boundAhoGo = null;

            hostWalkDef = new ActorDef
            {
                Id = ActorWalkId,
                DrivenOnHost = () => hostWalkDef != null && hostWalkDef.Root != null,
                ReadFlags = () => (byte)(IsWideWalk() ? 1 : 0),
                Depth = 0,
            };
            hostKillDef = new ActorDef
            {
                Id = ActorKillId,
                DrivenOnHost = () => hostKillDef != null && hostKillDef.Root != null,
                Depth = 0,
            };
            hostSoundDef = new ActorDef
            {
                Id = ActorSoundId,
                DrivenOnHost = () => hostSoundDef != null && hostSoundDef.Root != null,
                ReadFlags = () => (byte)(hostSoundDef != null && hostSoundDef.Root != null ? 1 : 0),
                Depth = 0,
            };
            into.Add(hostWalkDef);
            into.Add(hostKillDef);
            into.Add(hostSoundDef);
            RefreshHostActors();
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostWalkDef == null || hostKillDef == null || hostSoundDef == null) return;

            object mgr = ManagerInstance();
            bool active = (mgr != null && exeIsActiveRef != null && exeIsActiveRef(mgr)) || GameCompat.HasEnemy(exeEnemyEnum);

            // 1. Hallway walker (WalkingEXE): only look up in the scene while Executioner is active and not already bound.
            if (boundWalkComp == null && walkType != null && PlusEnemyRegistry.SearchDue(ref nextWalkSearch, active))
                boundWalkComp = UnityEngine.Object.FindObjectOfType(walkType) as Component;
            if (boundWalkComp != null)
            {
                if (hostWalkDef.Root != boundWalkComp.transform)
                    BindDynamicFigure(hostWalkDef, boundWalkComp.gameObject, boundWalkComp.GetComponent<Animator>());
            }
            else if (!object.ReferenceEquals(hostWalkDef.Root, null))
            {
                boundWalkComp = null;
                ClearDynamicFigure(hostWalkDef);
            }

            // 2. Kill sequence figure (EXEManager.myAnimator): O(1) field read.
            Animator killAnim = mgr != null && exeAnimatorRef != null ? exeAnimatorRef(mgr) : null;
            if (killAnim != boundKillAnim)
            {
                boundKillAnim = killAnim;
                if (killAnim != null) BindDynamicFigure(hostKillDef, killAnim.gameObject, killAnim);
                else ClearDynamicFigure(hostKillDef);
            }
            else if (boundKillAnim == null && !object.ReferenceEquals(hostKillDef.Root, null))
            {
                boundKillAnim = null;
                ClearDynamicFigure(hostKillDef);
            }

            // 3. Moving hallway audio hub (EXEAHOManager.theAho): O(1) field read.
            GameObject aho = HostAhoObject();
            if (aho != boundAhoGo)
            {
                boundAhoGo = aho;
                hostSoundDef.Root = aho != null ? aho.transform : null;
            }
            else if (boundAhoGo == null && !object.ReferenceEquals(hostSoundDef.Root, null))
            {
                boundAhoGo = null;
                hostSoundDef.Root = null;
            }
        }

        static void BindDynamicFigure(ActorDef def, GameObject go, Animator anim)
        {
            def.Root = go.transform;
            def.Animator = anim;
            def.Renderers = go.GetComponentsInChildren<Renderer>(true);
            def.Lights = go.GetComponentsInChildren<Light>(true);
            def.Params = ActorRegistry.ReadAnimatorParams(def.Id, anim);
        }

        static void ClearDynamicFigure(ActorDef def)
        {
            def.Root = null;
            def.Animator = null;
            def.Renderers = EmptyRenderers;
            def.Lights = EmptyLights;
            def.Params = EmptyParams;
        }

        public void RegisterGuestActors(List<ActorDef> into)
        {
            EnsureBound();
            GameObject prefab = exePrefabField != null ? exePrefabField.GetValue(null) as GameObject : null;
            if (prefab != null)
            {
                if (guestWalkGo == null) guestWalkGo = SpawnInertPuppet(prefab, "WTTG2MP_" + ActorWalkId);
                if (guestKillGo == null) guestKillGo = SpawnInertPuppet(prefab, "WTTG2MP_" + ActorKillId);

                ActorDef walkDef = BuildGuestPuppetDef(ActorWalkId, guestWalkGo);
                walkDef.WriteFlags = f => ApplyWideScale((f & 1) != 0);
                into.Add(walkDef);

                into.Add(BuildGuestPuppetDef(ActorKillId, guestKillGo));
            }
            else if (!warnedNoPrefab)
            {
                warnedNoPrefab = true;
                MpLog.Warn("Executioner mirror: CustomObjectLookUp.ExecutionerPrefab is not loaded; figures will not show");
            }

            if (guestSoundGo == null)
            {
                guestSoundGo = new GameObject("WTTG2MP_" + ActorSoundId);
                guestSoundGo.transform.position = StairwaySpot();
                guestSoundGo.transform.localScale = new Vector3(0.5f, 0.5f, 0.5f);
                guestSoundHub = guestSoundGo.AddComponent<AudioHubObject>();
            }
            into.Add(new ActorDef
            {
                Id = ActorSoundId,
                Root = guestSoundGo.transform,
                WriteFlags = f =>
                {
                    // A cue can arrive before the ActorsMsg that raises the bit: stop only when it falls, not every
                    // frame while it is clear.
                    bool on = (f & 1) != 0;
                    if (guestSoundOn && !on) StopSpatialAudio();
                    guestSoundOn = on;
                },
                Depth = 0,
            });
        }

        static GameObject SpawnInertPuppet(GameObject prefab, string name)
        {
            GameObject go = UnityEngine.Object.Instantiate(prefab, ParkedPos, Quaternion.identity);
            go.name = name;
            go.SetActive(true);
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (Behaviour b in go.GetComponentsInChildren<Behaviour>(true))
                if (!(b is Animator)) b.enabled = false;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (Light l in go.GetComponentsInChildren<Light>(true)) l.enabled = false;
            Animator a = go.GetComponent<Animator>();
            if (a != null) a.applyRootMotion = false;
            return go;
        }

        static ActorDef BuildGuestPuppetDef(string id, GameObject go)
        {
            Animator anim = go.GetComponent<Animator>();
            return new ActorDef
            {
                Id = id,
                Root = go.transform,
                Animator = anim,
                Renderers = go.GetComponentsInChildren<Renderer>(true),
                Lights = go.GetComponentsInChildren<Light>(true),
                Params = ActorRegistry.ReadAnimatorParams(id, anim),
                RootMotionOff = true,
                Depth = 0,
            };
        }

        void ApplyWideScale(bool wide)
        {
            if (guestWalkGo == null || guestWalkWide == wide) return;
            guestWalkWide = wide;
            guestWalkGo.transform.localScale = wide ? new Vector3(3f, 1f, 1f) : Vector3.one;
        }

        public void TickGuest(bool hostPaused) { }

        public void StopAudio()
        {
            StopSpatialAudio();
        }

        void StopSpatialAudio()
        {
            if (guestSoundHub == null) return;
            AudioFileDefinition whistle = Sound(sndWhistle);
            if (whistle != null && whistle.AudioClip != null) guestSoundHub.KillSound(whistle.AudioClip);
            AudioFileDefinition door = Sound(sndHallDoor);
            if (door != null && door.AudioClip != null) guestSoundHub.KillSound(door.AudioClip);
        }

        public string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            EnsureBound();
            if (phase == ThreatPhase.End)
            {
                StopSpatialAudio();
                return "executioner quiet";
            }
            if (phase == ThreatPhase.Kill)
            {
                StopSpatialAudio();
                if (!consoleView || GameManager.AudioSlinger == null) return null;
                AudioFileDefinition punch = Sound(sndPunch);
                if (punch == null) return null;
                GameManager.AudioSlinger.PlaySound(punch);
                return "executioner punch";
            }
            if (phase != ThreatPhase.Step) return null;

            switch (step)
            {
                case ThreatStep.ExecutionerHallEnter:
                {
                    if (guestSoundGo == null || guestSoundHub == null) return null;
                    AudioFileDefinition door = Sound(sndHallDoor);
                    if (door == null) return null;
                    guestSoundGo.transform.position = StairwaySpot();
                    guestSoundHub.PlaySound(door);
                    return "executioner hall door enter";
                }
                case ThreatStep.ExecutionerWhistle:
                {
                    if (guestSoundHub == null) return null;
                    AudioFileDefinition whistle = Sound(sndWhistle);
                    if (whistle == null) return null;
                    guestSoundHub.PlaySound(whistle);
                    return "executioner whistling";
                }
                case ThreatStep.ExecutionerHallLeave:
                {
                    if (guestSoundGo == null || guestSoundHub == null) return null;
                    StopSpatialAudio();
                    AudioFileDefinition door = Sound(sndHallDoor);
                    if (door == null) return null;
                    guestSoundGo.transform.position = StairwaySpot();
                    guestSoundHub.PlaySound(door);
                    return "executioner hall door leave";
                }
                case ThreatStep.ExecutionerAlerted:
                    StopSpatialAudio();
                    return "executioner whistle cut";
                case ThreatStep.ExecutionerDoorKick:
                case ThreatStep.ExecutionerDeskJump:
                {
                    StopSpatialAudio();
                    if (!consoleView || GameManager.AudioSlinger == null) return null;
                    AudioFileDefinition jump = Sound(sndJump);
                    if (jump == null) return null;
                    GameManager.AudioSlinger.PlaySound(jump);
                    return "executioner jump";
                }
                default:
                    return null;
            }
        }

        public string Backing()
        {
            EnsureBound();
            if (boundKillAnim != null) return "Executioner kill figure at " + boundKillAnim.transform.position;
            if (boundWalkComp != null) return "WalkingEXE at " + boundWalkComp.transform.position;
            GameObject aho = HostAhoObject();
            if (aho != null) return "EXEAHOManager at " + aho.transform.position;
            object mgr = ManagerInstance();
            if (mgr != null && exeIsActiveRef != null && exeIsActiveRef(mgr)) return "EXEManager active";
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            object mgr = ManagerInstance();
            if (mgr == null) return EnemyStartResult.No("Executioner is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if (IsVengeanceKilled()) return EnemyStartResult.No("removed by Vengeance");
            if ((exeIsActiveRef != null && exeIsActiveRef(mgr)) || GameCompat.HasEnemy(exeEnemyEnum))
                return EnemyStartResult.No("already patrolling");
            if (StateManager.PlayerState != PLAYER_STATE.COMPUTER && !hurryOnly)
                return EnemyStartResult.No("hacker is not at the PC");
            bool fireActive = exeFireActiveRef != null && exeFireActiveRef(mgr);
            if (!fireActive)
            {
                if (exeReleaseMethod == null) return EnemyStartResult.No("release hook missing");
                exeReleaseMethod.Invoke(mgr, null);
                if (hurryOnly) return EnemyStartResult.Yes();
            }
            if (exeTimerChangeMethod == null) return EnemyStartResult.No("timer hook missing");
            exeTimerChangeMethod.Invoke(mgr, new object[] { 1f });
            return EnemyStartResult.Yes();
        }
    }
}
