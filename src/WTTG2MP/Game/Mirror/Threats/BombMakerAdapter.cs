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
    /// WTTG2+ Bomb Maker adapter (plus-plan P2, step 4):
    /// - Reads BombMakerManager lifecycle (Absent on Casual, Removed via TarotVengeance, Visiting during presence or ambush,
    ///   Released with sulphur countdown timer, or Waiting until his site is visited).
    /// - Mirrors all four dynamically instantiated prefabs (desk presence, PC kill, apartment door kill, hallway door kill)
    ///   through ActorRegistry with child bone SubPoses and suit colour from BombMakerRecolorer.chosenMat.
    /// - Replays spatial cues (apartment laugh, distant explosions on hubs 1/2, desk monologue, PC kill line) and console-view
    ///   jump-hit / gunshot audio.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal sealed class BombMakerAdapter : IPlusEnemyAdapter
    {
        public const string ActorPresenceId = "PlusBmPresence";
        public const string ActorPcKillId = "PlusBmPcKill";
        public const string ActorAptKillId = "PlusBmAptKill";
        public const string ActorHallKillId = "PlusBmHallKill";

        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly Transform[] EmptySubs = new Transform[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];
        static readonly Vector3 ParkedPos = new Vector3(0f, -100f, 0f);

        static bool bound;
        static Type mgrType, presenceJumpType, pcKillType, aptJumpType, hallJumpType, recolorType, vengeanceType, objLookupType, soundLookupType;
        static PropertyInfo mgrProp;
        static Func<object, bool> mgrIsActiveGet;
        static AccessTools.FieldRef<object, int> mgrSulphurTakenRef;
        static AccessTools.FieldRef<object, bool> mgrSulphurActiveRef;
        static AccessTools.FieldRef<object, float> mgrSulphurStampRef, mgrSulphurWindowRef;
        static AccessTools.FieldRef<object, AudioHubObject> mgrPkgHubRef, mgrExpHub1Ref, mgrExpHub2Ref;
        static MethodInfo mgrReleaseMethod, mgrTimerChangeMethod;

        static AccessTools.FieldRef<object, GameObject> presArmRef;
        static AccessTools.FieldRef<object, AudioHubObject> presHubRef;
        static AccessTools.FieldRef<object, GameObject> pcNeckRef, pcShoulderRef;
        static AccessTools.FieldRef<object, AudioHubObject> pcHubRef;
        static AccessTools.FieldRef<object, GameObject> aptShoulderRef, hallElbowRef;

        static FieldInfo chosenMatField;
        static FieldInfo prefPresenceField, prefPcKillField, prefAptKillField, prefHallKillField;
        static FieldInfo sndLaugh, sndTalk, sndExplosion, sndUseless;
        static MethodInfo gunFlashMethod, vengeanceKilledMethod;
        static ENEMY_STATE bmEnemyEnum = (ENEMY_STATE)EnemySet.BombMaker;
        /// <summary>The argument of TarotVengeance.Killed, built once (m3: read every host frame).</summary>
        static readonly object[] vengeanceArgs = { bmEnemyEnum };

        // Host dynamic actor slots & cached component bindings
        ActorDef hostPresDef, hostPcDef, hostAptDef, hostHallDef;
        Component boundPres, boundPc, boundApt, boundHall;
        float nextSlotSearch;

        // Guest passive puppets and audio hubs
        GameObject guestPresGo, guestPcGo, guestAptGo, guestHallGo;
        AudioHubObject guestPresHub, guestPcHub;
        bool warnedMissingPrefabs;

        public ThreatKind Kind { get { return ThreatKind.BombMaker; } }
        public byte EnemyStateValue { get { return EnemySet.BombMaker; } }
        public string Name { get { return "Bomb Maker"; } }

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;
            mgrType = GameCompat.TypeOf("BombMakerManager");
            presenceJumpType = GameCompat.TypeOf("BombMakerPresenceGunJump");
            pcKillType = GameCompat.TypeOf("BombMakerYoureUseless");
            aptJumpType = GameCompat.TypeOf("BombMakerApartmentJump");
            hallJumpType = GameCompat.TypeOf("BombMakerBehindJump");
            recolorType = GameCompat.TypeOf("BombMakerRecolorer");
            vengeanceType = GameCompat.TypeOf("TarotVengeance");
            objLookupType = GameCompat.TypeOf("CustomObjectLookUp");
            soundLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            mgrProp = AccessTools.Property(typeof(EnemyManager), "BombMakerManager");
            if (mgrType != null)
            {
                MethodInfo activeGetter = AccessTools.PropertyGetter(mgrType, "IsBombMakerActive");
                if (activeGetter != null) mgrIsActiveGet = o => (bool)activeGetter.Invoke(o, null);
                mgrSulphurTakenRef = Ref<int>(mgrType, "SulphurTaken");
                mgrSulphurActiveRef = Ref<bool>(mgrType, "sulphurActive");
                mgrSulphurStampRef = Ref<float>(mgrType, "sulphurTimeStamp");
                mgrSulphurWindowRef = Ref<float>(mgrType, "sulphurWindow");
                mgrPkgHubRef = Ref<AudioHubObject>(mgrType, "packageHub");
                mgrExpHub1Ref = Ref<AudioHubObject>(mgrType, "explosionHub1");
                mgrExpHub2Ref = Ref<AudioHubObject>(mgrType, "explosionHub2");
                mgrReleaseMethod = AccessTools.Method(mgrType, "ReleaseTheBombMaker");
                mgrTimerChangeMethod = AccessTools.Method(mgrType, "DevEnemyTimerChange", new[] { typeof(float) });
            }
            if (presenceJumpType != null)
            {
                presArmRef = Ref<GameObject>(presenceJumpType, "ArmBM");
                presHubRef = Ref<AudioHubObject>(presenceJumpType, "hub");
            }
            if (pcKillType != null)
            {
                pcNeckRef = Ref<GameObject>(pcKillType, "BMNeck");
                pcShoulderRef = Ref<GameObject>(pcKillType, "BMShoulder");
                pcHubRef = Ref<AudioHubObject>(pcKillType, "MouthTalkHub");
            }
            if (aptJumpType != null) aptShoulderRef = Ref<GameObject>(aptJumpType, "shoulderBM");
            if (hallJumpType != null) hallElbowRef = Ref<GameObject>(hallJumpType, "elbowBM");
            if (recolorType != null) chosenMatField = AccessTools.Field(recolorType, "chosenMat");
            if (vengeanceType != null) vengeanceKilledMethod = AccessTools.Method(vengeanceType, "Killed", new[] { typeof(ENEMY_STATE) });
            if (objLookupType != null)
            {
                prefPresenceField = AccessTools.Field(objLookupType, "BombMakerPresence");
                prefPcKillField = AccessTools.Field(objLookupType, "BombMakerPCKill");
                prefAptKillField = AccessTools.Field(objLookupType, "BombMakerApartmentJump");
                prefHallKillField = AccessTools.Field(objLookupType, "BombMakerHallwayJump");
            }
            if (soundLookupType != null)
            {
                sndLaugh = AccessTools.Field(soundLookupType, "bombmaker");
                sndTalk = AccessTools.Field(soundLookupType, "bombmakertalk");
                sndExplosion = AccessTools.Field(soundLookupType, "explosion");
                sndUseless = AccessTools.Field(soundLookupType, "youreuseless");
            }
            gunFlashMethod = AccessTools.Method(typeof(HitmanBehaviour), "GunFlashBombMaker");
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        internal static int SulphurTaken(object mgr)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            return uo != null && mgrSulphurTakenRef != null ? mgrSulphurTakenRef(mgr) : 0;
        }

        /// <summary>The manager's sulphur retry timestamp and window; false when they cannot be read.</summary>
        internal static bool SulphurRetry(object mgr, out float stamp, out float window)
        {
            EnsureBound();
            var uo = mgr as UnityEngine.Object;
            bool ok = uo != null && mgrSulphurStampRef != null && mgrSulphurWindowRef != null;
            stamp = ok ? mgrSulphurStampRef(mgr) : 0f;
            window = ok ? mgrSulphurWindowRef(mgr) : 0f;
            return ok;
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
            if (mgrProp == null) return null;
            var obj = mgrProp.GetValue(null, null) as UnityEngine.Object;
            return obj != null ? (object)obj : null;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        static Transform[] SubsOf(params GameObject[] objs)
        {
            var list = new List<Transform>(objs.Length);
            for (int i = 0; i < objs.Length; i++)
                if (objs[i] != null) list.Add(objs[i].transform);
            return list.ToArray();
        }

        // ------------------------------------------------------------------ IPlusEnemyAdapter

        public void OnWorldReset()
        {
            hostPresDef = hostPcDef = hostAptDef = hostHallDef = null;
            boundPres = boundPc = boundApt = boundHall = null;
            StopAudio();
            DestroyGo(ref guestPresGo);
            DestroyGo(ref guestPcGo);
            DestroyGo(ref guestAptGo);
            DestroyGo(ref guestHallGo);
            guestPresHub = null;
            guestPcHub = null;
            warnedMissingPrefabs = false;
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
                EnemyState = EnemySet.BombMaker,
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
            if (GameCompat.HasEnemy(bmEnemyEnum))
            {
                entry.Phase = EnemyPhase.Visiting;
                entry.Step = tracker != null ? tracker.StepOf(ThreatKind.BombMaker) : ThreatStep.None;
                return entry;
            }
            bool released = mgrIsActiveGet != null && mgrIsActiveGet(mgr);
            if (released)
            {
                entry.Phase = EnemyPhase.Released;
                if (mgrSulphurActiveRef != null && mgrSulphurActiveRef(mgr) && mgrSulphurWindowRef != null && mgrSulphurStampRef != null)
                {
                    float left = mgrSulphurWindowRef(mgr) - (Time.time - mgrSulphurStampRef(mgr));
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
            boundPres = boundPc = boundApt = boundHall = null;
            hostPresDef = MakeHostSlot(ActorPresenceId);
            hostPcDef = MakeHostSlot(ActorPcKillId);
            hostAptDef = MakeHostSlot(ActorAptKillId);
            hostHallDef = MakeHostSlot(ActorHallKillId);
            into.Add(hostPresDef);
            into.Add(hostPcDef);
            into.Add(hostAptDef);
            into.Add(hostHallDef);
            RefreshHostActors();
        }

        static ActorDef MakeHostSlot(string id)
        {
            var d = new ActorDef { Id = id, Depth = 0 };
            d.DrivenOnHost = () => d.Root != null;
            return d;
        }

        public void RefreshHostActors()
        {
            EnsureBound();
            if (hostPresDef == null) return;
            bool visiting = GameCompat.HasEnemy(bmEnemyEnum);
            // one throttled search frame for every unbound slot (up to four FindObjectOfType)
            bool search = PlusEnemyRegistry.SearchDue(ref nextSlotSearch, visiting);

            RefreshDynamicSlot(ref boundPres, hostPresDef, presenceJumpType, search, c =>
                presArmRef != null ? SubsOf(presArmRef(c)) : EmptySubs);
            RefreshDynamicSlot(ref boundPc, hostPcDef, pcKillType, search, c =>
                pcNeckRef != null && pcShoulderRef != null ? SubsOf(pcNeckRef(c), pcShoulderRef(c)) : EmptySubs);
            RefreshDynamicSlot(ref boundApt, hostAptDef, aptJumpType, search, c =>
                aptShoulderRef != null ? SubsOf(aptShoulderRef(c)) : EmptySubs);
            RefreshDynamicSlot(ref boundHall, hostHallDef, hallJumpType, search, c =>
                hallElbowRef != null ? SubsOf(hallElbowRef(c)) : EmptySubs);
        }

        static void RefreshDynamicSlot(ref Component boundComp, ActorDef def, Type compType, bool searchWhenMissing, Func<Component, Transform[]> readSubs)
        {
            if (boundComp == null && searchWhenMissing && compType != null)
                boundComp = UnityEngine.Object.FindObjectOfType(compType) as Component;
            if (boundComp != null)
            {
                if (def.Root != boundComp.transform)
                {
                    GameObject go = boundComp.gameObject;
                    Animator anim = go.GetComponent<Animator>();
                    def.Root = go.transform;
                    def.Animator = anim;
                    def.Renderers = go.GetComponentsInChildren<Renderer>(true);
                    def.Lights = go.GetComponentsInChildren<Light>(true);
                    def.Subs = readSubs(boundComp);
                    def.Params = ActorRegistry.ReadAnimatorParams(def.Id, anim);
                }
            }
            else if (!object.ReferenceEquals(def.Root, null))
            {
                boundComp = null;
                def.Root = null;
                def.Animator = null;
                def.Renderers = EmptyRenderers;
                def.Lights = EmptyLights;
                def.Subs = EmptySubs;
                def.Params = EmptyParams;
            }
        }

        public void RegisterGuestActors(List<ActorDef> into)
        {
            EnsureBound();
            RegisterGuestPuppet(into, ActorPresenceId, prefPresenceField, ref guestPresGo, presenceJumpType, (go, comp) =>
            {
                guestPresHub = comp != null && presHubRef != null ? presHubRef(comp) : null;
                return comp != null && presArmRef != null ? SubsOf(presArmRef(comp)) : EmptySubs;
            });
            RegisterGuestPuppet(into, ActorPcKillId, prefPcKillField, ref guestPcGo, pcKillType, (go, comp) =>
            {
                guestPcHub = comp != null && pcHubRef != null ? pcHubRef(comp) : null;
                return comp != null && pcNeckRef != null && pcShoulderRef != null ? SubsOf(pcNeckRef(comp), pcShoulderRef(comp)) : EmptySubs;
            });
            RegisterGuestPuppet(into, ActorAptKillId, prefAptKillField, ref guestAptGo, aptJumpType, (go, comp) =>
                comp != null && aptShoulderRef != null ? SubsOf(aptShoulderRef(comp)) : EmptySubs);
            RegisterGuestPuppet(into, ActorHallKillId, prefHallKillField, ref guestHallGo, hallJumpType, (go, comp) =>
                comp != null && hallElbowRef != null ? SubsOf(hallElbowRef(comp)) : EmptySubs);
        }

        void RegisterGuestPuppet(List<ActorDef> into, string id, FieldInfo prefabField, ref GameObject slotGo, Type compType,
            Func<GameObject, Component, Transform[]> readSubs)
        {
            GameObject prefab = prefabField != null ? prefabField.GetValue(null) as GameObject : null;
            if (prefab == null)
            {
                if (!warnedMissingPrefabs)
                {
                    warnedMissingPrefabs = true;
                    MpLog.Warn("Bomb Maker mirror: one or more prefabs are not loaded; figures will not show");
                }
                return;
            }
            if (slotGo == null) slotGo = SpawnInertPuppet(prefab, "WTTG2MP_" + id);
            Component comp = compType != null ? slotGo.GetComponent(compType) : null;
            Transform[] subs = readSubs(slotGo, comp);
            Animator anim = slotGo.GetComponent<Animator>();
            into.Add(new ActorDef
            {
                Id = id,
                Root = slotGo.transform,
                Animator = anim,
                Renderers = slotGo.GetComponentsInChildren<Renderer>(true),
                Lights = slotGo.GetComponentsInChildren<Light>(true),
                Subs = subs,
                Params = ActorRegistry.ReadAnimatorParams(id, anim),
                RootMotionOff = true,
                Depth = 0,
            });
        }

        static GameObject SpawnInertPuppet(GameObject prefab, string name)
        {
            GameObject go = UnityEngine.Object.Instantiate(prefab, ParkedPos, Quaternion.identity);
            go.name = name;
            go.SetActive(true);
            Material suit = chosenMatField != null ? chosenMatField.GetValue(null) as Material : null;
            if (suit != null)
            {
                foreach (SkinnedMeshRenderer smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (smr.gameObject.name == "SuitGEO01") smr.material = suit;
            }
            // WTTG2+ shows the bullet and the mouth with SetActive, the mirror only toggles Renderer.enabled (the host sends
            // enabled && activeInHierarchy): activate every renderer's script-free objects, the loop below hides them (R175)
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                for (Transform t = r.transform; t != null && t != go.transform; t = t.parent)
                    if (!t.gameObject.activeSelf && t.GetComponent<MonoBehaviour>() == null) t.gameObject.SetActive(true);
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (Behaviour b in go.GetComponentsInChildren<Behaviour>(true))
                if (!(b is Animator) && !(b is AudioHubObject)) b.enabled = false;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (Light l in go.GetComponentsInChildren<Light>(true)) l.enabled = false;
            Animator a = go.GetComponent<Animator>();
            if (a != null) a.applyRootMotion = false;
            return go;
        }

        public void TickGuest(bool hostPaused) { }

        public void StopAudio()
        {
            KillClip(guestPresHub, sndTalk);
            KillClip(guestPcHub, sndUseless);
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
                return phase == ThreatPhase.End ? "bomb maker quiet" : null;
            }
            if (phase != ThreatPhase.Step && phase != ThreatPhase.Warning) return null;

            object mgr = ManagerInstance();
            switch (step)
            {
                case ThreatStep.BombMakerLaugh:
                {
                    AudioHubObject hub = mgr != null && mgrPkgHubRef != null ? mgrPkgHubRef(mgr) : null;
                    AudioFileDefinition laugh = Sound(sndLaugh);
                    if (hub == null || laugh == null) return null;
                    hub.PlaySound(laugh);
                    return "bomb maker laugh";
                }
                case ThreatStep.BombMakerExplosion:
                {
                    AudioHubObject hub = detail == "2"
                        ? (mgr != null && mgrExpHub2Ref != null ? mgrExpHub2Ref(mgr) : null)
                        : (mgr != null && mgrExpHub1Ref != null ? mgrExpHub1Ref(mgr) : null);
                    AudioFileDefinition exp = Sound(sndExplosion);
                    if (hub == null || exp == null) return null;
                    hub.PlaySound(exp);
                    return "bomb maker explosion " + (detail == "2" ? "2" : "1");
                }
                case ThreatStep.BombMakerPresenceTalk:
                {
                    AudioFileDefinition talk = Sound(sndTalk);
                    if (guestPresHub != null && talk != null) guestPresHub.PlaySoundCustomDelay(talk, 2f);
                    if (consoleView && GameManager.AudioSlinger != null && LookUp.SoundLookUp != null)
                        GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit1);
                    return "bomb maker presence talk";
                }
                case ThreatStep.BombMakerPcKill:
                {
                    AudioFileDefinition line = Sound(sndUseless);
                    if (guestPcHub != null && line != null) guestPcHub.PlaySoundCustomDelay(line, 0.8f);
                    if (consoleView && GameManager.AudioSlinger != null && LookUp.SoundLookUp != null)
                        GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit1);
                    return "bomb maker pc kill";
                }
                case ThreatStep.BombMakerDoorKill:
                case ThreatStep.BombMakerHallKill:
                {
                    if (!consoleView || GameManager.AudioSlinger == null || LookUp.SoundLookUp == null) return null;
                    GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit1);
                    return "bomb maker door kill";
                }
                case ThreatStep.BombMakerGunshot:
                {
                    if (!consoleView || gunFlashMethod == null || HitmanBehaviour.Ins == null) return null;
                    gunFlashMethod.Invoke(HitmanBehaviour.Ins, null);
                    return "bomb maker gunshot";
                }
                default:
                    return null;
            }
        }

        public string Backing()
        {
            EnsureBound();
            if (boundPres != null) return "BombMakerPresence at " + boundPres.transform.position;
            if (boundPc != null) return "BombMakerPCKill at " + boundPc.transform.position;
            if (boundApt != null) return "BombMakerApartmentJump at " + boundApt.transform.position;
            if (boundHall != null) return "BombMakerHallwayJump at " + boundHall.transform.position;
            // presence and ambush both hold its power lock while staged on the desk or the doors, with no figure yet
            if (GameCompat.PowerLockedBy(bmEnemyEnum)) return "BombMaker power lock (staged)";
            return null;
        }

        public EnemyStartResult TryStart(bool hurryOnly)
        {
            EnsureBound();
            object mgr = ManagerInstance();
            if (mgr == null) return EnemyStartResult.No("Bomb Maker is not in this world");
            if (GameCompat.Difficulty == GameDifficulty.Casual) return EnemyStartResult.No("disabled on Casual");
            if (IsVengeanceKilled()) return EnemyStartResult.No("removed by Vengeance");
            if (GameCompat.HasEnemy(bmEnemyEnum)) return EnemyStartResult.No("already visiting");
            bool released = mgrIsActiveGet != null && mgrIsActiveGet(mgr);
            if (!released)
            {
                if (mgrReleaseMethod == null) return EnemyStartResult.No("release hook missing");
                mgrReleaseMethod.Invoke(mgr, null);
                return EnemyStartResult.Yes();
            }
            if (mgrSulphurActiveRef == null || !mgrSulphurActiveRef(mgr))
                return EnemyStartResult.No("sulphur timer is not running");
            if (mgrTimerChangeMethod == null) return EnemyStartResult.No("timer hook missing");
            mgrTimerChangeMethod.Invoke(mgr, new object[] { 1f });
            return EnemyStartResult.Yes();
        }
    }
}
