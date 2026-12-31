using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using DG.Tweening;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using WTTG2MP.Core.Interp;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror
{
    /// <summary>
    /// WTTG2+ building objects (plus-plan P1, R161): elevator, keypad, killed lights, sulphur, router, tarot deck, hallway
    /// camera, strong flashlight and remote VPNs. All WTTG2+ types and members are resolved lazily when
    /// <see cref="GameCompat.Plus"/> is true and registered in <see cref="HookTargets"/>; nothing here runs on the original game.
    /// </summary>
    internal static class BuildingObjects
    {
        static readonly AccessTools.FieldRef<baseController, bool> LockControl =
            AccessTools.FieldRefAccess<baseController, bool>("lockControl");

        static bool bound;

        /// <summary>WTTG2+'s HARDWARE_PRODUCTS.STRONG_FLASHLIGHT (the original game has no such value; checked by the hook audit).</summary>
        internal const byte StrongFlashlightProduct = 14;

        // Elevator
        static Type elevType, callType, closeType, soundType;
        static FieldInfo elevIns, elevClose;
        static AccessTools.FieldRef<object, GameObject> elevObjRef, elevDoorRef;
        static AccessTools.FieldRef<object, int> elevFloorRef, callFloorRef;
        static AccessTools.FieldRef<object, bool> elevRidingRef, closeInteractLockRef, closeIsCloseUpRef;
        static AccessTools.FieldRef<bool> elevElevatingRef;
        static AccessTools.FieldRef<object, GameObject>[] elevImpostorRefs;
        static FieldInfo sndStart, sndDing;
        static MethodInfo elevOpenDoor, elevCloseDoor, elevStartSeq, elevCall, closeLeave, closeSetCam, closeHookGet;
        static MethodInfo playSound, playSoundDelay;

        // Keypad
        static Type keypadType, keypadLookupType;
        static FieldInfo kpIns, kpNumpad, kpLookup;
        static AccessTools.FieldRef<object, int> kpCodeRef;
        static AccessTools.FieldRef<object, bool> kpDoorLockedRef;
        static AccessTools.FieldRef<object, string> kpComboRef;
        static Func<bool> kpOwnedGet, kpLockedGet;
        static MethodInfo kpBuy, kpDevTrigger, kpLookupUnlock;

        // Killed lights (lightSwitch01..05 -> ElectricLightManager.LIGHT_LOC: BED=0, CLOSET=1, KITCHEN=3, BATHROOM=4, COMPUTER=2)
        static readonly int[] AptSwitchLightLoc = { 0, 1, 3, 4, 2 };
        static MethodInfo lightKill;
        static AccessTools.FieldRef<InteractiveLight, bool> lightBeforeForceOffRef;

        // Sulphur
        static Type sulphurInvType, sulphurPkgType;
        static AccessTools.FieldRef<int> sulphurAmountRef;
        static FieldInfo sulphurPkgIns;
        static MethodInfo sulphurUpdate;

        // Router
        static Type routerType;
        static FieldInfo routerIns, routerMesh, routerDocIconRef;
        static AccessTools.FieldRef<object, bool> routerOwnedRef, routerActiveRef, routerJammedRef, routerLockedRef;
        static AccessTools.FieldRef<object, int> routerSwitchRef;
        static FieldInfo routerMatReset, routerMatOn, routerMatOn2, routerMatOn3, routerMatOn4, routerMatAll;
        static FieldInfo routerMatJ1, routerMatJ2, routerMatJ3, routerMatJ4, routerMatJAll;
        static MethodInfo routerMoveMe, routerLeft, routerRight;
        static bool pendingRouterMove;
        static bool pendingRouterActive, pendingRouterJammed, pendingRouterLocked;
        static byte pendingRouterSwitch;

        // Tarot
        static Type tarotBehType, tarotAnimType, tarotRefillType;
        static FieldInfo tarotIns, tarotAnimIns, tarotCards;
        static AccessTools.FieldRef<bool> tarotOwnedRef, tarotOnTableRef;
        static AccessTools.FieldRef<int> tarotCurCardRef;
        static MethodInfo tarotMoveMe, tarotRefill;

        // Hallway security camera
        static Type camHookType;
        static AccessTools.FieldRef<bool> camHookBoughtRef;
        static MethodInfo camHookInstall;
        static FieldInfo delfalcoIns, secCamIconRef;
        static bool pendingSecCam;

        // Strong flashlight
        static PropertyInfo flashLightGet;

        // Remote VPNs (WTTG2+ fields/properties)
        static AccessTools.FieldRef<RemoteVPNManager, List<RemoteVPNObject>> vpnOwnedListRef;
        static AccessTools.FieldRef<RemoteVPNManager, RemoteVPNObject> vpnCurrentRef;
        static AccessTools.FieldRef<RemoteVPNManager, RemoteVPNManagerData> vpnDataRef;
        static AccessTools.FieldRef<RemoteVPNObject, MeshRenderer> vpnMeshRef;
        static AccessTools.FieldRef<RemoteVPNObject, InteractionHook> vpnHookRef;
        static AccessTools.FieldRef<RemoteVPNObject, int> vpnLevelRef;
        static AccessTools.FieldRef<RemoteVPNPlacementBehaviour, MeshRenderer> vpnPreviewMeshRef;
        static AccessTools.FieldRef<VPNVolume, List<RemoteVPNObject>> vpnVolListRef;
        static FieldInfo vpnPlacedEvt, vpnReturnedEvt;
        static MethodInfo vpnPlacedSet;
        static MethodInfo vpnTake, vpnVolClear;

        // Runtime cached scene references (cleared per world)
        static readonly LightTrigger[] aptSwitches = new LightTrigger[5];
        static readonly Dictionary<int, List<Component>> elevCallButtons = new Dictionary<int, List<Component>>();
        static Light elevLight;
        static GameObject elevLightOwner;
        static AudioHubObject elevAudioHub;
        static GameObject elevAudioHubOwner;
        static bool switchesScanned;
        static int worldGen;
        static GameObject[] tarotScaleOwner;
        static Vector3[] tarotOrigScales;
        static Light boostedFlashlight;
        static float origFlashlightIntensity;
        static float origFlashlightRange;

        // Host-side elevator motion tracking (for unmanned guest rides and external calls; uses Time.time so pauses do not drift)
        internal static bool HostUnmannedMoving;
        internal static int HostUnmannedTarget = 8;
        internal static int HostCallTarget = -1;
        static float hostCallStartedAt = -100f;
        static float hostCallArrivedAt = -100f;
        static bool hostRidePending;
        static float hostRidePendingAt = -100f;
        // The host ride this plugin started and has not finished (safe ride before the game takes over, or a guard ride):
        // ClearSceneCache runs it so a session ending mid-ride never leaves ForceLock, HostUnmannedMoving or the cabin stuck.
        static Action abortHostRide;
        // The cabin tween of a guard ride: the only elevator tween this plugin may kill (never the game's own ride tween).
        static Tween guardRideTween;
        static int hostLastRideTarget = 8;
        static int guestRidingStartedFrame;
        static int guestRideFromFloor = -1;
        static bool pendingLeaveCloseUp;
        static bool pendingGuestUnlock;
        static object lastGuestElevIns;
        static int lastGuestElevFloor = -1;
        static int lastGuestCloseFloor = -1;
        static bool guestCloseLocked;
        const float GuestReconcileInterval = 1f;
        static float lastGuestReconcileAt = -100f;
        static int lastSulphurVisualCount = -1;
        static bool sulphurClampLogged;
        static bool cabinYMismatchLogged;
        static bool pendingVpnUiRecover;
        static int pendingVpnUiRecoverFrame;
        static Transform vpnProbe;

        static readonly Vector3 RouterPos = new Vector3(-5.66f, 39.1f, -1.93f);
        static readonly Vector3 RouterRot = new Vector3(0f, -86f, 0f);
        static readonly Vector3 RouterScale = new Vector3(0.45f, 0.45f, 0.45f);
        static readonly Vector3 TarotPos = new Vector3(1.393f, 40.68f, 2.489f);
        static readonly Vector3 TarotRot = new Vector3(0f, -20f, 180f);
        static readonly Vector3 TarotScale = new Vector3(0.3f, 0.3f, 0.3f);

        static BuildingObjects() { EnsureBound(); }

        static AccessTools.FieldRef<T, F> TryFieldRef<T, F>(string name) where T : class
        {
            return AccessTools.Field(typeof(T), name) != null ? AccessTools.FieldRefAccess<T, F>(name) : null;
        }

        static AccessTools.FieldRef<F> TryStaticFieldRef<F>(FieldInfo f)
        {
            return f != null ? AccessTools.StaticFieldRefAccess<F>(f) : null;
        }

        static AccessTools.FieldRef<object, F> TryObjFieldRef<F>(Type t, string name)
        {
            FieldInfo f = t != null ? AccessTools.Field(t, name) : null;
            return f != null && f.FieldType == typeof(F) ? AccessTools.FieldRefAccess<object, F>(f) : null;
        }

        static void EnsureBound()
        {
            if (bound || !GameCompat.Plus) return;
            bound = true;

            elevType = GameCompat.TypeOf("CustomElevatorManager");
            callType = GameCompat.TypeOf("CallToElevator");
            closeType = GameCompat.TypeOf("CloseUpTrigger");
            soundType = GameCompat.TypeOf("CustomSoundLookUp");
            if (elevType != null)
            {
                elevIns = AccessTools.Field(elevType, "Ins");
                elevObjRef = TryObjFieldRef<GameObject>(elevType, "myElevator");
                elevDoorRef = TryObjFieldRef<GameObject>(elevType, "myDoor");
                elevFloorRef = TryObjFieldRef<int>(elevType, "WhereIAm");
                elevElevatingRef = TryStaticFieldRef<bool>(AccessTools.Field(elevType, "Elevating"));
                elevRidingRef = TryObjFieldRef<bool>(elevType, "iAmRiding");
                elevClose = AccessTools.Field(elevType, "myClose");
                elevImpostorRefs = new[]
                {
                    TryObjFieldRef<GameObject>(elevType, "floor1impostorDoor"),
                    TryObjFieldRef<GameObject>(elevType, "floor3impostorDoor"),
                    TryObjFieldRef<GameObject>(elevType, "floor5impostorDoor"),
                    TryObjFieldRef<GameObject>(elevType, "floor6impostorDoor"),
                    TryObjFieldRef<GameObject>(elevType, "floor8impostorDoor"),
                    TryObjFieldRef<GameObject>(elevType, "floor10impostorDoor"),
                };
                elevOpenDoor = AccessTools.Method(elevType, "OpenMyDoor");
                elevCloseDoor = AccessTools.Method(elevType, "CloseMyDoor");
                elevStartSeq = AccessTools.Method(elevType, "StartElevatorSequence");
                elevCall = AccessTools.Method(elevType, "CallElevator");
            }
            if (callType != null) callFloorRef = TryObjFieldRef<int>(callType, "MyElevatorFloor");
            if (closeType != null)
            {
                closeInteractLockRef = TryObjFieldRef<bool>(closeType, "interactLock");
                closeIsCloseUpRef = TryObjFieldRef<bool>(closeType, "isCloseUp");
                closeLeave = AccessTools.Method(closeType, "MeLeaveClose");
                closeSetCam = AccessTools.Method(closeType, "setNewCameraPos");
                closeHookGet = AccessTools.PropertyGetter(closeType, "getInteractionHook");
            }
            if (soundType != null)
            {
                sndStart = AccessTools.Field(soundType, "elevatorStart");
                sndDing = AccessTools.Field(soundType, "elevatorDing");
            }
            playSound = AccessTools.Method(typeof(audioSlinger), "PlaySound", new[] { typeof(AudioFileDefinition) });
            playSoundDelay = AccessTools.Method(typeof(audioSlinger), "PlaySoundWithCustomDelay", new[] { typeof(AudioFileDefinition), typeof(float) });

            keypadType = GameCompat.TypeOf("KeypadManager");
            keypadLookupType = GameCompat.TypeOf("KeypadLookup");
            if (keypadType != null)
            {
                kpIns = AccessTools.Field(keypadType, "Ins");
                kpCodeRef = TryObjFieldRef<int>(keypadType, "Code");
                kpDoorLockedRef = TryObjFieldRef<bool>(keypadType, "doorLocked");
                kpNumpad = AccessTools.Field(keypadType, "numpad");
                kpComboRef = TryObjFieldRef<string>(keypadType, "currentCodeCombo");
                kpLookup = AccessTools.Field(keypadType, "myKeypad");
                PropertyInfo kpOwnedProp = AccessTools.Property(keypadType, "Owned");
                MethodInfo kpOwnedGetter = kpOwnedProp != null ? kpOwnedProp.GetGetMethod(true) : null;
                kpOwnedGet = kpOwnedGetter != null ? Delegate.CreateDelegate(typeof(Func<bool>), kpOwnedGetter, false) as Func<bool> : null;
                PropertyInfo kpLockedProp = AccessTools.Property(keypadType, "Locked");
                MethodInfo kpLockedGetter = kpLockedProp != null ? kpLockedProp.GetGetMethod(true) : null;
                kpLockedGet = kpLockedGetter != null ? Delegate.CreateDelegate(typeof(Func<bool>), kpLockedGetter, false) as Func<bool> : null;
                kpBuy = AccessTools.Method(keypadType, "BuyKeypad");
                kpDevTrigger = AccessTools.Method(keypadType, "DevTriggerAction");
            }
            if (keypadLookupType != null) kpLookupUnlock = AccessTools.Method(keypadLookupType, "Unlock");

            lightKill = AccessTools.Method(typeof(LightTrigger), "KILLLIGHT");
            lightBeforeForceOffRef = TryFieldRef<InteractiveLight, bool>("beforeForceOff");

            sulphurInvType = GameCompat.TypeOf("SulphurInventory");
            sulphurPkgType = GameCompat.TypeOf("SulphurPackageObject");
            if (sulphurInvType != null) sulphurAmountRef = TryStaticFieldRef<int>(AccessTools.Field(sulphurInvType, "SulphurAmount"));
            if (sulphurPkgType != null)
            {
                sulphurPkgIns = AccessTools.Field(sulphurPkgType, "Ins");
                sulphurUpdate = AccessTools.Method(sulphurPkgType, "UpdateSulphurPackages");
            }

            routerType = GameCompat.TypeOf("RouterBehaviour");
            if (routerType != null)
            {
                routerIns = AccessTools.Field(routerType, "Ins");
                routerOwnedRef = TryObjFieldRef<bool>(routerType, "Owned");
                routerActiveRef = TryObjFieldRef<bool>(routerType, "RouterIsActive");
                routerSwitchRef = TryObjFieldRef<int>(routerType, "routerHubSwitch");
                routerJammedRef = TryObjFieldRef<bool>(routerType, "IsJammed");
                routerLockedRef = TryObjFieldRef<bool>(routerType, "RouterLocked");
                routerMesh = AccessTools.Field(routerType, "myMeshRenderer");
                routerMatReset = AccessTools.Field(routerType, "matReset");
                routerMatOn = AccessTools.Field(routerType, "matOn1");
                routerMatOn2 = AccessTools.Field(routerType, "matOn2");
                routerMatOn3 = AccessTools.Field(routerType, "matOn3");
                routerMatOn4 = AccessTools.Field(routerType, "matOn4");
                routerMatAll = AccessTools.Field(routerType, "matOn1234");
                routerMatJ1 = AccessTools.Field(routerType, "matOnLY1JJ");
                routerMatJ2 = AccessTools.Field(routerType, "matOnLY2JJ");
                routerMatJ3 = AccessTools.Field(routerType, "matOnLY3JJ");
                routerMatJ4 = AccessTools.Field(routerType, "matOnLY4JJ");
                routerMatJAll = AccessTools.Field(routerType, "matOnAllJJ");
                routerMoveMe = AccessTools.Method(routerType, "MoveMe");
                routerLeft = AccessTools.Method(routerType, "leftClickAction");
                routerRight = AccessTools.Method(routerType, "rightClickAction");
            }

            tarotBehType = GameCompat.TypeOf("TarotCardsBehaviour");
            tarotAnimType = GameCompat.TypeOf("TarotCardPullAnim");
            tarotRefillType = GameCompat.TypeOf("TarotRefiller");
            if (tarotBehType != null)
            {
                tarotIns = AccessTools.Field(tarotBehType, "Ins");
                tarotOwnedRef = TryStaticFieldRef<bool>(AccessTools.Field(tarotBehType, "Owned"));
                tarotOnTableRef = TryStaticFieldRef<bool>(AccessTools.Field(tarotBehType, "CardsOnTable"));
                tarotMoveMe = AccessTools.Method(tarotBehType, "MoveMe");
            }
            if (tarotAnimType != null)
            {
                tarotAnimIns = AccessTools.Field(tarotAnimType, "Ins");
                tarotCurCardRef = TryStaticFieldRef<int>(AccessTools.Field(tarotAnimType, "currentCard"));
                tarotCards = AccessTools.Field(tarotAnimType, "cards");
            }
            if (tarotRefillType != null) tarotRefill = AccessTools.Method(tarotRefillType, "RefillCards");

            camHookType = GameCompat.TypeOf("CamHookBehaviour");
            if (camHookType != null)
            {
                camHookBoughtRef = TryStaticFieldRef<bool>(AccessTools.Field(camHookType, "BoughtCameras"));
                camHookInstall = AccessTools.Method(camHookType, "InstallCamera");
            }
            Type delfalcoType = GameCompat.TypeOf("DelfalcoBehaviour");
            if (delfalcoType != null) delfalcoIns = AccessTools.Field(delfalcoType, "Ins");
            Type appCreatorType = GameCompat.TypeOf("AppCreator");
            if (appCreatorType != null)
            {
                secCamIconRef = AccessTools.Field(appCreatorType, "SecCamsIconObject");
                routerDocIconRef = AccessTools.Field(appCreatorType, "RouterDocIcon");
            }

            flashLightGet = AccessTools.Property(typeof(FlashLightBehaviour), "getFlashlight");

            vpnOwnedListRef = TryFieldRef<RemoteVPNManager, List<RemoteVPNObject>>("currentlyOwnedVPNS");
            vpnCurrentRef = TryFieldRef<RemoteVPNManager, RemoteVPNObject>("currentRemoteVPN");
            vpnDataRef = TryFieldRef<RemoteVPNManager, RemoteVPNManagerData>("myData");
            vpnPlacedEvt = AccessTools.Field(typeof(RemoteVPNManager), "RemoteVPNWasPlaced");
            vpnReturnedEvt = AccessTools.Field(typeof(RemoteVPNManager), "RemoteVPNWasReturned");
            PropertyInfo vpnPlacedProp = AccessTools.Property(typeof(RemoteVPNObject), "Placed");
            vpnPlacedSet = vpnPlacedProp != null ? vpnPlacedProp.GetSetMethod(true) : null;
            vpnMeshRef = TryFieldRef<RemoteVPNObject, MeshRenderer>("myMeshRenderer");
            vpnHookRef = TryFieldRef<RemoteVPNObject, InteractionHook>("myInteractionHook");
            vpnLevelRef = TryFieldRef<RemoteVPNObject, int>("myLevel");
            vpnTake = AccessTools.Method(typeof(RemoteVPNObject), "enterPlacementMode");
            vpnPreviewMeshRef = TryFieldRef<RemoteVPNPlacementBehaviour, MeshRenderer>("remoteVPNObjectMeshRenderer");
            vpnVolListRef = TryFieldRef<VPNVolume, List<RemoteVPNObject>>("currentPlacedRemoteVPNS");
            vpnVolClear = AccessTools.Method(typeof(VPNVolume), "clearRemoteVPNFromList");
        }

        /// <summary>
        /// Drops the per-world caches. A host ride the plugin started is finished first. The game's own ride tween is never
        /// killed on the host: its OnComplete ungrounds the player and clears Elevating. Only the mirroring guest
        /// (<paramref name="killCabinTweens"/>) kills every cabin tween, because its cabin only follows the host.
        /// </summary>
        public static void ClearSceneCache(bool killCabinTweens = false)
        {
            AbortHostRide();
            worldGen++;
            if (killCabinTweens && GameCompat.Plus)
            {
                GameObject elev = ElevatorGo();
                if (elev != null) DOTween.Kill(elev.transform);
            }
            RestoreStrongFlashlight();
            for (int i = 0; i < aptSwitches.Length; i++) aptSwitches[i] = null;
            elevCallButtons.Clear();
            elevCallScanAt = -100f;
            tickErrors = 0;
            elevInsCached = null;
            elevInsFrame = -1;
            elevLight = null;
            elevLightOwner = null;
            elevAudioHub = null;
            elevAudioHubOwner = null;
            tarotScaleOwner = null;
            tarotOrigScales = null;
            switchesScanned = false;
            HostUnmannedMoving = false;
            HostUnmannedTarget = 8;
            HostCallTarget = -1;
            hostCallStartedAt = -100f;
            hostCallArrivedAt = -100f;
            hostRidePending = false;
            hostRidePendingAt = -100f;
            hostLastRideTarget = 8;
            guestRidingStartedFrame = 0;
            guestRideFromFloor = -1;
            pendingSecCam = false;
            pendingRouterMove = false;
            pendingLeaveCloseUp = false;
            pendingGuestUnlock = false;
            lastGuestElevIns = null;
            lastGuestElevFloor = -1;
            lastGuestCloseFloor = -1;
            guestCloseLocked = false;
            lastGuestReconcileAt = -100f;
            lastSulphurVisualCount = -1;
            sulphurClampLogged = false;
            cabinYMismatchLogged = false;
            pendingVpnUiRecover = false;
            pendingVpnUiRecoverFrame = 0;
        }

        public static void ReleaseGuestElevatorCloseLock()
        {
            if (!guestCloseLocked) return;
            guestCloseLocked = false;
            if (!GameCompat.Plus) return;
            EnsureBound();
            object close = ElevatorClose(ElevatorIns());
            var hook = close != null && closeHookGet != null ? closeHookGet.Invoke(close, null) as InteractionHook : null;
            if (hook != null) hook.ForceLock = false;
        }

        public static void ResetGuestState()
        {
            ReleaseGuestElevatorCloseLock();
            RestoreStrongFlashlight();
            lastGuestElevIns = null;
            lastGuestElevFloor = -1;
            lastGuestCloseFloor = -1;
            lastGuestReconcileAt = -100f;
            lastSulphurVisualCount = -1;
            pendingSecCam = false;
            pendingRouterMove = false;
            pendingVpnUiRecover = false;
        }

        public static void ScanScene()
        {
            EnsureBound();
            if (!GameCompat.Plus) return;
            switchesScanned = true;
            for (int i = 0; i < aptSwitches.Length; i++)
            {
                GameObject go = GameObject.Find("lightSwitch0" + (i + 1));
                aptSwitches[i] = go != null ? go.GetComponent<LightTrigger>() : null;
            }
            elevLight = null;
            elevLightOwner = null;
            ElevatorLight(ElevatorGo());
        }

        static Light ElevatorLight(GameObject elev)
        {
            if (elev == null)
            {
                elevLight = null;
                elevLightOwner = null;
                return null;
            }
            if (elevLightOwner != elev)
            {
                elevLightOwner = elev;
                elevLight = elev.GetComponentInChildren<Light>(true);
            }
            return elevLight;
        }

        // ---- helpers

        /// <summary>Returns <paramref name="o"/> if alive, or null for null or a destroyed UnityEngine.Object.</summary>
        static object LiveObj(object o)
        {
            if (o == null) return null;
            var uo = o as UnityEngine.Object;
            if (!ReferenceEquals(uo, null) && uo == null) return null;
            return o;
        }

        static object elevInsCached;
        static int elevInsFrame = -1;

        /// <summary>CustomElevatorManager.Ins, read by reflection once per frame (several readers ask for it every frame).</summary>
        static object ElevatorIns()
        {
            EnsureBound();
            int frame = Time.frameCount;
            if (frame != elevInsFrame)
            {
                elevInsFrame = frame;
                elevInsCached = elevIns != null ? elevIns.GetValue(null) : null;
            }
            return LiveObj(elevInsCached);
        }
        public static GameObject ElevatorGo() { object ins = ElevatorIns(); return ins != null && elevObjRef != null ? elevObjRef(ins) : null; }
        static GameObject ElevatorDoorGo(object ins) { return ins != null && elevDoorRef != null ? elevDoorRef(ins) : null; }
        static object ElevatorClose(object ins) { return ins != null && elevClose != null ? LiveObj(elevClose.GetValue(ins)) : null; }
        public static int ElevatorFloor() { object ins = ElevatorIns(); return ins != null && elevFloorRef != null ? elevFloorRef(ins) : 8; }
        static bool RawElevating() { EnsureBound(); return elevElevatingRef != null && elevElevatingRef(); }

        static bool HostIsRidingElevator(object ins)
        {
            return ins != null && elevRidingRef != null && elevRidingRef(ins);
        }

        /// <summary>Host: the hacker, standing in the cabin, can be taken along by the game's own ride sequence.</summary>
        static bool HostCanRideAlong(object ins)
        {
            return !HostIsRidingElevator(ins) && roamController.Ins != null && roamController.Ins.Active
                && StateManager.PlayerState != PLAYER_STATE.BUSY && elevStartSeq != null;
        }

        /// <summary>Host: the hacker is currently riding inside the elevator (WTTG2+ hides the six hallway roots mid-ride).</summary>
        public static bool HostIsRidingElevator()
        {
            return HostIsRidingElevator(ElevatorIns());
        }

        /// <summary>Host: the hacker is riding, using the panel close-up (even from the doorway), or standing inside the cabin.</summary>
        static bool HostUsingElevator(object ins, GameObject elev)
        {
            if (HostIsRidingElevator(ins)) return true;
            if (IsElevatorCloseUpActive(ElevatorClose(ins))) return true;
            return elev != null && roamController.Ins != null
                && BuildingState.IsInsideElevator(V(roamController.Ins.transform.position), elev.transform.position.y);
        }

        const float CabinAudioMaxHearDist = 12f;

        static AudioHubObject ElevatorAudioHub(GameObject elev)
        {
            if (elev == null)
            {
                elevAudioHub = null;
                elevAudioHubOwner = null;
                return null;
            }
            if (elevAudioHubOwner != elev || elevAudioHub == null)
            {
                elevAudioHubOwner = elev;
                Transform existing = elev.transform.Find("WTTG2MP_ElevatorAudio");
                elevAudioHub = existing != null ? existing.GetComponent<AudioHubObject>() : null;
                if (elevAudioHub == null)
                {
                    var go = new GameObject("WTTG2MP_ElevatorAudio");
                    go.transform.SetParent(elev.transform, false);
                    // MyAudioHub defaults to AUDIO_HUB.UNIVERSAL (0), so Awake does not replace any global AudioSlinger hub.
                    elevAudioHub = go.AddComponent<AudioHubObject>();
                }
            }
            return elevAudioHub;
        }

        /// <summary>
        /// Plays an elevator sound positionally on the cabin when the local listener is nearby. WTTG2+ defines
        /// elevatorStart/elevatorDing on AUDIO_HUB.PLAYER_HUB (head-attached, logarithmic rolloff that never fades to 0),
        /// so playing them through AudioSlinger on an unmanned guard ride would play in the hacker's ears everywhere.
        /// </summary>
        static void PlaySndAtCabin(GameObject elev, FieldInfo f, float delay = 0f)
        {
            if (elev == null || f == null) return;
            var clip = f.GetValue(null) as AudioFileDefinition;
            if (clip == null) return;
            Vector3 listenerPos;
            Camera main;
            if (CameraManager.Get(CAMERA_ID.MAIN, out main) && main != null) listenerPos = main.transform.position;
            else if (roamController.Ins != null) listenerPos = roamController.Ins.transform.position;
            else return;
            if ((elev.transform.position - listenerPos).sqrMagnitude > CabinAudioMaxHearDist * CabinAudioMaxHearDist) return;
            AudioHubObject hub = ElevatorAudioHub(elev);
            if (hub == null) return;
            if (delay > 0f) hub.PlaySoundCustomDelay(clip, delay);
            else hub.PlaySound(clip);
        }

        static void PlaySnd(FieldInfo f, float delay = 0f)
        {
            if (f == null || GameManager.AudioSlinger == null) return;
            var clip = f.GetValue(null) as AudioFileDefinition;
            if (clip == null) return;
            if (delay > 0f && playSoundDelay != null) playSoundDelay.Invoke(GameManager.AudioSlinger, new object[] { clip, delay });
            else if (playSound != null) playSound.Invoke(GameManager.AudioSlinger, new object[] { clip });
        }

        public static int CallFloorOf(object callComponent)
        {
            EnsureBound();
            callComponent = LiveObj(callComponent);
            return callComponent != null && callFloorRef != null ? callFloorRef(callComponent) : 0;
        }

        public static void LeaveElevatorCloseUp()
        {
            object close = ElevatorClose(ElevatorIns());
            if (close == null || closeLeave == null) return;
            bool locked = closeInteractLockRef != null && closeInteractLockRef(close);
            bool open = closeIsCloseUpRef != null && closeIsCloseUpRef(close);
            if (locked)
            {
                // CloseUpTrigger opens the button canvas 0.25 s before goClose's tween unlocks interactLock.
                pendingLeaveCloseUp = true;
                return;
            }
            if (!open)
            {
                // CloseUpTrigger.leaveClose() does not check isCloseUp; invoking it while not in close-up
                // reparents the main camera to lastCameraParent (null or stale) and detaches it from roamController.
                pendingLeaveCloseUp = false;
                return;
            }
            pendingLeaveCloseUp = false;
            closeLeave.Invoke(close, null);
        }

        static void TickPendingLeaveCloseUp()
        {
            if (!pendingLeaveCloseUp) return;
            object close = ElevatorClose(ElevatorIns());
            if (close == null || closeLeave == null)
            {
                pendingLeaveCloseUp = false;
                return;
            }
            if (closeInteractLockRef != null && closeInteractLockRef(close)) return;
            pendingLeaveCloseUp = false;
            if (closeIsCloseUpRef == null || closeIsCloseUpRef(close))
                closeLeave.Invoke(close, null);
        }

        public static void NotifyHostCall(int floor)
        {
            if (!BuildingState.IsElevatorFloor(floor)) return;
            object ins = ElevatorIns();
            GameObject elev = ElevatorGo();
            if (ins == null || elev == null || ElevatorClose(ins) == null) return;
            if (RawElevating() || HostUnmannedMoving || hostRidePending || HostCallTarget > 0) return;
            if (Mathf.Abs(elev.transform.position.y - BuildingState.ElevatorFloorY(floor)) <= 0.05f) return;
            HostCallTarget = floor;
            hostCallStartedAt = Time.time;
            hostCallArrivedAt = -100f;
        }

        public static bool HostIsElevatorMoving()
        {
            if (RawElevating() || HostUnmannedMoving) return true;
            if (hostRidePending)
            {
                if (Time.time - hostRidePendingAt < 3f) return true;
                hostRidePending = false;
            }
            object ins = ElevatorIns();
            GameObject elev = ElevatorGo();
            if (elev != null && DOTween.IsTweening(elev.transform)) return true;
            if (HostCallTarget > 0)
            {
                float now = Time.time;
                bool atTarget = elev != null && Mathf.Abs(elev.transform.position.y - BuildingState.ElevatorFloorY(HostCallTarget)) <= 0.05f;
                if (!atTarget)
                {
                    // DOTween.IsTweening(elev.transform) was already false above: allow 1 s for startup, then assume the call tween died.
                    hostCallArrivedAt = -100f;
                    if (now - hostCallStartedAt < 1f) return true;
                    HostCallTarget = -1;
                }
                else
                {
                    // CallElevator waits 0.8 s after DOMoveY finishes before re-enabling myDoor and calling OpenMyDoor.
                    if (hostCallArrivedAt < 0f) hostCallArrivedAt = now;
                    float sinceArrived = now - hostCallArrivedAt;
                    GameObject door = ElevatorDoorGo(ins);
                    if (sinceArrived < 0.9f || (door != null && !door.activeSelf && sinceArrived < 3f)) return true;
                    HostCallTarget = -1;
                    hostCallArrivedAt = -100f;
                }
            }
            return false;
        }

        static void AbortHostRide()
        {
            Action a = abortHostRide;
            abortHostRide = null;
            if (a != null)
            {
                try { a(); }
                catch (Exception e) { MpLog.Warn("elevator: could not finish the host ride cleanly: " + e.Message); }
            }
            if (guardRideTween != null)
            {
                try { if (guardRideTween.IsActive()) guardRideTween.Kill(); }
                catch (Exception e) { MpLog.Warn("elevator: could not stop the guard ride: " + e.Message); }
                guardRideTween = null;
            }
        }

        static void ClearAbort(Action mine)
        {
            if (mine != null && abortHostRide == mine) abortHostRide = null;
        }

        static void ReleaseElevatorHook(InteractionHook oldHook, object curElev)
        {
            if (oldHook != null) oldHook.ForceLock = false;
            object cl = ElevatorClose(curElev);
            var curHook = cl != null && closeHookGet != null ? closeHookGet.Invoke(cl, null) as InteractionHook : null;
            if (curHook != null) curHook.ForceLock = false;
        }

        /// <summary>
        /// Host (or a guard on a pre-1.17 host): runs a normal local elevator ride without WTTG2+'s 1-in-100 death roll
        /// (plus-plan Q3, R161).
        /// </summary>
        public static bool HostStartSafeLocalRide(int to)
        {
            object ins = ElevatorIns();
            if (ins == null) return false;
            object close = ElevatorClose(ins);
            if (close == null) return false; // non-Casual modes have no interactive panel or hallway references
            int from = ElevatorFloor();
            if (!BuildingState.IsElevatorFloor(to) || to == from || HostIsElevatorMoving() || GameManager.TimeSlinger == null)
            {
                LeaveElevatorCloseUp();
                return false;
            }
            hostLastRideTarget = to;
            hostRidePending = true;
            hostRidePendingAt = Time.time;
            int gen = worldGen;
            var hook = closeHookGet != null ? closeHookGet.Invoke(close, null) as InteractionHook : null;
            if (hook != null) hook.ForceLock = true;
            Action abort = null;
            abort = () =>
            {
                hostRidePending = false;
                ReleaseElevatorHook(hook, ElevatorIns());
            };
            abortHostRide = abort;
            try
            {
                LeaveElevatorCloseUp();
                PlaySnd(sndStart, 1f);
            }
            catch (Exception e)
            {
                // Runs inside the elevator button's Harmony prefix: log here instead of throwing into the game's handler.
                ClearAbort(abort);
                abort();
                LogCallbackError("safe ride start", e);
                return false;
            }
            GameManager.TimeSlinger.FireTimer(1.25f, () =>
            {
                if (gen != worldGen) return;
                // From here the game's own sequence (or the release below) owns the hook.
                ClearAbort(abort);
                hostRidePending = false;
                object cur = ElevatorIns();
                GameObject cab = ElevatorGo();
                bool inCabin = cab != null && roamController.Ins != null
                    && BuildingState.IsInsideElevator(V(roamController.Ins.transform.position), cab.transform.position.y);
                if (cur == null || cab == null || !inCabin || !HostCanRideAlong(cur))
                {
                    ReleaseElevatorHook(hook, cur);
                    return;
                }
                try
                {
                    elevStartSeq.Invoke(cur, new object[] { from, to });
                }
                catch (Exception e)
                {
                    ReleaseElevatorHook(hook, cur);
                    LogCallbackError("safe ride", e);
                }
            });
            return true;
        }

        /// <summary>
        /// Host (Guard mode): calls the elevator from outside via WTTG2+'s own CallElevator. Returns a refusal when the
        /// host's live elevator moved on since the validator's snapshot, so the guard is told instead of silently ignored.
        /// </summary>
        public static Core.Rules.RequestVerdict HostCallElevator(int floor)
        {
            object ins = ElevatorIns();
            if (ins == null || elevCall == null || ElevatorClose(ins) == null) throw new InvalidOperationException("elevator is not interactive");
            if (HostIsElevatorMoving()) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "the elevator is moving");
            if (ElevatorFloor() == floor) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.AlreadyDone, "already on floor " + floor);
            if (HostUsingElevator(ins, ElevatorGo()))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "the hacker is in the elevator");
            NotifyHostCall(floor);
            try
            {
                elevCall.Invoke(ins, new object[] { floor });
            }
            catch
            {
                HostCallTarget = -1;
                hostCallStartedAt = -100f;
                hostCallArrivedAt = -100f;
                throw;
            }
            return Core.Rules.RequestVerdict.Ok();
        }

        /// <summary>
        /// Host (Guard mode): the guard pressed a floor button inside the cabin. Refuses whenever the hacker stands in the
        /// cabin (matching <see cref="HostCallElevator"/>, R162) so a guard ride never pulls or locks a hacker who did not
        /// ask to ride; otherwise moves the cabin smoothly without grabbing the host's player.
        /// </summary>
        public static Core.Rules.RequestVerdict HostGuardRideElevator(int to)
        {
            object ins = ElevatorIns();
            GameObject elev = ElevatorGo();
            if (ins == null || elev == null || ElevatorClose(ins) == null) throw new InvalidOperationException("elevator is not interactive");
            int from = ElevatorFloor();
            if (!BuildingState.IsElevatorFloor(to)) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.UnknownTarget, "floor " + to);
            if (HostIsElevatorMoving()) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "the elevator is moving");
            if (to == from) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.AlreadyDone, "already on floor " + to);
            if (GameManager.TimeSlinger == null) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Failed, "no timer");
            if (HostUsingElevator(ins, elev))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "the hacker is in the elevator");

            HostUnmannedMoving = true;
            HostUnmannedTarget = to;
            hostLastRideTarget = to;
            int gen = worldGen;
            object close = ElevatorClose(ins);
            InteractionHook hook = close != null && closeHookGet != null ? closeHookGet.Invoke(close, null) as InteractionHook : null;
            if (hook != null) hook.ForceLock = true;
            Action abort = null;
            abort = () =>
            {
                ReleaseElevatorHook(hook, ElevatorIns());
                HostUnmannedMoving = false;
            };
            abortHostRide = abort;
            try
            {
                PlaySndAtCabin(elev, sndStart, 1f);
                GameManager.TimeSlinger.FireTimer(1.25f, () =>
                {
                    if (gen != worldGen) return;
                    ClearAbort(abort);
                    object cur = ElevatorIns();
                    GameObject cab = ElevatorGo();
                    if (cur == null || cab == null)
                    {
                        ReleaseElevatorHook(hook, cur);
                        HostUnmannedMoving = false;
                        return;
                    }
                    if (HostUsingElevator(cur, cab))
                    {
                        // Never pull a hacker who did not initiate the ride (R162).
                        ReleaseElevatorHook(hook, cur);
                        HostUnmannedMoving = false;
                        MpLog.Info("elevator: cancelled guard ride to floor " + to + " (hacker using elevator)");
                        return;
                    }
                    try
                    {
                        if (elevCloseDoor != null) elevCloseDoor.Invoke(cur, null);
                        GameObject oldImp = ImpostorDoor(cur, from);
                        GameObject newImp = ImpostorDoor(cur, to);
                        float targetY = BuildingState.ElevatorFloorY(to);
                        MoveCloseToFloor(cur, to);
                        // Unlike StartElevatorSequence, hallways stay visible to the host during an unmanned ride:
                        // seal the departure floor once the cabin door shuts and keep the destination floor sealed until arrival.
                        if (GameManager.TimeSlinger != null)
                        {
                            GameManager.TimeSlinger.FireTimer(0.25f, () =>
                            {
                                if (gen != worldGen) return;
                                if (HostUnmannedMoving && oldImp != null) oldImp.SetActive(true);
                            });
                        }
                        else if (oldImp != null) oldImp.SetActive(true);
                        float duration = Mathf.Max(0.2f, Mathf.Abs(targetY - cab.transform.position.y) / 1.7f);
                        bool arrived = false, finished = false;
                        Action arrive = () =>
                        {
                            if (arrived) return;
                            arrived = true;
                            object cArr = ElevatorIns();
                            if (cArr != null && elevFloorRef != null) elevFloorRef(cArr) = to;
                            if (oldImp != null) oldImp.SetActive(true);
                            if (newImp != null) newImp.SetActive(false);
                        };
                        Action<bool> finish = ding =>
                        {
                            if (finished) return;
                            finished = true;
                            ClearAbort(abort);
                            guardRideTween = null;
                            object c2 = ElevatorIns();
                            try
                            {
                                if (c2 != null && elevOpenDoor != null) elevOpenDoor.Invoke(c2, null);
                                if (ding) PlaySndAtCabin(ElevatorGo(), sndDing);
                            }
                            finally
                            {
                                ReleaseElevatorHook(hook, c2);
                                HostUnmannedMoving = false;
                            }
                        };
                        // Session or world ends mid-ride: stop only this tween, put the cabin on its target floor and open it.
                        abort = () =>
                        {
                            Tween t = guardRideTween;
                            guardRideTween = null;
                            if (t != null && t.IsActive()) t.Kill();
                            GameObject c = ElevatorGo();
                            if (c != null && !arrived)
                            {
                                Vector3 p = c.transform.position;
                                c.transform.position = new Vector3(p.x, targetY, p.z);
                            }
                            try { arrive(); }
                            finally { finish(false); }
                        };
                        abortHostRide = abort;
                        guardRideTween = cab.transform.DOMoveY(targetY, duration).SetEase(Ease.InOutQuad).OnComplete(() =>
                        {
                            if (gen != worldGen) return;
                            guardRideTween = null;
                            try
                            {
                                arrive();
                                if (GameManager.TimeSlinger != null)
                                    GameManager.TimeSlinger.FireTimer(0.8f, () =>
                                    {
                                        if (gen != worldGen) return;
                                        try { finish(true); }
                                        catch (Exception e) { LogCallbackError("guard ride arrival", e); }
                                    });
                                else finish(true);
                            }
                            catch (Exception e)
                            {
                                try { finish(false); }
                                catch (Exception e2) { LogCallbackError("guard ride arrival cleanup", e2); }
                                LogCallbackError("guard ride arrival", e);
                            }
                        });
                    }
                    catch (Exception e)
                    {
                        // Inside the game's timer: clean up and log, never throw into TimeSlinger.
                        ClearAbort(abort);
                        ReleaseElevatorHook(hook, ElevatorIns());
                        HostUnmannedMoving = false;
                        LogCallbackError("guard ride", e);
                    }
                });
            }
            catch
            {
                ClearAbort(abort);
                ReleaseElevatorHook(hook, ElevatorIns());
                HostUnmannedMoving = false;
                throw;
            }
            return Core.Rules.RequestVerdict.Ok();
        }

        /// <summary>Timer, tween and prefix callbacks log instead of throwing into the game's own loops.</summary>
        static void LogCallbackError(string what, Exception e)
        {
            MpLog.Warn("elevator: " + what + " failed: " + e);
        }

        static GameObject ImpostorDoor(object ins, int floor)
        {
            if (ins == null || elevImpostorRefs == null) return null;
            int idx = BuildingState.ElevatorFloorIndex(floor);
            if (idx < 0 || idx >= elevImpostorRefs.Length || elevImpostorRefs[idx] == null) return null;
            return elevImpostorRefs[idx](ins);
        }

        static void MoveCloseToFloor(object ins, int floor)
        {
            object close = ElevatorClose(ins);
            if (close == null) return;
            float y = BuildingState.ElevatorFloorY(floor) + 0.022f;
            var hook = closeHookGet != null ? closeHookGet.Invoke(close, null) as InteractionHook : null;
            if (hook != null) hook.transform.position = new Vector3(-27.351f, y, -7f);
            if (closeSetCam != null) closeSetCam.Invoke(close, new object[] { new Vector3(-27.26f, y, -6.5f) });
        }

        // ---- Keypad helpers

        static object KeypadIns() { EnsureBound(); return LiveObj(kpIns != null ? kpIns.GetValue(null) : null); }
        public static bool KeypadOwned() { EnsureBound(); return kpOwnedGet != null && kpOwnedGet(); }
        /// <summary>WTTG2+'s KeypadManager.Locked (true while doorLocked OR inside the post-code-change grace window).</summary>
        public static bool KeypadLocked() { EnsureBound(); return kpLockedGet != null ? kpLockedGet() : KeypadDoorLocked(); }
        public static int KeypadCode() { object ins = KeypadIns(); return ins != null && kpCodeRef != null ? kpCodeRef(ins) : -1; }
        public static bool KeypadDoorLocked() { object ins = KeypadIns(); return ins != null && kpDoorLockedRef != null && kpDoorLockedRef(ins); }
        public static string KeypadCombo() { object ins = KeypadIns(); return ins != null && kpComboRef != null ? kpComboRef(ins) ?? "" : ""; }
        public static void ClearKeypadCombo() { object ins = KeypadIns(); if (ins != null && kpComboRef != null) kpComboRef(ins) = ""; }

        /// <summary>Guest: restores the keypad's UNLOCKED display after a refused KeypadLock request.</summary>
        public static void ResetKeypadDisplay()
        {
            object ins = KeypadIns();
            if (ins == null || KeypadDoorLocked() || kpLookup == null || kpLookupUnlock == null) return;
            object lookup = LiveObj(kpLookup.GetValue(ins));
            if (lookup != null) kpLookupUnlock.Invoke(lookup, null);
        }

        /// <summary>
        /// Host (Guard mode): locks the keypad via DevTriggerAction(true) after live checks so a main door opened in the
        /// same frame (or an already-locked keypad) is refused cleanly instead of locking an open door.
        /// </summary>
        public static Core.Rules.RequestVerdict HostLockKeypad()
        {
            object ins = KeypadIns();
            if (ins == null || kpDevTrigger == null) throw new InvalidOperationException("no keypad");
            if (!KeypadOwned()) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.UnknownTarget, "keypad");
            if (KeypadDoorLocked()) return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.AlreadyDone, "already locked");
            if (LookUp.Doors != null && LookUp.Doors.MainDoor != null && WorldObjects.IsOpen(LookUp.Doors.MainDoor))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.DoorOpen, null);
            kpDevTrigger.Invoke(ins, new object[] { true });
            return Core.Rules.RequestVerdict.Ok();
        }

        /// <summary>
        /// Host (Guard mode): where the object a WTTG2+ guard request acts on stands, for the validator's reach check
        /// (the floor's call button, the keypad, the router). False when it is not found or the action has no fixed object.
        /// </summary>
        const float ElevCallRescanInterval = 1f;
        static float elevCallScanAt = -100f;

        public static bool HostTargetPos(Core.Rules.RemoteAction action, int light, bool hasGuardHead, Vec3 guardHead, out Vec3 pos)
        {
            pos = default(Vec3);
            if (!GameCompat.Plus) return false;
            EnsureBound();
            Component c = null;
            switch (action)
            {
                case Core.Rules.RemoteAction.ElevatorCall:
                    if (callType == null || callFloorRef == null) return false;
                    // Checked before any rescan: a bad floor from a modified guest must not cost a full scene scan.
                    if (!BuildingState.IsElevatorFloor(light)) return false;
                    List<Component> buttons;
                    bool hasLive = elevCallButtons.TryGetValue(light, out buttons) && HasLiveComponent(buttons);
                    if (!hasLive && Time.realtimeSinceStartup - elevCallScanAt >= ElevCallRescanInterval)
                    {
                        elevCallScanAt = Time.realtimeSinceStartup;
                        elevCallButtons.Clear();
                        foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(callType))
                        {
                            Component b = o as Component;
                            if (b == null || b.gameObject.hideFlags != HideFlags.None || !b.gameObject.scene.IsValid() || !b.gameObject.scene.isLoaded) continue;
                            int floor = callFloorRef(b);
                            if (!BuildingState.IsElevatorFloor(floor)) continue;
                            List<Component> list;
                            if (!elevCallButtons.TryGetValue(floor, out list)) elevCallButtons[floor] = list = new List<Component>(2);
                            list.Add(b);
                        }
                        elevCallButtons.TryGetValue(light, out buttons);
                    }
                    c = NearestCallButton(buttons, hasGuardHead, guardHead);
                    break;
                case Core.Rules.RemoteAction.KeypadLock:
                {
                    object ins = KeypadIns();
                    c = ins != null && kpLookup != null ? LiveObj(kpLookup.GetValue(ins)) as Component : null;
                    break;
                }
                case Core.Rules.RemoteAction.RouterToggle:
                case Core.Rules.RemoteAction.RouterRestart:
                    c = RouterIns() as Component;
                    break;
            }
            if (c == null) return false;
            pos = V(c.transform.position);
            return true;
        }

        static bool HasLiveComponent(List<Component> list)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null) return true;
            return false;
        }

        static Component NearestCallButton(List<Component> list, bool hasGuardHead, Vec3 guardHead)
        {
            if (list == null) return null;
            Component best = null;
            float bestDistSq = float.PositiveInfinity;
            for (int i = 0; i < list.Count; i++)
            {
                Component b = list[i];
                if (b == null) continue;
                if (!hasGuardHead) return b;
                Vector3 bp = b.transform.position;
                float dx = bp.x - guardHead.X;
                float dy = bp.y - guardHead.Y;
                float dz = bp.z - guardHead.Z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (best == null || d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    best = b;
                }
            }
            return best;
        }

        // ---- Router / Sulphur / Tarot singleton helpers

        static object RouterIns() { EnsureBound(); return LiveObj(routerIns != null ? routerIns.GetValue(null) : null); }
        static object SulphurPkgIns() { EnsureBound(); return LiveObj(sulphurPkgIns != null ? sulphurPkgIns.GetValue(null) : null); }
        public static int SulphurCount() { EnsureBound(); return sulphurAmountRef != null ? sulphurAmountRef() : 0; }
        static object TarotIns() { EnsureBound(); return LiveObj(tarotIns != null ? tarotIns.GetValue(null) : null); }
        static object TarotAnimIns() { EnsureBound(); return LiveObj(tarotAnimIns != null ? tarotAnimIns.GetValue(null) : null); }

        public static void HostRouterToggle()
        {
            object ins = RouterIns();
            if (ins == null || routerLeft == null) throw new InvalidOperationException("no router");
            routerLeft.Invoke(ins, null);
        }

        public static void HostRouterRestart()
        {
            object ins = RouterIns();
            if (ins == null || routerRight == null) throw new InvalidOperationException("no router");
            routerRight.Invoke(ins, null);
        }

        // ---- Remote VPN helpers

        public static RemoteVPNManager VpnManager { get { return GameManager.ManagerSlinger != null ? GameManager.ManagerSlinger.RemoteVPNManager : null; } }

        public static List<RemoteVPNObject> OwnedVpns()
        {
            EnsureBound();
            RemoteVPNManager m = VpnManager;
            return m != null && vpnOwnedListRef != null ? vpnOwnedListRef(m) : null;
        }

        public static RemoteVPNObject CarriedVpn()
        {
            EnsureBound();
            RemoteVPNManager m = VpnManager;
            return m != null && vpnCurrentRef != null ? vpnCurrentRef(m) : null;
        }

        public static int VpnSlotOf(RemoteVPNObject vpn)
        {
            List<RemoteVPNObject> l = OwnedVpns();
            return l != null && vpn != null ? l.IndexOf(vpn) : -1;
        }

        static bool VpnPlaced(RemoteVPNObject vpn) { return vpn != null && vpn.Placed; }
        static byte VpnLevel(RemoteVPNObject vpn) { return vpn != null && vpnLevelRef != null ? (byte)Mathf.Clamp(vpnLevelRef(vpn), 1, 3) : (byte)1; }
        static bool VpnMeshShown(RemoteVPNObject vpn)
        {
            MeshRenderer mr = vpn != null && vpnMeshRef != null ? vpnMeshRef(vpn) : null;
            return mr != null && mr.enabled;
        }

        static void DetachFromVpnVolumes(RemoteVPNObject vpn)
        {
            if (vpn == null || vpnVolClear == null || GameManager.WorldManager == null || GameManager.WorldManager.CurrentVPNVolumes == null) return;
            List<VPNVolume> vols = GameManager.WorldManager.CurrentVPNVolumes;
            for (int i = 0; i < vols.Count; i++)
            {
                VPNVolume vol = vols[i];
                if (vol == null) continue;
                List<RemoteVPNObject> list = vpnVolListRef != null ? vpnVolListRef(vol) : null;
                if (list == null || list.Contains(vpn)) vpnVolClear.Invoke(vol, new object[] { vpn });
            }
        }

        static void RemoveVpnHashFromData(Vector3 pos)
        {
            RemoteVPNManager m = VpnManager;
            RemoteVPNManagerData d = m != null && vpnDataRef != null ? vpnDataRef(m) : null;
            if (d != null && d.CurrentlyPlacedRemoteVPNs != null)
                d.CurrentlyPlacedRemoteVPNs.Remove(pos.GetHashCode());
        }

        static void HideVpn(RemoteVPNObject vpn)
        {
            if (vpn == null) return;
            DetachFromVpnVolumes(vpn);
            RemoveVpnHashFromData(vpn.transform.position);
            if (vpnPlacedSet != null) vpnPlacedSet.Invoke(vpn, new object[] { false });
            MeshRenderer mr = vpnMeshRef != null ? vpnMeshRef(vpn) : null;
            if (mr != null) mr.enabled = false;
            InteractionHook hook = vpnHookRef != null ? vpnHookRef(vpn) : null;
            if (hook != null) hook.ForceLock = true;
        }

        /// <summary>
        /// Round-trips a world position through <paramref name="vpn"/>'s parent so its hash matches
        /// <c>vpn.transform.position.GetHashCode()</c> after Unity stores it as <c>localPosition</c>.
        /// </summary>
        static Vector3 RoundTripVpnPos(RemoteVPNObject vpn, Vector3 worldPos)
        {
            return vpn != null && vpn.transform.parent != null
                ? vpn.transform.parent.TransformPoint(vpn.transform.parent.InverseTransformPoint(worldPos))
                : worldPos;
        }

        /// <summary>Places a remote VPN (matching <see cref="Modes.Guard.GuardObjects.SetPlaced"/>: restores mesh and hook after <see cref="HideVpn"/>).</summary>
        static void SetVpnPlaced(RemoteVPNObject vpn, Vec3 pos, Vec3 rot)
        {
            if (vpn == null) return;
            if (VpnPlaced(vpn)) RemoveVpnHashFromData(vpn.transform.position);
            vpn.SetPlaceMe(SerTrans.Convert(U(pos), U(rot)));
            MeshRenderer mr = vpnMeshRef != null ? vpnMeshRef(vpn) : null;
            if (mr != null) mr.enabled = true;
            InteractionHook hook = vpnHookRef != null ? vpnHookRef(vpn) : null;
            if (hook != null) hook.ForceLock = false;
        }

        public static void SendVpnHome(RemoteVPNObject vpn)
        {
            if (vpn == null) return;
            DetachFromVpnVolumes(vpn);
            RemoveVpnHashFromData(vpn.transform.position);
            vpn.SpawnMe(vpn.SpawnLocation, vpn.SpawnRotation);
        }

        public static Core.Rules.RequestVerdict HostTakeVpn(int slot, RemoteVPNObject guardVpn, out RemoteVPNObject taken)
        {
            taken = null;
            List<RemoteVPNObject> list = OwnedVpns();
            if (list == null || slot < 0 || slot >= list.Count || list[slot] == null || !list[slot].gameObject.activeSelf)
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.UnknownTarget, "remote VPN " + slot);
            RemoteVPNObject vpn = list[slot];
            if (vpn == guardVpn || CarriedVpn() == vpn || (!VpnPlaced(vpn) && !VpnMeshShown(vpn)))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Taken, null);
            if (guardVpn != null)
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "you already carry one");
            RemoteVPNManager m = VpnManager;
            if (VpnPlaced(vpn) && m != null)
            {
                RemoteVPNManagerData d = vpnDataRef != null ? vpnDataRef(m) : null;
                if (d != null && d.CurrentlyPlacedRemoteVPNs != null)
                {
                    d.CurrentlyPlacedRemoteVPNs.Remove(vpn.transform.position.GetHashCode());
                    DataManager.Save(d);
                }
                RaiseVpnEvent(vpnReturnedEvt, m, vpn);
            }
            HideVpn(vpn);
            taken = vpn;
            return Core.Rules.RequestVerdict.Ok();
        }

        const float StickyRadius = 0.1f;

        static bool OnStickySurface(Vector3 p)
        {
            Collider[] hits = Physics.OverlapSphere(p, StickyRadius);
            for (int i = 0; i < hits.Length; i++)
                if (hits[i] != null && hits[i].GetComponent<StickySurface>() != null) return true;
            return false;
        }

        static Transform VpnProbe()
        {
            if (vpnProbe == null)
            {
                var go = new GameObject("WTTG2MP VpnProbe") { hideFlags = HideFlags.HideAndDontSave };
                go.SetActive(false);
                vpnProbe = go.transform;
            }
            return vpnProbe;
        }

        public static Core.Rules.RequestVerdict HostPlaceVpn(RemoteVPNObject vpn, Vec3 pos, Vec3 rot)
        {
            if (vpn == null) throw new InvalidOperationException("no carried VPN");
            Vector3 targetPos = U(pos);
            // The game's own placement only puts a VPN where its ray hits a StickySurface collider: the validator only
            // checks reach, so refuse a spot (from a modified guest) that is not on such a surface.
            if (!OnStickySurface(targetPos))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.UnknownTarget, "not a surface a remote VPN sticks to");
            // Also validate against VPNVolume bounds and occupancy (the game refuses placement when GetVPNValues returns 2500).
            if (GameManager.WorldManager == null)
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Failed, "no VPN zones");
            // Round-trip through vpn's parent so the checked key matches vpn.transform.position.GetHashCode() after SetPlaceMe
            // (which the game also uses when saving and removing CurrentlyPlacedRemoteVPNs entries).
            Vector3 placedPos = RoundTripVpnPos(vpn, targetPos);
            Transform probe = VpnProbe();
            probe.position = placedPos;
            if (GameManager.WorldManager.GetVPNValues(probe).Equals(2500f))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.UnknownTarget, "not in a free VPN zone");
            int key = placedPos.GetHashCode();
            RemoteVPNManager m = VpnManager;
            RemoteVPNManagerData d = m != null && vpnDataRef != null ? vpnDataRef(m) : null;
            if (d != null && d.CurrentlyPlacedRemoteVPNs != null && d.CurrentlyPlacedRemoteVPNs.ContainsKey(key))
                return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "another remote VPN is already there");
            List<RemoteVPNObject> owned = OwnedVpns();
            if (owned != null)
            {
                for (int i = 0; i < owned.Count; i++)
                {
                    RemoteVPNObject other = owned[i];
                    if (other != null && other != vpn && VpnPlaced(other) && other.transform.position.GetHashCode() == key)
                        return Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Busy, "another remote VPN is already there");
                }
            }
            SetVpnPlaced(vpn, pos, rot);
            if (m != null)
            {
                if (d != null && d.CurrentlyPlacedRemoteVPNs != null)
                {
                    d.CurrentlyPlacedRemoteVPNs[vpn.transform.position.GetHashCode()] = SerTrans.Convert(vpn.transform.position, vpn.transform.rotation.eulerAngles);
                    DataManager.Save(d);
                }
                RaiseVpnEvent(vpnPlacedEvt, m, vpn);
            }
            return Core.Rules.RequestVerdict.Ok();
        }

        static void RaiseVpnEvent(FieldInfo f, RemoteVPNManager m, RemoteVPNObject vpn)
        {
            var d = f != null ? f.GetValue(m) as Delegate : null;
            if (d != null) d.DynamicInvoke(vpn);
        }

        static void HideGuestVpnUi()
        {
            pendingVpnUiRecover = false;
            if (LookUp.PlayerUI != null && LookUp.PlayerUI.RemoteVPNIcon != null)
                UIInventoryManager.HideRemoteVPN();
            RemoteVPNPlacementBehaviour p = UnityEngine.Object.FindObjectOfType<RemoteVPNPlacementBehaviour>();
            MeshRenderer mr = p != null && vpnPreviewMeshRef != null ? vpnPreviewMeshRef(p) : null;
            if (mr != null) mr.enabled = false;
        }

        public static void GuestDropCarriedVpn()
        {
            pendingVpnUiRecover = false;
            if (!GameCompat.Plus) return;
            EnsureBound();
            RemoteVPNManager m = VpnManager;
            bool carrying = m != null && CarriedVpn() != null;
            if (!carrying && StateManager.PlayerState != PLAYER_STATE.REMOTE_VPN_PLACEMENT) return;
            if (m != null && vpnCurrentRef != null) vpnCurrentRef(m) = null;
            if (StateManager.PlayerState == PLAYER_STATE.REMOTE_VPN_PLACEMENT) StateManager.PlayerState = PLAYER_STATE.ROAMING;
            HideGuestVpnUi();
        }

        /// <summary>
        /// Schedules restoration of the guard's VPN preview mesh for the next frame: on a synchronous send failure inside
        /// <c>PlaceMe</c>, <c>RemoteVPNPlacementBehaviour.placeRemoteVPN</c> disables the preview mesh right after
        /// <c>PlaceMe</c> returns, so deferring by one frame keeps the preview visible.
        /// </summary>
        public static void GuestStillCarriesVpn()
        {
            if (CarriedVpn() == null) return;
            if (LookUp.PlayerUI != null && LookUp.PlayerUI.RemoteVPNIcon != null)
                UIInventoryManager.ShowRemoteVPN();
            pendingVpnUiRecover = true;
            pendingVpnUiRecoverFrame = Time.frameCount;
        }

        static void TickPendingVpnUiRecover()
        {
            if (!pendingVpnUiRecover || Time.frameCount <= pendingVpnUiRecoverFrame) return;
            pendingVpnUiRecover = false;
            if (CarriedVpn() == null) return;
            if (LookUp.PlayerUI != null && LookUp.PlayerUI.RemoteVPNIcon != null)
                UIInventoryManager.ShowRemoteVPN();
            RemoteVPNPlacementBehaviour p = UnityEngine.Object.FindObjectOfType<RemoteVPNPlacementBehaviour>();
            MeshRenderer mr = p != null && vpnPreviewMeshRef != null ? vpnPreviewMeshRef(p) : null;
            if (mr != null) mr.enabled = true;
        }

        // ------------------------------------------------------------------ Host read

        /// <summary>
        /// Re-asserts movement lock while the local player rides via <see cref="HostStartSafeLocalRide"/> /
        /// <c>StartElevatorSequence</c> (a deferred <c>CloseUpTrigger.leaveClose</c> tween calls <c>SetMasterLock(false)</c>).
        /// Shared by host <see cref="Read"/>, Versus <see cref="TickLocalRide"/>, and pre-1.17-host fallback guests.
        /// </summary>
        static void AssertLocalRideLock(object eIns)
        {
            if (RawElevating() && roamController.Ins != null && HostIsRidingElevator(eIns))
                LockControl(roamController.Ins) = true;
        }

        /// <summary>
        /// Versus (each player owns an independent world and skips <see cref="Read"/>): keeps the elevator-ride helpers
        /// needed by <see cref="HostStartSafeLocalRide"/> and <see cref="NotifyHostCall"/> (R161) alive without scanning
        /// or mirroring building state.
        /// </summary>
        public static void TickLocalRide()
        {
            if (!GameCompat.Plus) return;
            EnsureBound();
            // Runs outside any try block of the caller: a failure here must not skip the rest of Plugin.Update.
            try
            {
                TickPendingLeaveCloseUp();
                HostIsElevatorMoving();
                AssertLocalRideLock(ElevatorIns());
            }
            catch (Exception e) { LogApplyError("local ride tick", e, ref tickErrors); }
        }

        static int tickErrors;

        public static void Read(BuildingState s, bool hasGuardHead, Vec3 guardHead, RemoteVPNObject guardVpn)
        {
            EnsureBound();
            if (!GameCompat.Plus) return;
            if (!switchesScanned) ScanScene();
            TickPendingLeaveCloseUp();

            // Elevator
            object eIns = ElevatorIns();
            GameObject elev = ElevatorGo();
            s.ElevatorPresent = eIns != null && elev != null;
            s.ElevatorInteractive = s.ElevatorPresent && ElevatorClose(eIns) != null;
            if (s.ElevatorPresent)
            {
                float y = elev.transform.position.y;
                bool moving = HostIsElevatorMoving();
                // Always derive current floor from cabin Y (WhereIAm jumps to target on departure while ElevatorTargetFloor already holds it).
                s.ElevatorFloor = BuildingState.NearestElevatorFloor(y);
                s.ElevatorY = y;
                s.ElevatorMoving = moving;
                if (!moving && !cabinYMismatchLogged)
                {
                    float expectedY = BuildingState.ElevatorFloorY(s.ElevatorFloor);
                    if (Mathf.Abs(y - expectedY) > 0.1f)
                    {
                        cabinYMismatchLogged = true;
                        MpLog.Warn("elevator: cabin Y " + y.ToString("0.000", CultureInfo.InvariantCulture)
                            + " does not match table for floor " + s.ElevatorFloor
                            + " (" + expectedY.ToString("0.000", CultureInfo.InvariantCulture) + ")");
                    }
                }
                int targetFloor = moving
                    ? (HostUnmannedMoving ? HostUnmannedTarget : HostCallTarget > 0 ? HostCallTarget : hostLastRideTarget)
                    : s.ElevatorFloor;
                s.ElevatorTargetFloor = (byte)(BuildingState.IsElevatorFloor(targetFloor) ? targetFloor : s.ElevatorFloor);
                GameObject door = ElevatorDoorGo(eIns);
                if (door != null)
                {
                    s.ElevatorDoorActive = door.activeSelf;
                    s.ElevatorDoorAngle = WrapAngle(door.transform.localEulerAngles.y);
                }
                else
                {
                    s.ElevatorDoorActive = true;
                    s.ElevatorDoorAngle = 0f;
                }
                Light light = ElevatorLight(elev);
                s.ElevatorLightOn = light != null && light.enabled;

                byte mask = 0;
                for (int i = 0; i < BuildingState.ElevatorFloors.Length; i++)
                {
                    GameObject imp = ImpostorDoor(eIns, BuildingState.ElevatorFloors[i]);
                    if (imp != null && imp.activeSelf) mask |= (byte)(1 << i);
                }
                s.ElevatorImpostorMask = mask;

                ElevatorRider rider = ElevatorRider.None;
                AssertLocalRideLock(eIns);
                if (HostUsingElevator(eIns, elev)) rider |= ElevatorRider.Host;
                if (hasGuardHead && BuildingState.IsInsideElevator(guardHead, y)) rider |= ElevatorRider.Guest;
                s.ElevatorRider = rider;
            }

            // Keypad: KeypadLocked mirrors the physical lock (doorLocked) so the guest keypad UI, guard typing,
            // KeypadLock validation and HackerFeed stay live during WTTG2+'s 10 s post-code-change grace window;
            // KeypadGrace carries that grace window separately (KeypadManager.Locked && !doorLocked, R162).
            s.KeypadOwned = KeypadOwned();
            s.KeypadLocked = s.KeypadOwned && KeypadDoorLocked();
            s.KeypadGrace = s.KeypadOwned && !s.KeypadLocked && KeypadLocked();
            int rawCode = s.KeypadOwned ? KeypadCode() : -1;
            s.KeypadCode = rawCode >= 0 ? Mathf.Clamp(rawCode, 0, BuildingState.MaxKeypadCode) : -1;

            // Killed apartment light switches
            byte killed = 0;
            for (int i = 0; i < aptSwitches.Length; i++)
                if (aptSwitches[i] != null && aptSwitches[i].transform.position.y < -100f) killed |= (byte)(1 << i);
            s.KilledLightsMask = killed;

            // Sulphur
            int rawSulphur = sulphurAmountRef != null ? sulphurAmountRef() : 0;
            if (rawSulphur > BuildingState.MaxSulphur && !sulphurClampLogged)
            {
                sulphurClampLogged = true;
                MpLog.Warn("building: clamping sulphur count " + rawSulphur + " to " + BuildingState.MaxSulphur);
            }
            s.SulphurCount = (byte)Mathf.Clamp(rawSulphur, 0, BuildingState.MaxSulphur);

            // Router
            object rIns = RouterIns();
            s.RouterOwned = rIns != null && routerOwnedRef != null && routerOwnedRef(rIns);
            s.RouterActive = s.RouterOwned && routerActiveRef != null && routerActiveRef(rIns);
            s.RouterSwitch = s.RouterOwned && routerSwitchRef != null ? (byte)Mathf.Clamp(routerSwitchRef(rIns), 0, 4) : (byte)0;
            s.RouterJammed = s.RouterOwned && routerJammedRef != null && routerJammedRef(rIns);
            s.RouterLocked = s.RouterOwned && routerLockedRef != null && routerLockedRef(rIns);

            // Tarot
            s.TarotOwned = tarotOwnedRef != null && tarotOwnedRef();
            s.TarotOnTable = s.TarotOwned && tarotOnTableRef != null && tarotOnTableRef();
            object tAnim = TarotAnimIns();
            var tCards = tAnim != null && tarotCards != null ? tarotCards.GetValue(tAnim) as GameObject[] : null;
            int deckSize = tCards != null && tCards.Length > 0 ? tCards.Length : BuildingState.MaxTarotCards;
            int cur = tarotCurCardRef != null ? tarotCurCardRef() : 0;
            int maxPulled = Math.Min(deckSize, BuildingState.MaxTarotCards);
            s.TarotCardsPulled = s.TarotOnTable ? (byte)Mathf.Clamp(cur, 0, maxPulled) : (byte)0;

            // Hallway camera & strong flashlight
            s.SecCamOwned = camHookBoughtRef != null && camHookBoughtRef();
            s.StrongFlashlightOwned = GameCompat.ProductCount((HARDWARE_PRODUCTS)StrongFlashlightProduct) > 0;

            // Remote VPNs
            s.Vpns.Clear();
            List<RemoteVPNObject> vpns = OwnedVpns();
            RemoteVPNObject hostCarried = CarriedVpn();
            if (vpns != null)
            {
                // Capped by index, not count: the slot is the index and the guest rejects any slot >= MaxVpns.
                for (int i = 0; i < vpns.Count && i < BuildingState.MaxVpns; i++)
                {
                    RemoteVPNObject v = vpns[i];
                    if (v == null) continue;
                    VpnWhere where;
                    if (!v.gameObject.activeSelf) where = VpnWhere.Absent;
                    else if (guardVpn != null && v == guardVpn) where = VpnWhere.Guard;
                    else if (hostCarried != null && v == hostCarried) where = VpnWhere.Hacker;
                    else if (VpnPlaced(v)) where = VpnWhere.Placed;
                    else if (VpnMeshShown(v)) where = VpnWhere.Home;
                    else where = VpnWhere.Hacker;
                    s.Vpns.Add(new VpnInfo
                    {
                        Slot = (byte)i,
                        Level = VpnLevel(v),
                        Where = where,
                        Pos = V(v.transform.position),
                        Rot = V(v.transform.eulerAngles),
                    });
                }
            }
        }

        // ------------------------------------------------------------------ Guest apply

        public static void TickGuestPending(bool guestRiding, bool localRideFallback = false)
        {
            if (!GameCompat.Plus) return;
            EnsureBound();
            // Each step calls game code through reflection outside the caller's try blocks; isolate them so one failure
            // neither skips the others nor the rest of Plugin.Update.
            try { TickPendingLeaveCloseUp(); }
            catch (Exception e) { LogApplyError("close-up leave", e, ref tickErrors); }
            try { if (localRideFallback) AssertLocalRideLock(ElevatorIns()); }
            catch (Exception e) { LogApplyError("local ride lock", e, ref tickErrors); }
            try { TickPendingGuestUnlock(guestRiding); }
            catch (Exception e) { LogApplyError("guest unlock", e, ref tickErrors); }
            try { if (pendingSecCam) TryInstallSecCam(); }
            catch (Exception e) { LogApplyError("seccam install", e, ref tickErrors); }
            try { if (pendingRouterMove) TryMoveRouter(); }
            catch (Exception e) { LogApplyError("router move", e, ref tickErrors); }
            try { if (pendingVpnUiRecover) TickPendingVpnUiRecover(); }
            catch (Exception e) { LogApplyError("vpn ui recover", e, ref tickErrors); }
        }

        static void TickPendingGuestUnlock(bool guestRiding)
        {
            if (!pendingGuestUnlock) return;
            if (guestRiding || roamController.Ins == null)
            {
                pendingGuestUnlock = false;
                return;
            }
            if (GuardControlBlocked() || WTTG2MP.Game.UI.Kit.GameLock.Locked) return;
            pendingGuestUnlock = false;
            if (roamController.Ins.Active) LockControl(roamController.Ins) = false;
        }

        static void LogApplyError(string part, Exception e, ref int errors)
        {
            errors++;
            if (errors <= 5) MpLog.Error("WTTG2+ building mirror (" + part + ") failed: " + (e.InnerException ?? e));
        }

        public static void Apply(BuildingState t, bool full, bool discreteDirty, bool guardMode, ref bool guestRiding, ref int pendingVpnTake, ref int errors)
        {
            EnsureBound();
            if (!GameCompat.Plus || t == null) return;
            if (!switchesScanned) ScanScene();

            try { ApplyElevator(t, full, discreteDirty, guardMode, ref guestRiding); }
            catch (Exception e) { LogApplyError("elevator", e, ref errors); }

            bool reconcile = false;
            if (full || discreteDirty)
            {
                lastGuestReconcileAt = Time.realtimeSinceStartup;
            }
            else if (Time.realtimeSinceStartup - lastGuestReconcileAt >= GuestReconcileInterval)
            {
                lastGuestReconcileAt = Time.realtimeSinceStartup;
                reconcile = true;
            }

            if (full || discreteDirty || reconcile)
            {
                try { ApplyKeypad(t, reconcile); }
                catch (Exception e) { LogApplyError("keypad", e, ref errors); }
                try { ApplySulphur(t); }
                catch (Exception e) { LogApplyError("sulphur", e, ref errors); }
                try { ApplyRouter(t); }
                catch (Exception e) { LogApplyError("router", e, ref errors); }
                try { ApplyKilledLights(t); }
                catch (Exception e) { LogApplyError("killed lights", e, ref errors); }
                try { ApplyTarot(t); }
                catch (Exception e) { LogApplyError("tarot", e, ref errors); }
                try { ApplyStrongFlashlight(t, guardMode); }
                catch (Exception e) { LogApplyError("flashlight", e, ref errors); }
            }
            if (full || discreteDirty)
            {
                try { ApplySecCam(t); }
                catch (Exception e) { LogApplyError("seccam", e, ref errors); }
            }
            if (full || discreteDirty || pendingVpnTake >= 0)
            {
                try { ApplyVpns(t, guardMode, ref pendingVpnTake); }
                catch (Exception e) { LogApplyError("vpns", e, ref errors); }
            }
        }

        static bool GuardControlBlocked()
        {
            if (StateManager.PlayerState == PLAYER_STATE.BUSY) return true;
            if (GameManager.PauseManager != null && GameManager.PauseManager.Paused) return true;
            if (Plugin.Instance != null)
            {
                if (Plugin.Instance.OperatorGuest != null && Plugin.Instance.OperatorGuest.Engaged) return true;
                if (Plugin.Instance.CoopGuest != null && Plugin.Instance.CoopGuest.Life.Status != Core.Rules.GuardStatus.Alive) return true;
            }
            return false;
        }

        static bool IsElevatorCloseUpActive(object close)
        {
            if (close == null) return false;
            bool open = closeIsCloseUpRef != null && closeIsCloseUpRef(close);
            bool locked = closeInteractLockRef != null && closeInteractLockRef(close);
            return open || locked;
        }

        static void ApplyElevator(BuildingState t, bool full, bool discreteDirty, bool guardMode, ref bool guestRiding)
        {
            if (!t.ElevatorPresent)
            {
                EndGuestRide(ref guestRiding);
                ReleaseGuestElevatorCloseLock();
                return;
            }
            object eIns = ElevatorIns();
            GameObject elev = ElevatorGo();
            if (eIns == null || elev == null)
            {
                EndGuestRide(ref guestRiding);
                ReleaseGuestElevatorCloseLock();
                return;
            }
            if (!ReferenceEquals(eIns, lastGuestElevIns))
            {
                lastGuestElevIns = eIns;
                lastGuestElevFloor = -1;
                lastGuestCloseFloor = -1;
                guestCloseLocked = false;
            }

            // Mirror the host's ForceLock on the panel close-up while moving and leave if already in/entering it
            object close = ElevatorClose(eIns);
            if (close != null)
            {
                if (full || t.ElevatorMoving != guestCloseLocked)
                {
                    var hook = closeHookGet != null ? closeHookGet.Invoke(close, null) as InteractionHook : null;
                    if (hook != null)
                    {
                        hook.ForceLock = t.ElevatorMoving;
                        guestCloseLocked = t.ElevatorMoving;
                    }
                }
                if (t.ElevatorMoving && !pendingLeaveCloseUp && IsElevatorCloseUpActive(close))
                    LeaveElevatorCloseUp();
            }

            bool guardAlive = Plugin.Instance == null || Plugin.Instance.CoopGuest == null
                || Plugin.Instance.CoopGuest.Life.Status == Core.Rules.GuardStatus.Alive;
            bool guardInWorld = Plugin.Instance == null || Plugin.Instance.CoopGuest == null
                || Plugin.Instance.CoopGuest.Life.InWorld;
            // If the guard died mid-ride (Down/Respawning), unparent immediately; unlocking remains deferred by GuardControlBlocked().
            // Keep Dying parented while moving so a guard who survives a sequence is not stranded mid-shaft.
            if (guestRiding && !guardInWorld)
            {
                EndGuestRide(ref guestRiding);
                guestRideFromFloor = -1;
            }

            // When the cabin will snap (full snapshot, large jump, or stopped), move it before the inside check and
            // SetParent so both use the same cabin position and a snap never throws a newly parented guard out of the
            // cabin. On a full snapshot (e.g. reconnect) when an unparented guard is standing inside the old cabin,
            // carry them by the cabin's delta so snapping the cabin away does not leave them floating/falling in the shaft.
            Vector3 p = elev.transform.position;
            float diff = Mathf.Abs(t.ElevatorY - p.y);
            bool snapCabin = full || !t.ElevatorMoving || diff > 2.5f;
            if (snapCabin && diff > 1e-5f)
            {
                float oldY = p.y;
                p.y = t.ElevatorY;
                elev.transform.position = p;
                if (full && guardMode && guardAlive && !guestRiding && roamController.Ins != null
                    && BuildingState.IsInsideElevator(V(roamController.Ins.transform.position), oldY))
                {
                    Vector3 gp = roamController.Ins.transform.position;
                    roamController.Ins.transform.position = new Vector3(gp.x, gp.y + (t.ElevatorY - oldY), gp.z);
                }
            }

            // Start riding if the elevator is moving while an Alive local guard stands inside the cabin.
            // Do not gate on GuardControlBlocked() (e.g. PLAYER_STATE.BUSY in the panel close-up or paused) so the guard
            // is never left behind; GuardControlBlocked() still gates unlocking in EndGuestRide / TickPendingGuestUnlock.
            if (guardMode && guardAlive && t.ElevatorMoving && !guestRiding && roamController.Ins != null)
            {
                if (BuildingState.IsInsideElevator(V(roamController.Ins.transform.position), p.y))
                {
                    guestRiding = true;
                    pendingGuestUnlock = false;
                    roamController.Ins.transform.SetParent(elev.transform, true);
                    LockControl(roamController.Ins) = true;
                    PlaySnd(sndStart, 1f);
                    guestRidingStartedFrame = Time.frameCount;
                    guestRideFromFloor = t.ElevatorFloor;
                    MpLog.Info("elevator: guard riding with cabin to floor " + t.ElevatorTargetFloor);
                }
            }

            // Keep movement locked and stay parented while moving (even if GuardControlBlocked becomes true mid-ride;
            // EndGuestRide unparents on stop/disconnect/elevator gone and defers unlock via pendingGuestUnlock).
            if (guestRiding && t.ElevatorMoving && roamController.Ins != null)
                LockControl(roamController.Ins) = true;

            // Smooth cabin step while moving (snaps were already applied above)
            if (!snapCabin)
            {
                float nextY = Mathf.MoveTowards(p.y, t.ElevatorY, Mathf.Max(2.2f, diff * 12f) * Time.deltaTime);
                if (Mathf.Abs(nextY - p.y) > 1e-5f) elev.transform.position = new Vector3(p.x, nextY, p.z);
            }
            if (elevFloorRef != null && (full || lastGuestElevFloor != t.ElevatorFloor))
            {
                if (elevFloorRef(eIns) != t.ElevatorFloor) elevFloorRef(eIns) = t.ElevatorFloor;
                lastGuestElevFloor = t.ElevatorFloor;
            }

            // End riding once the cabin has docked
            if (guestRiding && !t.ElevatorMoving && Time.frameCount > guestRidingStartedFrame)
            {
                EndGuestRide(ref guestRiding);
                // A ride the host cancelled at departure (hacker turned busy in the cabin) never left the floor: no ding.
                if (t.ElevatorFloor != guestRideFromFloor) PlaySnd(sndDing);
                guestRideFromFloor = -1;
            }

            // Cabin door
            GameObject door = ElevatorDoorGo(eIns);
            if (door != null)
            {
                if (door.activeSelf != t.ElevatorDoorActive) door.SetActive(t.ElevatorDoorActive);
                Vector3 ea = door.transform.localEulerAngles;
                float curAngle = WrapAngle(ea.y);
                float nextAngle = full ? t.ElevatorDoorAngle : Mathf.MoveTowardsAngle(curAngle, t.ElevatorDoorAngle, 360f * Time.deltaTime);
                if (Mathf.Abs(Mathf.DeltaAngle(curAngle, nextAngle)) > 1e-4f)
                    door.transform.localEulerAngles = new Vector3(ea.x, nextAngle, ea.z);
            }

            if (full || discreteDirty)
            {
                // Impostor doors on all 6 floors
                for (int i = 0; i < BuildingState.ElevatorFloors.Length; i++)
                {
                    GameObject imp = ImpostorDoor(eIns, BuildingState.ElevatorFloors[i]);
                    bool want = (t.ElevatorImpostorMask & (1 << i)) != 0;
                    if (imp != null && imp.activeSelf != want) imp.SetActive(want);
                }

                // Cabin light
                Light light = ElevatorLight(elev);
                if (light != null && light.enabled != t.ElevatorLightOn) light.enabled = t.ElevatorLightOn;
            }

            // Keep close-up interaction trigger on the docked floor so the guard can click the buttons there
            if (!t.ElevatorMoving && close != null && (full || lastGuestCloseFloor != t.ElevatorFloor))
            {
                MoveCloseToFloor(eIns, t.ElevatorFloor);
                lastGuestCloseFloor = t.ElevatorFloor;
            }
        }

        public static void EndGuestRide(ref bool guestRiding, int snapFloor = -1)
        {
            if (!guestRiding) return;
            guestRiding = false;
            try
            {
                if (roamController.Ins != null)
                {
                    if (snapFloor > 0 && BuildingState.IsElevatorFloor(snapFloor))
                    {
                        GameObject elev = ElevatorGo();
                        if (elev != null && roamController.Ins.transform.parent == elev.transform)
                        {
                            Vector3 p = elev.transform.position;
                            float targetY = BuildingState.ElevatorFloorY(snapFloor);
                            if (Mathf.Abs(targetY - p.y) > 1e-5f)
                                elev.transform.position = new Vector3(p.x, targetY, p.z);
                            object eIns = ElevatorIns();
                            if (eIns != null && elevFloorRef != null) elevFloorRef(eIns) = snapFloor;
                            lastGuestElevFloor = snapFloor;
                        }
                    }
                    if (roamController.Ins.transform.parent != null) roamController.Ins.transform.SetParent(null, true);
                    if (!GuardControlBlocked() && !WTTG2MP.Game.UI.Kit.GameLock.Locked)
                    {
                        if (roamController.Ins.Active) LockControl(roamController.Ins) = false;
                        pendingGuestUnlock = false;
                    }
                    else
                    {
                        pendingGuestUnlock = true;
                    }
                }
            }
            catch (Exception e)
            {
                MpLog.Warn("elevator: could not end guest ride cleanly: " + e.Message);
            }
        }

        const string HiddenKeypadCode = "-----";

        static void ApplyKeypad(BuildingState t, bool reconcileOnly)
        {
            if (!t.KeypadOwned) return;
            if (!KeypadOwned() && kpBuy != null) kpBuy.Invoke(null, null);
            object ins = KeypadIns();
            if (ins == null || !KeypadOwned()) return;
            if (t.KeypadCode >= 0 && kpCodeRef != null && kpCodeRef(ins) != t.KeypadCode)
            {
                kpCodeRef(ins) = t.KeypadCode;
                var num = kpNumpad != null ? kpNumpad.GetValue(ins) as Text : null;
                if (num != null) num.text = t.KeypadCode.ToString("D5", CultureInfo.InvariantCulture);
            }
            else if (t.KeypadCode < 0)
            {
                // Not the guard (R162): the code is hidden, so hide the random one the local BuyKeypad rolled too.
                var num = kpNumpad != null ? kpNumpad.GetValue(ins) as Text : null;
                if (num != null && num.text != HiddenKeypadCode) num.text = HiddenKeypadCode;
            }
            if (kpDoorLockedRef != null && kpDoorLockedRef(ins) != t.KeypadLocked && kpDevTrigger != null)
            {
                if (reconcileOnly && t.KeypadLocked && LookUp.Doors != null && LookUp.Doors.MainDoor != null && WorldObjects.IsOpen(LookUp.Doors.MainDoor))
                    return;
                kpDevTrigger.Invoke(ins, new object[] { t.KeypadLocked });
                if (t.KeypadLocked) ClearKeypadCombo();
            }
        }

        static void ApplyKilledLights(BuildingState t)
        {
            if (t.KilledLightsMask == 0 || lightKill == null) return;
            for (int i = 0; i < aptSwitches.Length; i++)
            {
                if ((t.KilledLightsMask & (1 << i)) == 0) continue;
                if (aptSwitches[i] == null)
                {
                    GameObject go = GameObject.Find("lightSwitch0" + (i + 1));
                    aptSwitches[i] = go != null ? go.GetComponent<LightTrigger>() : null;
                }
                LightTrigger sw = aptSwitches[i];
                if (sw == null || sw.transform.position.y <= -100f) continue;
                lightKill.Invoke(sw, new object[] { AptSwitchLightLoc[i] });
                // KILLLIGHT calls InteractiveLight.TriggerLight() (a toggle); keep the lamp off now and after blackout recovery.
                if (sw.Lights != null)
                {
                    for (int j = 0; j < sw.Lights.Length; j++)
                    {
                        InteractiveLight il = sw.Lights[j];
                        if (il == null) continue;
                        if (!il.SetToOff) il.TriggerLight();
                        if (lightBeforeForceOffRef != null) lightBeforeForceOffRef(il) = true;
                    }
                }
            }
        }

        static void ApplySulphur(BuildingState t)
        {
            if (sulphurAmountRef == null) return;
            bool amountChanged = sulphurAmountRef() != t.SulphurCount;
            if (!amountChanged && lastSulphurVisualCount == t.SulphurCount) return;
            if (amountChanged)
            {
                sulphurAmountRef() = t.SulphurCount;
                lastSulphurVisualCount = -1;
            }
            object pkg = SulphurPkgIns();
            if (pkg != null && sulphurUpdate != null)
            {
                sulphurUpdate.Invoke(pkg, null);
                lastSulphurVisualCount = t.SulphurCount;
            }
        }

        static void ApplyRouter(BuildingState t)
        {
            if (!t.RouterOwned) return;
            object ins = RouterIns();
            if (ins == null) return;
            pendingRouterActive = t.RouterActive;
            pendingRouterSwitch = t.RouterSwitch;
            pendingRouterJammed = t.RouterJammed;
            pendingRouterLocked = t.RouterLocked;
            if (routerOwnedRef != null && !routerOwnedRef(ins) && routerMoveMe != null)
                TryMoveRouter();
            ApplyRouterFields(ins, t.RouterActive, t.RouterSwitch, t.RouterJammed, t.RouterLocked);
        }

        /// <summary>
        /// RouterBehaviour.MoveMe sets Owned before activating AppCreator.RouterDocIcon, so calling it before the icon
        /// exists throws and skips the rest of ApplyRouter. Gate on the icon existing and retry from
        /// <see cref="TickGuestPending"/>, re-applying router fields once MoveMe succeeds.
        /// </summary>
        static void TryMoveRouter()
        {
            pendingRouterMove = false;
            object ins = RouterIns();
            if (ins == null || routerMoveMe == null || (routerOwnedRef != null && routerOwnedRef(ins))) return;
            bool ready = routerDocIconRef != null && LiveObj(routerDocIconRef.GetValue(null)) != null;
            if (!ready)
            {
                pendingRouterMove = true;
                return;
            }
            routerMoveMe.Invoke(ins, new object[] { RouterPos, RouterRot, RouterScale });
            ApplyRouterFields(ins, pendingRouterActive, pendingRouterSwitch, pendingRouterJammed, pendingRouterLocked);
        }

        static void ApplyRouterFields(object ins, bool active, byte sw, bool jammed, bool locked)
        {
            if (routerActiveRef != null && routerActiveRef(ins) != active) routerActiveRef(ins) = active;
            if (routerSwitchRef != null && routerSwitchRef(ins) != sw) routerSwitchRef(ins) = sw;
            if (routerJammedRef != null && routerJammedRef(ins) != jammed) routerJammedRef(ins) = jammed;
            if (routerLockedRef != null && routerLockedRef(ins) != locked) routerLockedRef(ins) = locked;
            var mr = routerMesh != null ? routerMesh.GetValue(ins) as MeshRenderer : null;
            if (mr != null)
            {
                Material mat = RouterMaterial(ins, active, sw, jammed);
                if (mat != null && mr.sharedMaterial != mat) mr.sharedMaterial = mat;
            }
        }

        static Material RouterMaterial(object ins, bool active, byte sw, bool jammed)
        {
            if (!active) return routerMatReset != null ? routerMatReset.GetValue(ins) as Material : null;
            FieldInfo f;
            if (jammed)
            {
                switch (sw)
                {
                    case 1: f = routerMatJ1; break;
                    case 2: f = routerMatJ2; break;
                    case 3: f = routerMatJ3; break;
                    case 4: f = routerMatJ4; break;
                    default: f = routerMatJAll; break;
                }
            }
            else
            {
                switch (sw)
                {
                    case 1: f = routerMatOn; break;
                    case 2: f = routerMatOn2; break;
                    case 3: f = routerMatOn3; break;
                    case 4: f = routerMatOn4; break;
                    default: f = routerMatAll; break;
                }
            }
            return f != null ? f.GetValue(ins) as Material : null;
        }

        static void ApplyTarot(BuildingState t)
        {
            if (!t.TarotOwned) return;
            object ins = TarotIns();
            bool owned = tarotOwnedRef != null && tarotOwnedRef();
            if (!owned && ins != null && tarotMoveMe != null)
                tarotMoveMe.Invoke(ins, new object[] { TarotPos, TarotRot, TarotScale });
            bool onTable = tarotOnTableRef != null && tarotOnTableRef();
            if (owned && t.TarotOnTable && !onTable && ins != null && tarotRefill != null)
                tarotRefill.Invoke(null, null);
            object anim = TarotAnimIns();
            var cards = anim != null && tarotCards != null ? tarotCards.GetValue(anim) as GameObject[] : null;
            if (cards != null)
            {
                if (!ReferenceEquals(tarotScaleOwner, cards))
                {
                    tarotScaleOwner = cards;
                    tarotOrigScales = new Vector3[cards.Length];
                    for (int i = 0; i < cards.Length; i++)
                        tarotOrigScales[i] = cards[i] != null && cards[i].transform.localScale.sqrMagnitude > 1e-4f
                            ? cards[i].transform.localScale : Vector3.one;
                }
                int pulled = t.TarotOnTable ? Mathf.Clamp(t.TarotCardsPulled, 0, cards.Length) : cards.Length;
                for (int i = 0; i < cards.Length; i++)
                {
                    if (cards[i] == null) continue;
                    bool gone = i < pulled;
                    Vector3 orig = tarotOrigScales != null && i < tarotOrigScales.Length ? tarotOrigScales[i] : Vector3.one;
                    if (gone && cards[i].transform.localScale.sqrMagnitude > 1e-4f) cards[i].transform.localScale = Vector3.zero;
                    else if (!gone && (cards[i].transform.localScale - orig).sqrMagnitude > 1e-4f) cards[i].transform.localScale = orig;
                }
                if (tarotCurCardRef != null && tarotCurCardRef() != pulled) tarotCurCardRef() = pulled;
            }
            if (tarotOnTableRef != null && tarotOnTableRef() != t.TarotOnTable) tarotOnTableRef() = t.TarotOnTable;
        }

        static void ApplySecCam(BuildingState t)
        {
            if (!t.SecCamOwned || camHookBoughtRef == null || camHookInstall == null) return;
            if (!camHookBoughtRef()) TryInstallSecCam();
        }

        /// <summary>
        /// InstallCamera sets BoughtCameras before it touches Delfalco and the PC icon, so a throw there would leave the camera
        /// unspawned for good. Install only once both exist; until then retry from <see cref="TickGuestPending"/>.
        /// </summary>
        static void TryInstallSecCam()
        {
            pendingSecCam = false;
            if (camHookBoughtRef == null || camHookInstall == null || camHookBoughtRef()) return;
            bool ready = delfalcoIns != null && LiveObj(delfalcoIns.GetValue(null)) != null
                && secCamIconRef != null && LiveObj(secCamIconRef.GetValue(null)) != null;
            if (!ready)
            {
                pendingSecCam = true;
                return;
            }
            camHookInstall.Invoke(null, null);
        }

        static void RestoreStrongFlashlight()
        {
            if (boostedFlashlight != null)
            {
                boostedFlashlight.intensity = origFlashlightIntensity;
                boostedFlashlight.range = origFlashlightRange;
            }
            boostedFlashlight = null;
        }

        static void ApplyStrongFlashlight(BuildingState t, bool guardMode)
        {
            if (Plugin.Instance != null && Plugin.Instance.Ghosts != null)
                Plugin.Instance.Ghosts.PeerStrongFlashlight = t.StrongFlashlightOwned;
            if (!guardMode || !t.StrongFlashlightOwned)
            {
                RestoreStrongFlashlight();
                return;
            }
            if (FlashLightBehaviour.Ins == null || flashLightGet == null) return;
            var l = flashLightGet.GetValue(FlashLightBehaviour.Ins, null) as Light;
            if (l == null) return;
            if (boostedFlashlight != l)
            {
                RestoreStrongFlashlight();
                if (l.range >= 45f) return;
                boostedFlashlight = l;
                origFlashlightIntensity = l.intensity;
                origFlashlightRange = l.range;
            }
            l.intensity = 0.6f;
            l.range = 50f;
        }

        static bool GuardCanEnterVpnPlacement()
        {
            if (StateManager.PlayerState != PLAYER_STATE.ROAMING) return false;
            if (GuardControlBlocked()) return false;
            if (roamController.Ins == null || !roamController.Ins.Active || LockControl(roamController.Ins)) return false;
            if (Modes.Guard.GuardObjects.CarriedSensor() != null) return false;
            return true;
        }

        static void ApplyVpns(BuildingState t, bool guardMode, ref int pendingVpnTake)
        {
            List<RemoteVPNObject> list = OwnedVpns();
            if (list == null) return;
            RemoteVPNObject carried = CarriedVpn();
            int guestCarries = carried != null ? list.IndexOf(carried) : -1;
            if (guestCarries >= 0 && pendingVpnTake == guestCarries) pendingVpnTake = -1;

            foreach (VpnInfo v in t.Vpns)
            {
                int slot = v.Slot;
                if (slot < 0 || slot >= list.Count || list[slot] == null) continue;
                RemoteVPNObject obj = list[slot];
                if (v.Where == VpnWhere.Absent)
                {
                    if (guestCarries == slot) GuestDropCarriedVpn();
                    if (obj.gameObject.activeSelf || VpnPlaced(obj)) HideVpn(obj);
                    if (obj.gameObject.activeSelf) obj.gameObject.SetActive(false);
                    continue;
                }
                bool wasAbsent = !obj.gameObject.activeSelf;
                if (wasAbsent) obj.gameObject.SetActive(true);
                bool isCarried = guestCarries == slot;
                switch (v.Where)
                {
                    case VpnWhere.Home:
                        if (isCarried)
                        {
                            GuestDropCarriedVpn();
                            SendVpnHome(obj);
                        }
                        else if (wasAbsent || VpnPlaced(obj) || !VpnMeshShown(obj)) SendVpnHome(obj);
                        break;
                    case VpnWhere.Placed:
                        if (isCarried)
                        {
                            RemoveVpnHashFromData(RoundTripVpnPos(obj, U(v.Pos)));
                            obj.PlaceMe(U(v.Pos), U(v.Rot));
                            HideGuestVpnUi();
                        }
                        else if (!VpnPlaced(obj) || !VpnMeshShown(obj)
                            || Vec3.Distance(V(obj.transform.position), v.Pos) > BuildingState.SamePlace
                            || !BuildingState.NearVpnAngle(V(obj.transform.eulerAngles), v.Rot))
                        {
                            DetachFromVpnVolumes(obj);
                            SetVpnPlaced(obj, v.Pos, v.Rot);
                        }
                        break;
                    case VpnWhere.Hacker:
                        if (isCarried) GuestDropCarriedVpn();
                        if (VpnPlaced(obj) || VpnMeshShown(obj)) HideVpn(obj);
                        break;
                    case VpnWhere.Guard:
                        if (isCarried) break;
                        if (guardMode && pendingVpnTake == slot && guestCarries < 0 && vpnTake != null)
                        {
                            if (GuardCanEnterVpnPlacement())
                            {
                                pendingVpnTake = -1;
                                vpnTake.Invoke(obj, null);
                            }
                            else if (VpnPlaced(obj) || VpnMeshShown(obj)) HideVpn(obj);
                        }
                        else if (VpnPlaced(obj) || VpnMeshShown(obj)) HideVpn(obj);
                        break;
                }
            }
        }

        static float WrapAngle(float a)
        {
            a %= 360f;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return a;
        }

        static Vec3 V(Vector3 v) { return new Vec3(v.x, v.y, v.z); }
        static Vector3 U(Vec3 v) { return new Vector3(v.X, v.Y, v.Z); }
    }
}
