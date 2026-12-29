using System;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.Rules;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror
{
    /// <summary>
    /// Guest side of the WTTG2+ building mirror (plus-plan P1, protocol 1.17): applies the host's
    /// <see cref="BuildingStateMsg"/> to the guest's world every frame under <see cref="Replay"/>. Completely inert on
    /// the original game.
    /// </summary>
    internal sealed class GuestBuildingMirror
    {
        const double OrphanVpnReturnInterval = 2.0;

        BuildingState target;
        bool targetFull;
        bool discreteDirty;
        bool wasLive;
        bool guestRiding;
        int pendingVpnTake = -1;
        double pendingVpnAt = -100;
        double lastOrphanVpnReturnAt = -100;
        int errors;

        public BuildingState Target { get { return target; } }
        public bool GuestRiding { get { return guestRiding; } }
        public int StatesReceived { get { return received; } }
        public int ApplyErrors { get { return errors; } }
        int received;

        public void SetPendingVpnTake(int slot)
        {
            pendingVpnTake = slot;
            pendingVpnAt = MpSession.Now;
            discreteDirty = true;
        }

        /// <summary>
        /// Re-applies the last host state next frame. Called after the guard's local UI was restored for an unanswered or
        /// refused VPN request: if the host had applied it after all, the carried VPN is dropped again (ApplyVpns).
        /// </summary>
        public void Reapply()
        {
            if (target != null) discreteDirty = true;
        }

        public bool Handle(IMessage msg)
        {
            var b = msg as BuildingStateMsg;
            if (b == null) return false;
            if (b.Full || target == null || !target.DiscreteSameAs(b.State)) discreteDirty = true;
            target = b.State;
            if (b.Full) targetFull = true;
            received++;
            if (b.Full) MpLog.Info("WTTG2+ building state received: " + b.State.Summary());
            return true;
        }

        int DisconnectSnapFloor()
        {
            if (target != null)
            {
                if (BuildingState.IsElevatorFloor(target.ElevatorTargetFloor)) return target.ElevatorTargetFloor;
                if (BuildingState.IsElevatorFloor(target.ElevatorFloor)) return target.ElevatorFloor;
            }
            return -1;
        }

        public void Reset()
        {
            try
            {
                if (wasLive)
                {
                    BuildingObjects.EndGuestRide(ref guestRiding, DisconnectSnapFloor());
                    BuildingObjects.ResetGuestState();
                    BuildingObjects.GuestDropCarriedVpn();
                }
                else
                {
                    BuildingObjects.ResetGuestState();
                }
                if (Plugin.Instance != null && Plugin.Instance.Ghosts != null)
                    Plugin.Instance.Ghosts.PeerStrongFlashlight = false;
            }
            catch (Exception e)
            {
                errors++;
                if (errors <= 5) MpLog.Error("WTTG2+ building mirror reset failed: " + (e.InnerException ?? e));
            }
            target = null;
            targetFull = false;
            discreteDirty = false;
            pendingVpnTake = -1;
            lastOrphanVpnReturnAt = -100;
        }

        public void Update(MpSession s, GuestMirror mirror)
        {
            if (!GameCompat.Plus) return;
            try
            {
                UpdateInner(s, mirror);
            }
            catch (Exception e)
            {
                errors++;
                if (errors <= 5) MpLog.Error("WTTG2+ building mirror update failed: " + (e.InnerException ?? e));
            }
        }

        void UpdateInner(MpSession s, GuestMirror mirror)
        {
            bool live = GameBridge.Phase == GamePhase.Live && mirror.MirrorWorld;
            if (!live)
            {
                if (wasLive)
                {
                    Reset();
                    wasLive = false;
                    BuildingObjects.ClearSceneCache(true);
                }
                return;
            }
            if (!wasLive)
            {
                wasLive = true;
                errors = 0;
                BuildingObjects.ClearSceneCache(true);
                BuildingObjects.ScanScene();
            }
            bool localRideFallback = s.Guest == null || s.Guest.Welcome == null || s.Guest.Welcome.HostProtoMinor < ProtocolInfo.BuildingMinor;
            if (!s.IsGuestActive || s.Guest == null || !s.Guest.IsConnected)
            {
                // Never trap the guest locked inside a moving elevator if the host disconnects mid-ride:
                // snap the cabin to the target floor while still parented before unparenting, and drop stale targets
                // so reconnect waits for the fresh Full sent on Ready.
                BuildingObjects.EndGuestRide(ref guestRiding, DisconnectSnapFloor());
                BuildingObjects.ReleaseGuestElevatorCloseLock();
                BuildingObjects.TickGuestPending(guestRiding, localRideFallback);
                target = null;
                targetFull = false;
                discreteDirty = false;
                pendingVpnTake = -1;
                return;
            }
            if (pendingVpnTake >= 0 && MpSession.Now - pendingVpnAt > 6.0) pendingVpnTake = -1;
            BuildingObjects.TickGuestPending(guestRiding, localRideFallback);
            if (target == null) return;

            bool full = targetFull;
            bool dirty = discreteDirty;
            targetFull = false;
            discreteDirty = false;
            bool guardMode = s.Role == Role.Guest && s.Mode == ModeId.Guard;
            Replay.Begin();
            try
            {
                BuildingObjects.Apply(target, full, dirty, guardMode, ref guestRiding, ref pendingVpnTake, ref errors);
            }
            catch (Exception e)
            {
                errors++;
                if (errors <= 5) MpLog.Error("WTTG2+ building mirror failed: " + (e.InnerException ?? e));
            }
            finally
            {
                Replay.End();
            }

            // Reconcile an orphaned VPN marked as carried by the guard on the host after pendingVpnTake expired or was cleared.
            if (guardMode)
            {
                int hostGuardVpn = target.GuardVpnSlot();
                if (hostGuardVpn >= 0 && pendingVpnTake != hostGuardVpn)
                {
                    int localCarried = BuildingObjects.VpnSlotOf(BuildingObjects.CarriedVpn());
                    if (localCarried != hostGuardVpn && MpSession.Now - lastOrphanVpnReturnAt >= OrphanVpnReturnInterval)
                    {
                        Modes.Guard.GuardGuest guard = Plugin.Instance != null ? Plugin.Instance.GuardGuest : null;
                        if (guard != null && !guard.Tracker.IsOpen(RemoteAction.VpnTake) && !guard.Tracker.IsOpen(RemoteAction.VpnPlace)
                    && !guard.Tracker.IsOpen(RemoteAction.VpnReturn))
                        {
                            lastOrphanVpnReturnAt = MpSession.Now;
                            MpLog.Info("vpn: host shows slot " + hostGuardVpn + " carried by guard without local carry; sending VpnReturn");
                            guard.Request(RemoteAction.VpnReturn, hostGuardVpn);
                        }
                    }
                }
            }
        }
    }
}
