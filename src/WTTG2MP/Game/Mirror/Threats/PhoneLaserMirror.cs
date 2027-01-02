using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror.Threats
{
    /// <summary>
    /// WTTG2+ Breather-by-phone and Lucas's laser mirror (plus-plan P2, step 7, R171).
    /// Neither threat has its own <see cref="ENEMY_STATE"/> (the phone uses <see cref="ENEMY_STATE.BREATHER"/> and the laser
    /// uses <see cref="ENEMY_STATE.HITMAN"/>), so this mirrors their scene objects and cues without adding synthetic
    /// <see cref="EnemyLifecycleEntry"/> rows:
    /// - "PlusPhone": mirrors PhoneBehaviour screen state (OFF/RINGING/IN_CALL/LOCKED_SCREEN) via Flags, plus guest-side
    ///   spatial ring/vibrate/answer/hangup cues on PhoneBehaviour.myAHO.
    /// - "PlusBreatherNightNight": mirrors the pre-spawned BreatherNightNightTrigger pose, renderers and active child flag.
    /// - "PlusBreatherFloor8": dynamically binds BreatherFloor8Trigger on the host and mirrors onto an inert Floor8Breather
    ///   puppet on the guest.
    /// - "PlusLucasLaser": mirrors LucasLaserManager.myLaser pose, visibility and kill-extension scale via Flags, with
    ///   colliders and local trigger scripts disabled on the guest.
    /// All WTTG2+ types and members are resolved lazily via reflection and registered in <see cref="HookTargets"/>.
    /// </summary>
    internal static class PhoneLaserMirror
    {
        public const string ActorPhoneId = "PlusPhone";
        public const string ActorNightNightId = "PlusBreatherNightNight";
        public const string ActorFloor8Id = "PlusBreatherFloor8";
        public const string ActorLaserId = "PlusLucasLaser";

        // Matches PHONE_MODE enum values in WTTG2+ (audited in HookTargets).
        internal const byte ModeOff = 0;
        internal const byte ModeRinging = 1;
        internal const byte ModeInCall = 2;
        internal const byte ModeLockedScreen = 3;
        internal const byte ModeBusy = 4;
        internal const byte ModePrepCall = 5;

        static readonly Vector3 ParkedPos = new Vector3(0f, -500f, 0f);
        static readonly Renderer[] EmptyRenderers = new Renderer[0];
        static readonly Light[] EmptyLights = new Light[0];
        static readonly AnimatorControllerParameter[] EmptyParams = new AnimatorControllerParameter[0];

        static bool bound;
        static Type phoneMgrType, phoneBehType, nnType, f8Type, laserMgrType, objLookupType, sndLookupType;
        static FieldInfo phoneMgrInsField, phoneBehInsField, phoneModeField;
        static AccessTools.FieldRef<object, bool> phoneKilledRef, phoneIsActiveRef;
        static AccessTools.FieldRef<object, AudioHubObject> phoneAhoRef;
        static AccessTools.FieldRef<object, GameObject> phoneScreenRef, phoneCallHolderRef, phoneClockHolderRef;
        static AccessTools.FieldRef<object, Renderer> phoneScreenRenderRef, phoneCallRenderRef, phoneClockRenderRef;
        static AccessTools.FieldRef<object, Material> phoneIdleMatRef, phoneCallMatRef, phoneInCallMatRef;
        static AccessTools.FieldRef<object, AudioFileDefinition> phoneVibRef, phoneRingRef, phoneAcceptRef, phoneHangupRef;
        static AccessTools.FieldRef<object, AudioFileDefinition[]> phoneBreathCallsRef;

        static FieldInfo nnMeField, f8MeField, f8PrefabField;
        static AccessTools.FieldRef<object, GameObject> nnJumpObjRef, f8JumpObjRef;
        static AccessTools.FieldRef<object, AudioHubObject> nnAhoRef;

        static FieldInfo laserInsField;
        static AccessTools.FieldRef<object, GameObject> laserObjRef;
        static AccessTools.FieldRef<object, bool> laserActiveRef;

        static FieldInfo sndHearYou, sndNightNight, sndBoom, sndLaugh;

        // Host dynamic bindings
        static ActorDef hostPhoneDef, hostNnDef, hostF8Def, hostLaserDef;
        static Component boundHostPhone, boundHostNn, boundHostF8;
        static GameObject boundHostLaser;
        static float hostBaseLaserZ;

        // Guest mirror state
        static GameObject guestF8Go, guestF8JumpObj;
        static bool warnedNoF8Prefab;
        static int guestLastPhoneMode = -1;
        static Vector3 guestBaseLaserScale;
        /// <summary>Beam length the game's kill extension tweens the laser to (base 50).</summary>
        const float LaserKillZ = 100f;
        // Guest-owned copies of the phone screen, call and clock materials: replaced copies are destroyed, so mode changes
        // do not leak an instance each (renderer.material would clone on every assignment)
        static Material guestScreenMat, guestScreenSrc, guestCallMat, guestCallSrc, guestClockMat, guestClockSrc;
        static Renderer guestScreenRen, guestCallRen, guestClockRen;
        static bool guestPhoneRinging;
        static float guestRingTimer, guestVibTimer, guestRingAge;

        internal static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;

            phoneMgrType = GameCompat.TypeOf("PhoneManager");
            phoneBehType = GameCompat.TypeOf("PhoneBehaviour");
            nnType = GameCompat.TypeOf("BreatherNightNightTrigger");
            f8Type = GameCompat.TypeOf("BreatherFloor8Trigger");
            laserMgrType = GameCompat.TypeOf("LucasLaserManager");
            objLookupType = GameCompat.TypeOf("CustomObjectLookUp");
            sndLookupType = GameCompat.TypeOf("CustomSoundLookUp");

            if (phoneMgrType != null)
            {
                phoneMgrInsField = AccessTools.Field(phoneMgrType, "Ins");
                phoneKilledRef = Ref<bool>(phoneMgrType, "phoneKilled");
                phoneIsActiveRef = Ref<bool>(phoneMgrType, "IsActive");
            }
            if (phoneBehType != null)
            {
                phoneBehInsField = AccessTools.Field(phoneBehType, "Ins");
                phoneModeField = AccessTools.Field(phoneBehType, "pHONE_mODE");
                phoneAhoRef = Ref<AudioHubObject>(phoneBehType, "myAHO");
                phoneScreenRef = Ref<GameObject>(phoneBehType, "screen");
                phoneScreenRenderRef = Ref<Renderer>(phoneBehType, "screenRender");
                phoneCallRenderRef = Ref<Renderer>(phoneBehType, "callRender");
                phoneClockRenderRef = Ref<Renderer>(phoneBehType, "clockRender");
                phoneCallHolderRef = Ref<GameObject>(phoneBehType, "callHolder");
                phoneClockHolderRef = Ref<GameObject>(phoneBehType, "clockHolder");
                phoneIdleMatRef = Ref<Material>(phoneBehType, "idleScreenMat");
                phoneCallMatRef = Ref<Material>(phoneBehType, "callingScreenMat");
                phoneInCallMatRef = Ref<Material>(phoneBehType, "inCallScreenMat");
                phoneVibRef = Ref<AudioFileDefinition>(phoneBehType, "vibration");
                phoneRingRef = Ref<AudioFileDefinition>(phoneBehType, "ringing");
                phoneAcceptRef = Ref<AudioFileDefinition>(phoneBehType, "accept");
                phoneHangupRef = Ref<AudioFileDefinition>(phoneBehType, "hangup");
                phoneBreathCallsRef = Ref<AudioFileDefinition[]>(phoneBehType, "breathCalls");
            }
            if (nnType != null)
            {
                nnMeField = AccessTools.Field(nnType, "me");
                nnJumpObjRef = Ref<GameObject>(nnType, "BreatherJumpscareObject");
                nnAhoRef = Ref<AudioHubObject>(nnType, "BreatherAHO");
            }
            if (f8Type != null)
            {
                f8MeField = AccessTools.Field(f8Type, "me");
                f8JumpObjRef = Ref<GameObject>(f8Type, "BreatherJumpscareObject");
            }
            if (laserMgrType != null)
            {
                laserInsField = AccessTools.Field(laserMgrType, "Ins");
                laserObjRef = Ref<GameObject>(laserMgrType, "myLaser");
                laserActiveRef = Ref<bool>(laserMgrType, "laserActive");
            }
            if (objLookupType != null)
            {
                f8PrefabField = AccessTools.Field(objLookupType, "Floor8Breather");
            }
            if (sndLookupType != null)
            {
                sndHearYou = AccessTools.Field(sndLookupType, "breather_hearyou");
                sndNightNight = AccessTools.Field(sndLookupType, "breather_nightnight");
                sndBoom = AccessTools.Field(sndLookupType, "booooom");
                sndLaugh = AccessTools.Field(sndLookupType, "wttg1_laugh");
            }
        }

        static AccessTools.FieldRef<object, T> Ref<T>(Type t, string name)
        {
            FieldInfo f = AccessTools.Field(t, name);
            return f != null ? AccessTools.FieldRefAccess<T>(t, name) : null;
        }

        static Component SingletonComp(FieldInfo f)
        {
            if (f == null) return null;
            var c = f.GetValue(null) as Component;
            return c != null ? c : null;
        }

        static AudioFileDefinition Sound(FieldInfo f)
        {
            return f != null ? f.GetValue(null) as AudioFileDefinition : null;
        }

        static int ReadPhoneMode(object beh)
        {
            if ((beh as UnityEngine.Object) == null || phoneModeField == null) return ModeOff;
            object v = phoneModeField.GetValue(beh);
            return v != null ? Convert.ToInt32(v) : ModeOff;
        }

        // Helpers for PhoneLaserPatches
        internal static bool IsPrepCall(object phoneBeh)
        {
            EnsureBound();
            return ReadPhoneMode(phoneBeh) == ModePrepCall;
        }

        internal static bool IsRinging(object phoneBeh)
        {
            EnsureBound();
            return ReadPhoneMode(phoneBeh) == ModeRinging;
        }

        internal static bool PhoneKilled(object phoneMgr)
        {
            EnsureBound();
            return (phoneMgr as UnityEngine.Object) != null && phoneKilledRef != null && phoneKilledRef(phoneMgr);
        }

        /// <summary>
        /// Host: Lucas's laser sweeps (SpawnLaser to DespawnLucasLaser). After the keypad despawn the game drops the hitman's
        /// mutex before the laser comes, so this backs the Hitman threat in ThreatTracker.Reconcile (R172).
        /// </summary>
        internal static bool LaserBacked()
        {
            EnsureBound();
            Component mgr = SingletonComp(laserInsField);
            return mgr != null && laserActiveRef != null && laserActiveRef(mgr);
        }

        static GameObject HostLaserObject()
        {
            Component mgr = SingletonComp(laserInsField);
            if (mgr == null || laserObjRef == null) return null;
            GameObject go = laserObjRef(mgr);
            return go != null ? go : null;
        }

        // ------------------------------------------------------------------ lifecycle & actors

        public static void ResetWorld()
        {
            hostPhoneDef = null;
            hostNnDef = null;
            hostF8Def = null;
            hostLaserDef = null;
            boundHostPhone = null;
            boundHostNn = null;
            boundHostF8 = null;
            boundHostLaser = null;
            hostBaseLaserZ = 0f;
            guestLastPhoneMode = -1;
            guestBaseLaserScale = Vector3.zero;
            DropOwnedMaterial(ref guestScreenMat, ref guestScreenSrc, ref guestScreenRen);
            DropOwnedMaterial(ref guestCallMat, ref guestCallSrc, ref guestCallRen);
            DropOwnedMaterial(ref guestClockMat, ref guestClockSrc, ref guestClockRen);
            warnedNoF8Prefab = false;
            StopAudio();
            if (guestF8Go != null) UnityEngine.Object.Destroy(guestF8Go);
            guestF8Go = null;
            guestF8JumpObj = null;
        }

        public static void RegisterActors(List<ActorDef> into, bool isHost)
        {
            EnsureBound();
            if (isHost) RegisterHost(into);
            else RegisterGuest(into);
        }

        static void RegisterHost(List<ActorDef> into)
        {
            boundHostPhone = null;
            boundHostNn = null;
            boundHostF8 = null;
            boundHostLaser = null;
            // hostBaseLaserZ survives rescans (ResetWorld clears it): a rescan during a kill extension must not
            // re-capture the stretched length as the base.

            hostPhoneDef = new ActorDef
            {
                Id = ActorPhoneId,
                DrivenOnHost = () => false,
                ReadFlags = () => (byte)ReadPhoneMode(boundHostPhone),
                Depth = 0,
            };
            hostNnDef = new ActorDef
            {
                Id = ActorNightNightId,
                DrivenOnHost = () => boundHostNn != null,
                ReadFlags = () => ReadJumpFlag(boundHostNn, nnJumpObjRef),
                Depth = 0,
            };
            hostF8Def = new ActorDef
            {
                Id = ActorFloor8Id,
                DrivenOnHost = () => boundHostF8 != null,
                ReadFlags = () => ReadJumpFlag(boundHostF8, f8JumpObjRef),
                Depth = 0,
            };
            hostLaserDef = new ActorDef
            {
                Id = ActorLaserId,
                DrivenOnHost = () => boundHostLaser != null && boundHostLaser.activeSelf,
                ReadFlags = ReadHostLaserFlags,
                Depth = 0,
            };
            into.Add(hostPhoneDef);
            into.Add(hostNnDef);
            into.Add(hostF8Def);
            into.Add(hostLaserDef);
            RefreshHostActors();
        }

        static byte ReadJumpFlag(Component trig, AccessTools.FieldRef<object, GameObject> jumpRef)
        {
            if (trig == null || jumpRef == null) return 0;
            GameObject go = jumpRef(trig);
            return (byte)(go != null && go.activeSelf ? 1 : 0);
        }

        static byte ReadHostLaserFlags()
        {
            if (boundHostLaser == null || !boundHostLaser.activeSelf) return 0;
            int bits = 1;
            if (hostBaseLaserZ > 0f && boundHostLaser.transform.localScale.z > hostBaseLaserZ * 1.5f) bits |= 2;
            return (byte)bits;
        }

        public static void RefreshHostActors()
        {
            EnsureBound();
            if (hostPhoneDef != null)
            {
                Component phone = SingletonComp(phoneBehInsField);
                if (phone != boundHostPhone)
                {
                    boundHostPhone = phone;
                    hostPhoneDef.Root = phone != null ? phone.transform : null;
                }
                else if (boundHostPhone == null && !object.ReferenceEquals(hostPhoneDef.Root, null))
                {
                    boundHostPhone = null;
                    hostPhoneDef.Root = null;
                }
            }
            if (hostNnDef != null) RefreshTriggerDef(hostNnDef, ref boundHostNn, SingletonComp(nnMeField));
            if (hostF8Def != null) RefreshTriggerDef(hostF8Def, ref boundHostF8, SingletonComp(f8MeField));
            if (hostLaserDef != null)
            {
                GameObject laser = HostLaserObject();
                if (laser != boundHostLaser)
                {
                    boundHostLaser = laser;
                    if (laser != null)
                    {
                        hostLaserDef.Root = laser.transform;
                        hostLaserDef.Renderers = laser.GetComponentsInChildren<Renderer>(true);
                    }
                    else
                    {
                        ClearDef(hostLaserDef);
                    }
                }
                else if (boundHostLaser == null && !object.ReferenceEquals(hostLaserDef.Root, null))
                {
                    boundHostLaser = null;
                    ClearDef(hostLaserDef);
                }
                // Capture the sweep length only while the laser is parked: LucasLaserManager restores it on despawn,
                // whereas an active laser may be mid kill extension.
                if (hostBaseLaserZ <= 0f && boundHostLaser != null && !boundHostLaser.activeSelf)
                    hostBaseLaserZ = boundHostLaser.transform.localScale.z;
            }
        }

        static void RefreshTriggerDef(ActorDef def, ref Component boundComp, Component current)
        {
            if (current != boundComp)
            {
                boundComp = current;
                if (current != null)
                {
                    Animator anim = current.GetComponentInChildren<Animator>(true);
                    def.Root = current.transform;
                    def.Animator = anim;
                    def.Renderers = current.GetComponentsInChildren<Renderer>(true);
                    def.Lights = current.GetComponentsInChildren<Light>(true);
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

        static void RegisterGuest(List<ActorDef> into)
        {
            // 1. Phone (pre-spawned in the apartment)
            Component phone = SingletonComp(phoneBehInsField);
            if (phone != null)
            {
                guestLastPhoneMode = -1;
                into.Add(new ActorDef
                {
                    Id = ActorPhoneId,
                    Root = phone.transform,
                    WriteFlags = f => ApplyGuestPhoneMode(phone, f),
                    Depth = 0,
                });
            }

            // 2. Breather night-night trigger (pre-spawned in PhoneManager.Awake)
            Component nn = SingletonComp(nnMeField);
            if (nn != null)
            {
                GameObject jumpObj = nnJumpObjRef != null ? nnJumpObjRef(nn) : null;
                Animator anim = nn.GetComponentInChildren<Animator>(true);
                GuestSceneEdits.NoRootMotion(anim);
                into.Add(new ActorDef
                {
                    Id = ActorNightNightId,
                    Root = nn.transform,
                    Animator = anim,
                    Renderers = nn.GetComponentsInChildren<Renderer>(true),
                    Lights = nn.GetComponentsInChildren<Light>(true),
                    Params = ActorRegistry.ReadAnimatorParams(ActorNightNightId, anim),
                    RootMotionOff = true,
                    WriteFlags = f =>
                    {
                        bool on = (f & 1) != 0;
                        if (jumpObj != null && jumpObj.activeSelf != on) jumpObj.SetActive(on);
                    },
                    Depth = 0,
                });
            }

            // 3. Breather floor-8 puppet (dynamically spawned on host if keypad is locked)
            GameObject f8Prefab = f8PrefabField != null ? f8PrefabField.GetValue(null) as GameObject : null;
            if (f8Prefab != null)
            {
                if (guestF8Go == null) guestF8Go = SpawnInertFloor8Puppet(f8Prefab);
                Animator anim = guestF8Go.GetComponentInChildren<Animator>(true);
                into.Add(new ActorDef
                {
                    Id = ActorFloor8Id,
                    Root = guestF8Go.transform,
                    Animator = anim,
                    Renderers = guestF8Go.GetComponentsInChildren<Renderer>(true),
                    Lights = guestF8Go.GetComponentsInChildren<Light>(true),
                    Params = ActorRegistry.ReadAnimatorParams(ActorFloor8Id, anim),
                    RootMotionOff = true,
                    WriteFlags = f =>
                    {
                        bool on = (f & 1) != 0;
                        if (guestF8JumpObj != null && guestF8JumpObj.activeSelf != on) guestF8JumpObj.SetActive(on);
                    },
                    Depth = 0,
                });
            }
            else if (!warnedNoF8Prefab)
            {
                warnedNoF8Prefab = true;
                MpLog.Warn("Phone/Laser mirror: CustomObjectLookUp.Floor8Breather is not loaded; floor-8 Breather will not show");
            }

            // 4. Lucas's laser beam (pre-spawned in LucasLaserManager.Start)
            GameObject laser = HostLaserObject();
            if (laser != null)
            {
                foreach (Collider c in laser.GetComponentsInChildren<Collider>(true)) GuestSceneEdits.Disable(c);
                foreach (MonoBehaviour b in laser.GetComponentsInChildren<MonoBehaviour>(true)) GuestSceneEdits.Disable(b);
                if (guestBaseLaserScale == Vector3.zero) guestBaseLaserScale = laser.transform.localScale;
                into.Add(new ActorDef
                {
                    Id = ActorLaserId,
                    Root = laser.transform,
                    Renderers = laser.GetComponentsInChildren<Renderer>(true),
                    WriteFlags = f => ApplyGuestLaserFlags(laser, f),
                    Depth = 0,
                });
            }
        }

        static GameObject SpawnInertFloor8Puppet(GameObject prefab)
        {
            // Awake runs on activation even for a disabled behaviour and makes the puppet BreatherFloor8Trigger.me: put back
            // whatever was there (R175)
            object prevMe = f8MeField != null ? f8MeField.GetValue(null) : null;
            GameObject go = UnityEngine.Object.Instantiate(prefab, ParkedPos, Quaternion.identity);
            go.name = "WTTG2MP_" + ActorFloor8Id;
            go.transform.localScale = new Vector3(0.5f, 0.5f, 0.5f);
            go.SetActive(true);
            if (f8MeField != null) f8MeField.SetValue(null, prevMe);
            Component trig = f8Type != null ? go.GetComponentInChildren(f8Type, true) : null;
            guestF8JumpObj = trig != null && f8JumpObjRef != null ? f8JumpObjRef(trig) : null;
            if (guestF8JumpObj != null) guestF8JumpObj.SetActive(false);
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (MonoBehaviour b in go.GetComponentsInChildren<MonoBehaviour>(true)) b.enabled = false;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (Light l in go.GetComponentsInChildren<Light>(true)) l.enabled = false;
            Animator a = go.GetComponentInChildren<Animator>(true);
            if (a != null) a.applyRootMotion = false;
            return go;
        }

        static void ApplyGuestPhoneMode(Component phone, byte modeByte)
        {
            if (phone == null) return;
            int mode = modeByte;
            if (mode == ModeBusy || mode == guestLastPhoneMode) return;
            guestLastPhoneMode = mode;

            GameObject screen = phoneScreenRef != null ? phoneScreenRef(phone) : null;
            GameObject callHolder = phoneCallHolderRef != null ? phoneCallHolderRef(phone) : null;
            GameObject clockHolder = phoneClockHolderRef != null ? phoneClockHolderRef(phone) : null;
            Renderer screenRen = phoneScreenRenderRef != null ? phoneScreenRenderRef(phone) : null;
            Renderer callRen = phoneCallRenderRef != null ? phoneCallRenderRef(phone) : null;
            Renderer clockRen = phoneClockRenderRef != null ? phoneClockRenderRef(phone) : null;
            Material idleMat = phoneIdleMatRef != null ? phoneIdleMatRef(phone) : null;
            Material callMat = phoneCallMatRef != null ? phoneCallMatRef(phone) : null;
            Material inCallMat = phoneInCallMatRef != null ? phoneInCallMatRef(phone) : null;

            switch (mode)
            {
                case ModeRinging:
                    if (screen != null) screen.SetActive(true);
                    if (callHolder != null) callHolder.SetActive(false);
                    if (clockHolder != null) clockHolder.SetActive(false);
                    if (screenRen != null && callMat != null)
                        UseOwnedMaterial(screenRen, callMat, ref guestScreenMat, ref guestScreenSrc, ref guestScreenRen).SetColor("_EmissionColor", Color.white);
                    break;
                case ModeInCall:
                    if (screen != null) screen.SetActive(true);
                    if (callHolder != null) callHolder.SetActive(true);
                    if (clockHolder != null) clockHolder.SetActive(false);
                    if (screenRen != null && idleMat != null)
                        UseOwnedMaterial(screenRen, idleMat, ref guestScreenMat, ref guestScreenSrc, ref guestScreenRen).SetColor("_EmissionColor", Color.white);
                    if (callRen != null && inCallMat != null)
                    {
                        Material m = UseOwnedMaterial(callRen, inCallMat, ref guestCallMat, ref guestCallSrc, ref guestCallRen);
                        m.color = new Color(0f, 0f, 0f, 1f);
                        m.SetColor("_EmissionColor", Color.white);
                    }
                    break;
                case ModeLockedScreen:
                    if (screen != null) screen.SetActive(true);
                    if (callHolder != null) callHolder.SetActive(false);
                    if (clockHolder != null) clockHolder.SetActive(true);
                    if (screenRen != null && idleMat != null)
                        UseOwnedMaterial(screenRen, idleMat, ref guestScreenMat, ref guestScreenSrc, ref guestScreenRen).SetColor("_EmissionColor", Color.white);
                    if (clockRen != null)
                    {
                        Material clockSrc = guestClockRen == clockRen && guestClockSrc != null ? guestClockSrc : clockRen.sharedMaterial;
                        if (clockSrc != null)
                            UseOwnedMaterial(clockRen, clockSrc, ref guestClockMat, ref guestClockSrc, ref guestClockRen).SetColor("_FaceColor", Color.white);
                    }
                    break;
                default:
                    if (screen != null) screen.SetActive(false);
                    if (callHolder != null) callHolder.SetActive(false);
                    if (clockHolder != null) clockHolder.SetActive(false);
                    break;
            }
        }

        /// <summary>Puts a guest-owned copy of <paramref name="src"/> on <paramref name="r"/>, reusing the current copy when it
        /// was made from the same source and destroying it otherwise.</summary>
        static Material UseOwnedMaterial(Renderer r, Material src, ref Material owned, ref Material ownedSrc, ref Renderer ownedRen)
        {
            if (owned == null || ownedSrc != src || ownedRen != r)
            {
                DropOwnedMaterial(ref owned, ref ownedSrc, ref ownedRen);
                owned = new Material(src);
                ownedSrc = src;
                ownedRen = r;
            }
            if (r.sharedMaterial != owned) r.sharedMaterial = owned;
            return owned;
        }

        /// <summary>Destroys an owned copy, first putting its source back on a renderer that still shows it.</summary>
        static void DropOwnedMaterial(ref Material owned, ref Material ownedSrc, ref Renderer ownedRen)
        {
            if (owned != null)
            {
                if (ownedRen != null && ownedRen.sharedMaterial == owned) ownedRen.sharedMaterial = ownedSrc;
                UnityEngine.Object.Destroy(owned);
            }
            owned = null;
            ownedSrc = null;
            ownedRen = null;
        }

        static void ApplyGuestLaserFlags(GameObject laser, byte flags)
        {
            if (laser == null) return;
            bool active = (flags & 1) != 0;
            if (laser.activeSelf != active) laser.SetActive(active);
            if (guestBaseLaserScale != Vector3.zero)
            {
                bool extended = (flags & 2) != 0;
                Vector3 want = extended
                    ? new Vector3(guestBaseLaserScale.x, guestBaseLaserScale.y, LaserKillZ)
                    : guestBaseLaserScale;
                if ((laser.transform.localScale - want).sqrMagnitude > 0.0001f)
                    laser.transform.localScale = want;
            }
        }

        // ------------------------------------------------------------------ guest tick & audio cues

        public static void TickGuest(bool hostPaused)
        {
            if (!guestPhoneRinging && guestLastPhoneMode != ModeRinging) return;
            Component phone = SingletonComp(phoneBehInsField);
            if (phone == null)
            {
                guestPhoneRinging = false;
                return;
            }
            if (guestLastPhoneMode == ModeRinging && phoneScreenRenderRef != null)
            {
                Renderer screenRen = phoneScreenRenderRef(phone);
                // the owned copy from ApplyGuestPhoneMode; .material would clone it again
                Material screenMat = screenRen != null ? screenRen.sharedMaterial : null;
                if (screenMat != null && screenMat == guestScreenMat)
                {
                    float g = Mathf.PingPong(Time.time, 0.5f) + 0.5f;
                    screenMat.SetColor("_EmissionColor", new Color(g, g, g, 1f));
                }
            }
            if (!guestPhoneRinging || hostPaused) return;
            float dt = Time.deltaTime;
            guestRingAge += dt;
            if (guestRingAge > 35f)
            {
                StopPhoneAudio();
                return;
            }
            AudioHubObject hub = phoneAhoRef != null ? phoneAhoRef(phone) : null;
            if (hub == null) return;
            guestVibTimer -= dt;
            if (guestVibTimer <= 0f)
            {
                guestVibTimer = 3f;
                AudioFileDefinition vib = phoneVibRef != null ? phoneVibRef(phone) : null;
                if (vib != null)
                {
                    Replay.Begin();
                    try { hub.PlaySound(vib); }
                    finally { Replay.End(); }
                }
            }
            guestRingTimer -= dt;
            if (guestRingTimer <= 0f)
            {
                guestRingTimer = 6f;
                AudioFileDefinition ring = phoneRingRef != null ? phoneRingRef(phone) : null;
                if (ring != null)
                {
                    Replay.Begin();
                    try { hub.PlaySound(ring); }
                    finally { Replay.End(); }
                }
            }
        }

        public static bool StopPhoneAudio()
        {
            bool wasRinging = guestPhoneRinging;
            guestPhoneRinging = false;
            guestRingAge = 0f;
            Component phone = SingletonComp(phoneBehInsField);
            if (phone == null) return wasRinging;
            AudioHubObject hub = phoneAhoRef != null ? phoneAhoRef(phone) : null;
            if (hub == null) return wasRinging;
            KillDef(hub, phoneVibRef != null ? phoneVibRef(phone) : null);
            KillDef(hub, phoneRingRef != null ? phoneRingRef(phone) : null);
            AudioFileDefinition[] calls = phoneBreathCallsRef != null ? phoneBreathCallsRef(phone) : null;
            if (calls != null)
            {
                for (int i = 0; i < calls.Length; i++) KillDef(hub, calls[i]);
            }
            return wasRinging;
        }

        public static void StopAudio()
        {
            StopPhoneAudio();
            Component nn = SingletonComp(nnMeField);
            AudioHubObject nnHub = nn != null && nnAhoRef != null ? nnAhoRef(nn) : null;
            KillDef(nnHub, Sound(sndNightNight));
        }

        static void KillDef(AudioHubObject hub, AudioFileDefinition def)
        {
            if (hub != null && def != null && def.AudioClip != null) hub.KillSound(def.AudioClip);
        }

        public static string PlayCue(ThreatKind kind, ThreatPhase phase, ThreatStep step, bool consoleView)
        {
            EnsureBound();
            if (kind == ThreatKind.Breather)
            {
                if (phase != ThreatPhase.Step) return null;
                Component phone = SingletonComp(phoneBehInsField);
                AudioHubObject hub = phone != null && phoneAhoRef != null ? phoneAhoRef(phone) : null;
                switch (step)
                {
                    case ThreatStep.BreatherPhoneRing:
                    {
                        if (hub == null) return null;
                        AudioFileDefinition vib = phoneVibRef != null ? phoneVibRef(phone) : null;
                        AudioFileDefinition ring = phoneRingRef != null ? phoneRingRef(phone) : null;
                        if (vib == null && ring == null) return null;
                        guestPhoneRinging = true;
                        guestRingAge = 0f;
                        guestVibTimer = 3f;
                        guestRingTimer = 6f;
                        if (vib != null) hub.PlaySound(vib);
                        if (ring != null) hub.PlaySound(ring);
                        return "phone ringing";
                    }
                    case ThreatStep.BreatherPhoneAnswered:
                    {
                        StopPhoneAudio();
                        if (hub == null) return null;
                        bool played = false;
                        AudioFileDefinition accept = phoneAcceptRef != null ? phoneAcceptRef(phone) : null;
                        if (accept != null)
                        {
                            hub.PlaySound(accept);
                            played = true;
                        }
                        AudioFileDefinition[] breaths = phoneBreathCallsRef != null ? phoneBreathCallsRef(phone) : null;
                        if (breaths != null && breaths.Length > 0 && breaths[0] != null)
                        {
                            hub.PlaySoundCustomDelay(breaths[0], 0.75f);
                            played = true;
                        }
                        return played ? "phone answered" : null;
                    }
                    case ThreatStep.BreatherPhoneIgnored:
                    {
                        StopPhoneAudio();
                        if (hub == null) return null;
                        AudioFileDefinition hangup = phoneHangupRef != null ? phoneHangupRef(phone) : null;
                        if (hangup == null) return null;
                        hub.PlaySound(hangup);
                        return "phone hangup";
                    }
                    case ThreatStep.BreatherPhoneKillArmed:
                        if (!consoleView || GameManager.AudioSlinger == null) return null;
                        AudioFileDefinition hy = Sound(sndHearYou);
                        if (hy == null) return null;
                        GameManager.AudioSlinger.PlaySound(hy);
                        return "breather phone kill armed";
                    case ThreatStep.BreatherNightNightJump:
                    {
                        bool played = false;
                        if (consoleView && GameManager.AudioSlinger != null && LookUp.SoundLookUp != null && LookUp.SoundLookUp.JumpHit7 != null)
                        {
                            GameManager.AudioSlinger.PlaySound(LookUp.SoundLookUp.JumpHit7);
                            played = true;
                        }
                        Component nn = SingletonComp(nnMeField);
                        AudioHubObject nnHub = nn != null && nnAhoRef != null ? nnAhoRef(nn) : null;
                        AudioFileDefinition nnSnd = Sound(sndNightNight);
                        if (nnHub != null && nnSnd != null)
                        {
                            nnHub.PlaySoundCustomDelay(nnSnd, 1.05f);
                            played = true;
                        }
                        return played ? "breather night-night jump" : null;
                    }
                    case ThreatStep.BreatherFloor8Jump:
                    {
                        // the game's stairway jump plays these two in the hacker's ears (2D), so only the console view hears them
                        if (!consoleView || GameManager.AudioSlinger == null) return null;
                        bool played = false;
                        if (LookUp.SoundLookUp != null && LookUp.SoundLookUp.JumpHit7 != null)
                        {
                            GameManager.AudioSlinger.PlaySoundWithCustomDelay(LookUp.SoundLookUp.JumpHit7, 0.25f);
                            played = true;
                        }
                        AudioFileDefinition laugh = Sound(sndLaugh);
                        if (laugh != null)
                        {
                            GameManager.AudioSlinger.PlaySoundWithCustomDelay(laugh, 0.7f);
                            played = true;
                        }
                        return played ? "breather floor 8 jump" : null;
                    }
                    default:
                        return null;
                }
            }
            if (kind == ThreatKind.Hitman && phase == ThreatPhase.Step && step == ThreatStep.HitmanLaserKill)
            {
                if (!consoleView || GameManager.AudioSlinger == null) return null;
                AudioFileDefinition boom = Sound(sndBoom);
                if (boom == null) return null;
                GameManager.AudioSlinger.PlaySound(boom);
                return "lucas laser boom";
            }
            return null;
        }

        public static string Backing(byte enemyState)
        {
            EnsureBound();
            if (enemyState == (byte)ENEMY_STATE.BREATHER)
            {
                Component mgr = SingletonComp(phoneMgrInsField);
                if (mgr != null && ((phoneIsActiveRef != null && phoneIsActiveRef(mgr)) || (phoneKilledRef != null && phoneKilledRef(mgr))))
                    return "PhoneManager active";
                if (SingletonComp(f8MeField) != null) return "BreatherFloor8Trigger active";
            }
            if (enemyState == (byte)ENEMY_STATE.HITMAN)
            {
                Component mgr = SingletonComp(laserInsField);
                if (mgr != null && laserActiveRef != null && laserActiveRef(mgr)) return "LucasLaserManager active";
            }
            return null;
        }
    }
}
