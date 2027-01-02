using System;
using System.Collections.Generic;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.Session;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror.Threats
{
    /// <summary>
    /// Shared adapter contract for each WTTG2+ enemy (plus-plan 4.2):
    /// 1. Guest hold-back (registered in <see cref="HookTargets"/>).
    /// 2. Lifecycle state (Absent / Waiting / Released + timer / Visiting + step / Removed).
    /// 3. Dynamic figures and moving sound sources mirrored through <see cref="ActorRegistry"/> plus non-animation cues.
    /// 4. Host-side polled transition events and stuck-hold backing report for the threat watchdog.
    /// </summary>
    internal interface IPlusEnemyAdapter
    {
        ThreatKind Kind { get; }
        byte EnemyStateValue { get; }
        string Name { get; }

        /// <summary>Clears cached per-world refs and destroys any passive guest puppets/audio hubs.</summary>
        void OnWorldReset();

        /// <summary>Host: reads this enemy's current lifecycle phase and countdown timer.</summary>
        EnemyLifecycleEntry ReadState(ThreatTracker tracker);

        /// <summary>Host: registers this enemy's actor definitions (figures and moving sound hubs) in ActorRegistry.</summary>
        void RegisterHostActors(List<ActorDef> into);

        /// <summary>Host: refreshes dynamic Transform/Animator/Renderer bindings on this enemy's ActorDefs each frame.</summary>
        void RefreshHostActors();

        /// <summary>Host: polls field-based threat transitions regardless of whether a guest is connected.</summary>
        void PollHostEvents();

        /// <summary>Host: resets polled transition state when the host's world leaves Live.</summary>
        void ResetHostEvents();

        /// <summary>Guest: creates and registers inert mirror puppets and spatial audio hubs in ActorRegistry.</summary>
        void RegisterGuestActors(List<ActorDef> into);

        /// <summary>Guest: per-frame tick while mirror world is active (e.g. timed spatial footsteps).</summary>
        void TickGuest(bool hostPaused);

        /// <summary>Guest: stops any active audio owned by this adapter (e.g. on disconnect or world reset).</summary>
        void StopAudio();

        /// <summary>Guest: plays or stops a non-animation audio cue for a ThreatEvent; returns cue label or null.</summary>
        string PlayCue(ThreatPhase phase, ThreatStep step, string detail, bool consoleView);

        /// <summary>Host: returns a short description when this enemy actively backs a mutex/power hold, else null.</summary>
        string Backing();
    }

    /// <summary>
    /// Registry of all WTTG2+ enemy adapters (plus-plan 4.2, P2). Completely inert on the original game; adapters are added
    /// one enemy at a time through P2.
    /// </summary>
    internal static class PlusEnemyRegistry
    {
        static readonly List<IPlusEnemyAdapter> adapters = new List<IPlusEnemyAdapter>();
        static readonly Dictionary<ThreatKind, IPlusEnemyAdapter> byKind = new Dictionary<ThreatKind, IPlusEnemyAdapter>();
        static readonly Dictionary<byte, IPlusEnemyAdapter> byState = new Dictionary<byte, IPlusEnemyAdapter>();
        static bool initialized;

        /// <summary>Host: how often an adapter may search the scene for a figure it has not bound yet (m3: FindObjectOfType is slow).</summary>
        internal const float HostSearchInterval = 0.2f;

        /// <summary>
        /// Host: whether a scene search for an unbound figure may run now. <paramref name="wanted"/> false (the enemy is not
        /// visiting) re-arms the gate, so the first frame of a visit still searches at once and only the wait is throttled.
        /// </summary>
        internal static bool SearchDue(ref float next, bool wanted)
        {
            if (!wanted)
            {
                next = 0f;
                return false;
            }
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < next) return false;
            next = now + HostSearchInterval;
            return true;
        }

        public static IList<IPlusEnemyAdapter> All
        {
            get
            {
                EnsureInit();
                return adapters;
            }
        }

        static void EnsureInit()
        {
            if (initialized) return;
            initialized = true;
            if (!GameCompat.Plus) return;
            Register(new ExecutionerAdapter());
            Register(new KidnapperAdapter());
            Register(new TannerAdapter());
            Register(new BombMakerAdapter());
            Register(new NewNoirAdapter());
            Register(new DelfalcoAdapter());
        }

        static void Register(IPlusEnemyAdapter a)
        {
            adapters.Add(a);
            byKind[a.Kind] = a;
            byState[a.EnemyStateValue] = a;
        }

        public static IPlusEnemyAdapter ByKind(ThreatKind kind)
        {
            EnsureInit();
            IPlusEnemyAdapter a;
            return byKind.TryGetValue(kind, out a) ? a : null;
        }

        public static IPlusEnemyAdapter ByEnemyState(byte enemyState)
        {
            EnsureInit();
            IPlusEnemyAdapter a;
            return byState.TryGetValue(enemyState, out a) ? a : null;
        }

        public static void ResetWorld()
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            Patches.Threats.ExecutionerPatches.OnWorldReset();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].OnWorldReset(); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " reset failed: " + e.Message); }
            }
            try { PhoneLaserMirror.ResetWorld(); }
            catch (Exception e) { MpLog.Warn("plus phone/laser reset failed: " + e.Message); }
            try { GuestSceneEdits.Restore(); }
            catch (Exception e) { MpLog.Warn("plus guest scene restore failed: " + e.Message); }
        }

        public static void RegisterActors(List<ActorDef> into, bool isHost)
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try
                {
                    if (isHost) adapters[i].RegisterHostActors(into);
                    else adapters[i].RegisterGuestActors(into);
                }
                catch (Exception e)
                {
                    MpLog.Warn("plus enemy " + adapters[i].Name + " actor registration failed: " + e.Message);
                }
            }
            try { PhoneLaserMirror.RegisterActors(into, isHost); }
            catch (Exception e) { MpLog.Warn("plus phone/laser actor registration failed: " + e.Message); }
        }

        public static void RefreshHostActors()
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].RefreshHostActors(); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " actor refresh failed: " + e.Message); }
            }
            try { PhoneLaserMirror.RefreshHostActors(); }
            catch (Exception e) { MpLog.Warn("plus phone/laser actor refresh failed: " + e.Message); }
        }

        public static void PollHostEvents()
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].PollHostEvents(); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " event poll failed: " + e.Message); }
            }
        }

        public static void ResetHostEvents()
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].ResetHostEvents(); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " event reset failed: " + e.Message); }
            }
        }

        public static void ReadStates(ThreatTracker tracker, EnemyStates into)
        {
            into.Clear();
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { into.Set(adapters[i].ReadState(tracker)); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " state read failed: " + e.Message); }
            }
        }

        public static void TickGuest(bool hostPaused)
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].TickGuest(hostPaused); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " guest tick failed: " + e.Message); }
            }
            try { PhoneLaserMirror.TickGuest(hostPaused); }
            catch (Exception e) { MpLog.Warn("plus phone/laser guest tick failed: " + e.Message); }
        }

        public static void StopAudio()
        {
            if (!GameCompat.Plus) return;
            EnsureInit();
            for (int i = 0; i < adapters.Count; i++)
            {
                try { adapters[i].StopAudio(); }
                catch (Exception e) { MpLog.Warn("plus enemy " + adapters[i].Name + " stop audio failed: " + e.Message); }
            }
            try { PhoneLaserMirror.StopAudio(); }
            catch (Exception e) { MpLog.Warn("plus phone/laser stop audio failed: " + e.Message); }
        }

        public static string PlayCue(ThreatKind kind, ThreatPhase phase, ThreatStep step, string detail, bool consoleView)
        {
            if (!GameCompat.Plus) return null;
            IPlusEnemyAdapter a = ByKind(kind);
            try
            {
                if (a != null) return a.PlayCue(phase, step, detail, consoleView);
                return PhoneLaserMirror.PlayCue(kind, phase, step, consoleView);
            }
            catch (Exception e)
            {
                MpLog.Warn("plus enemy " + (a != null ? a.Name : "phone/laser") + " cue " + kind + "/" + step + " failed: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Host: the threats whose visit WTTG2+ holds without the enemy mutex, as <see cref="ThreatTracker.KindBit"/> bits
        /// (Delfalco's shown camera trap, Lucas's laser sweep), so the mutex reconcile does not end them (R172).
        /// </summary>
        public static uint ReconcileBacked()
        {
            if (!GameCompat.Plus) return 0u;
            uint bits = 0u;
            try { if (DelfalcoAdapter.CamTrapBacked()) bits |= ThreatTracker.KindBit(ThreatKind.Delfalco); }
            catch (Exception e) { MpLog.Warn("plus enemy Delfalco camera trap check failed: " + e.Message); }
            try { if (PhoneLaserMirror.LaserBacked()) bits |= ThreatTracker.KindBit(ThreatKind.Hitman); }
            catch (Exception e) { MpLog.Warn("plus phone/laser laser check failed: " + e.Message); }
            return bits;
        }

        public static string Backing(byte enemyState)
        {
            if (!GameCompat.Plus) return null;
            IPlusEnemyAdapter a = ByEnemyState(enemyState);
            if (a != null)
            {
                try { return a.Backing(); }
                catch (Exception e)
                {
                    MpLog.Warn("plus enemy " + a.Name + " backing check failed: " + e.Message);
                    return a.Name + " (check failed)"; // a failed check must not release a hold
                }
            }
            try { return PhoneLaserMirror.Backing(enemyState); }
            catch (Exception e)
            {
                MpLog.Warn("plus phone/laser backing check failed: " + e.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// Host side of WTTG2+ enemy lifecycle sync (protocol 1.18): polls every registered <see cref="IPlusEnemyAdapter"/> and
    /// sends <see cref="EnemyStatesMsg"/> to 1.18+ guests (and solo loopback) on phase/step changes and at 1 Hz while timers tick.
    /// Completely inert on the original game.
    /// </summary>
    internal sealed class EnemyStatesHost
    {
        readonly EnemyStates current = new EnemyStates();
        readonly EnemyStatesSender sender = new EnemyStatesSender();
        HostSession sendHost;
        Func<IMessage, bool> sendToHost;
        bool wasLive;
        bool readyInThisWorld;
        int updateErrors;

        public EnemyStates Current { get { return current; } }
        public bool HasWorld { get { return wasLive; } }
        public int StatesSent { get { return sender.Sent; } }

        public void OnGuestReady()
        {
            readyInThisWorld = true;
            sender.RequestFull();
        }

        public void Update(MpSession s, ThreatTracker tracker)
        {
            if (!GameCompat.Plus) return;
            try
            {
                UpdateInner(s, tracker);
            }
            catch (Exception e)
            {
                if (updateErrors++ < 5) MpLog.Error("WTTG2+ enemy states host update failed: " + (e.InnerException ?? e));
            }
        }

        void UpdateInner(MpSession s, ThreatTracker tracker)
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
                    current.Clear();
                    sender.Reset();
                }
                return;
            }
            if (!wasLive)
            {
                wasLive = true;
                updateErrors = 0;
            }
            // m3: read the adapters only for a ready 1.18+ guest, or for the solo console (it shows Current directly)
            bool guestReady = s.Host.HasGuest && s.Host.GuestReady && readyInThisWorld;
            bool sendGuest = guestReady && (s.Solo || ThreatWire.SupportsPlus(s.Host.GuestProtoMinor));
            if (sendGuest || s.Solo) PlusEnemyRegistry.ReadStates(tracker, current);
            if (!sendGuest) return;
            bool wasFull = sender.NeedsFull;
            if (sender.Update(current, MpSession.Now, SendDelegate(s.Host)) && wasFull)
                MpLog.Info("sent WTTG2+ enemy states: " + current.Summary());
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
    }

    /// <summary>
    /// Guest side of WTTG2+ enemy lifecycle sync (protocol 1.18): keeps the host's latest <see cref="EnemyStates"/> snapshot.
    /// Completely inert on the original game.
    /// </summary>
    internal sealed class EnemyStatesGuest
    {
        EnemyStates target;
        int received;
        bool wasLive;

        public EnemyStates Target { get { return target; } }
        public int StatesReceived { get { return received; } }

        public bool Handle(IMessage msg)
        {
            var m = msg as EnemyStatesMsg;
            if (m == null) return false;
            target = m.State;
            received++;
            if (m.Full) MpLog.Info("WTTG2+ enemy states received: " + m.State.Summary());
            return true;
        }

        public void Update(MpSession s, GuestMirror mirror)
        {
            if (!GameCompat.Plus) return;
            bool live = GameBridge.Phase == GamePhase.Live && (s.Solo || mirror.MirrorWorld);
            if (!live)
            {
                if (wasLive || target != null)
                {
                    wasLive = false;
                    Reset();
                }
                return;
            }
            wasLive = true;
            if (!s.Solo && (!s.IsGuestActive || s.Guest == null || !s.Guest.IsConnected))
                Reset();
        }

        public void Reset()
        {
            target = null;
        }
    }
}
