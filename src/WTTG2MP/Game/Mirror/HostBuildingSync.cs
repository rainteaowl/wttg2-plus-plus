using System;
using WTTG2MP.Core.Interp;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.Session;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Avatar;

namespace WTTG2MP.Game.Mirror
{
    /// <summary>
    /// Host side of the WTTG2+ building mirror (plus-plan P1, protocol 1.17): reads the elevator, keypad, killed lights,
    /// physical WTTG2+ items and remote VPNs every frame and sends <see cref="BuildingStateMsg"/> when they change.
    /// Completely inert on the original game.
    /// </summary>
    internal sealed class HostBuildingSync
    {
        readonly BuildingState state = new BuildingState();
        readonly BuildingState wireState = new BuildingState();
        readonly BuildingStateSender sender = new BuildingStateSender();
        HostSession sendHost;
        Func<IMessage, bool> sendToHost;
        bool wasLive;
        bool wasVersusLive;
        bool readyInThisWorld;
        int readErrors;
        int updateErrors;

        public BuildingState Current { get { return state; } }
        public bool HasWorld { get { return wasLive; } }
        public int StatesSent { get { return sender.Sent; } }

        public void OnGuestReady()
        {
            readyInThisWorld = true;
            sender.RequestFull();
        }

        public void Update(MpSession s, GhostManager ghosts, RemoteVPNObject guardVpn)
        {
            if (!GameCompat.Plus) return;
            try
            {
                UpdateInner(s, ghosts, guardVpn);
            }
            catch (Exception e)
            {
                if (updateErrors++ < 5) MpLog.Error("WTTG2+ building host update failed: " + (e.InnerException ?? e));
            }
        }

        void UpdateInner(MpSession s, GhostManager ghosts, RemoteVPNObject guardVpn)
        {
            bool live = GameBridge.Phase == GamePhase.Live && s.SendsWorld;
            if (!live)
            {
                if (wasLive)
                {
                    wasLive = false;
                    readyInThisWorld = false;
                    sendHost = null;
                    sendToHost = null;
                    state.Reset();
                    sender.Reset();
                    if (ghosts != null) ghosts.PeerStrongFlashlight = false;
                    BuildingObjects.ClearSceneCache();
                }
                bool versusLive = GameBridge.Phase == GamePhase.Live && s.Versus;
                if (versusLive)
                {
                    if (!wasVersusLive)
                    {
                        wasVersusLive = true;
                        BuildingObjects.ClearSceneCache();
                    }
                    BuildingObjects.TickLocalRide();
                }
                else if (wasVersusLive)
                {
                    wasVersusLive = false;
                    BuildingObjects.ClearSceneCache();
                }
                return;
            }
            if (wasVersusLive) wasVersusLive = false;
            if (!wasLive)
            {
                wasLive = true;
                readErrors = 0;
                updateErrors = 0;
                BuildingObjects.ClearSceneCache();
                BuildingObjects.ScanScene();
            }

            try
            {
                Vec3 head = new Vec3();
                bool hasHead = ghosts != null && ghosts.TryPeerHead(out head);
                BuildingObjects.Read(state, hasHead, head, guardVpn);
                if (ghosts != null && (s.Mode == ModeId.Guard || s.Solo)) ghosts.PeerStrongFlashlight = state.StrongFlashlightOwned;
            }
            catch (Exception e)
            {
                if (readErrors++ < 5) MpLog.Warn("building: could not read WTTG2+ building state: " + e.Message);
                return;
            }

            Flush(s);
        }

        /// <summary>Re-reads building state immediately (used by GuardHost between queued requests in the same frame).</summary>
        public void Refresh(GhostManager ghosts, RemoteVPNObject guardVpn)
        {
            if (!GameCompat.Plus || !wasLive) return;
            try
            {
                Vec3 head = new Vec3();
                bool hasHead = ghosts != null && ghosts.TryPeerHead(out head);
                BuildingObjects.Read(state, hasHead, head, guardVpn);
            }
            catch (Exception e)
            {
                if (readErrors++ < 5) MpLog.Warn("building: could not refresh WTTG2+ building state: " + e.Message);
            }
        }

        Func<IMessage, bool> SendDelegate(HostSession host)
        {
            if (!ReferenceEquals(sendHost, host))
            {
                sendHost = host;
                sendToHost = host != null ? (Func<IMessage, bool>)host.Send : null;
            }
            return sendToHost;
        }

        public void Flush(MpSession s)
        {
            if (!GameCompat.Plus || !wasLive || s == null || !s.SendsWorld || !s.Host.HasGuest || !s.Host.GuestReady || !readyInThisWorld) return;
            if (s.Host.GuestProtoMinor < ProtocolInfo.BuildingMinor) return; // a pre-1.17 guest would only drop the frames
            BuildingState toSend = state;
            if (s.Mode != ModeId.Guard)
            {
                // Only Guard mode needs the 5-digit keypad code (R162); blank it for other guests without changing the wire format.
                wireState.CopyFrom(state);
                wireState.KeypadCode = -1;
                toSend = wireState;
            }
            bool wasFull = sender.NeedsFull;
            if (sender.Update(toSend, MpSession.Now, SendDelegate(s.Host)) && wasFull)
                MpLog.Info("sent WTTG2+ building state: " + toSend.Summary());
        }
    }
}
