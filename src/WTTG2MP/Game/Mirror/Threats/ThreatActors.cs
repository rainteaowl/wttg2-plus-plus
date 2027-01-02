using System;
using System.Collections.Generic;
using UnityEngine;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Mirror.Threats
{
    /// <summary>
    /// Host side of the threat mirror (plan M4, decision R25): once the guest's world is live (Ready), reads every enemy
    /// actor each frame and sends a full batch first, then the actors that changed (state changes at once, movement at
    /// 10 Hz). Works in every mode; the threat's own logic only ever runs here.
    /// </summary>
    internal sealed class ThreatActorsHost
    {
        const float RescanAfter = 5f;

        readonly ActorRegistry registry = new ActorRegistry();
        readonly ActorSyncSender sender = new ActorSyncSender();
        readonly List<ActorState> states = new List<ActorState>();
        readonly List<ActorState> wireStates = new List<ActorState>();
        bool wasLive;
        bool readyInThisWorld;
        float liveSince;
        bool rescanned;
        ENEMY_STATE lastEnemy;
        uint lastEnemies;

        public ActorRegistry Registry { get { return registry; } }
        public ActorSyncSender Sender { get { return sender; } }
        /// <summary>The actors as read in the last frame (smoke runner).</summary>
        public List<ActorState> States { get { return states; } }

        public void OnGuestReady()
        {
            readyInThisWorld = true;
            sender.RequestFull();
        }

        public ActorState Find(string id)
        {
            foreach (ActorState s in states) if (s.Id == id) return s;
            return null;
        }

        public void Update(MpSession s)
        {
            if (GameBridge.Phase != GamePhase.Live || !s.SendsWorld)
            {
                if (wasLive)
                {
                    wasLive = false;
                    readyInThisWorld = false;
                    registry.Clear();
                    states.Clear();
                    wireStates.Clear();
                    sender.Reset();
                    PlusEnemyRegistry.ResetWorld();
                }
                return;
            }
            if (!wasLive)
            {
                wasLive = true;
                liveSince = Time.realtimeSinceStartup;
                rescanned = false;
                lastEnemy = GameCompat.EnemyState;
                lastEnemies = GameCompat.Enemies;
                registry.Scan(true, true);
                MpLog.Info("enemy actors: " + registry.Count + " (" + registry.Describe() + ")");
            }
            else if ((!rescanned && Time.realtimeSinceStartup - liveSince > RescanAfter)
                || GameCompat.EnemyState != lastEnemy || GameCompat.Enemies != lastEnemies)
            {
                // late additive loads once, and on every change of the enemy mutex (a pool may create an actor)
                int before = registry.Count;
                rescanned = true;
                lastEnemy = GameCompat.EnemyState;
                lastEnemies = GameCompat.Enemies;
                registry.Scan(true, true);
                if (registry.Count != before) MpLog.Info("enemy actors after rescan: " + registry.Count);
            }
            // m3: the WTTG2+ figure bindings feed only the guest (and the solo console), not a host playing alone
            if (s.Host.HasGuest) registry.RefreshDynamicHostActors();
            if (!s.Host.HasGuest || !s.Host.GuestReady || !readyInThisWorld) return;
            registry.Read(states);
            IList<ActorState> toSend = states;
            if (GameCompat.Plus && !s.Solo && !ThreatWire.SupportsPlus(s.Host.GuestProtoMinor))
            {
                wireStates.Clear();
                for (int i = 0; i < states.Count; i++)
                    if (!ThreatWire.IsPlusActorId(states[i].Id)) wireStates.Add(states[i]);
                toSend = wireStates;
            }
            bool full = sender.NeedsFull;
            int n = sender.Update(toSend, MpSession.Now, m => s.Host.Send(m));
            if (full && !sender.NeedsFull) MpLog.Info("sent the enemy actors: " + n + " (" + Visible() + " visible)");
        }

        string Visible()
        {
            var v = new List<string>();
            foreach (ActorState a in states) if (a.Visible) v.Add(a.Id);
            return v.Count == 0 ? "none" : string.Join(", ", v.ToArray());
        }
    }

    /// <summary>
    /// Guest side of the threat mirror: keeps the host's actors (ActorMirror) and, after the game's own updates, puts the
    /// actors of the guest's world into the same pose, visibility and animator state. No threat logic is called; the
    /// animation events the replayed animations fire are made harmless by the guest guards (Patches/Threats/Guards.cs).
    /// </summary>
    internal sealed class ThreatActorsGuest
    {
        const float RescanInterval = 2f;
        const float SlowRescanInterval = 30f;
        const float WarnMissingAfter = 10f;

        readonly ActorRegistry registry = new ActorRegistry();
        readonly ActorMirror mirror = new ActorMirror();
        readonly Dictionary<string, int> applied = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, float> missingSince = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly HashSet<string> warned = new HashSet<string>(StringComparer.Ordinal);
        ActorRegistry.ApplyStats stats;
        bool wasLive;
        bool active;
        float lastScan;
        byte lastEnemy;
        uint lastEnemies;
        bool enemyChanged;
        /// <summary>This live world is a guest mirror and its WTTG2+ guest actors were registered (B1: never elsewhere).</summary>
        bool plusWorld;

        public ActorRegistry Registry { get { return registry; } }
        public ActorMirror Mirror { get { return mirror; } }
        public int AnimPlays { get { return stats.Plays; } }
        public int AnimFades { get { return stats.Fades; } }
        public int ApplyErrors { get; private set; }
        /// <summary>Mode A (M6): figures a sequence on the guard's machine moves itself; the mirror leaves them alone meanwhile.</summary>
        public Func<string, bool> Taken = id => false;
        /// <summary>Host actors this world does not have (after the rescans).</summary>
        public int Missing { get { return missingSince.Count; } }
        public IEnumerable<string> MissingIds { get { return missingSince.Keys; } }

        public void Handle(IMessage msg)
        {
            var a = msg as ActorsMsg;
            if (a == null || !wasLive) return; // the host sends a full batch after our Ready
            mirror.Handle(a, MpSession.Now);
            if (a.Full) MpLog.Info("enemy actors received: " + a.Actors.Count + " (" + VisibleIds() + " visible)");
        }

        public void Reset()
        {
            mirror.Reset();
            applied.Clear();
            missingSince.Clear();
            warned.Clear();
            lastEnemy = 0;
            lastEnemies = 0u;
            enemyChanged = false;
            if (plusWorld) PlusEnemyRegistry.StopAudio();
        }

        public void Update(GuestMirror gm)
        {
            active = false;
            if (GameBridge.Phase != GamePhase.Live)
            {
                if (wasLive)
                {
                    wasLive = false;
                    registry.Clear();
                    Reset();
                    if (plusWorld) PlusEnemyRegistry.ResetWorld();
                    plusWorld = false;
                }
                return;
            }
            if (!wasLive)
            {
                wasLive = true;
                // The guest's WTTG2+ actors spawn puppets and make scene objects inert: only in a mirror world, never in the
                // host's, a versus or a single-player world (there the scan stays read-only, as for the original game).
                plusWorld = gm.MirrorWorld;
                registry.Scan(false, plusWorld);
                lastScan = Time.realtimeSinceStartup;
                MpLog.Info("enemy actors: " + registry.Count + " (" + registry.Describe() + ")");
            }
            else if (!plusWorld && gm.MirrorWorld)
            {
                // The world became a mirror after it went live: add its WTTG2+ guest actors now.
                plusWorld = true;
                registry.Scan(false, true);
                lastScan = Time.realtimeSinceStartup;
            }
            active = gm.MirrorWorld && mirror.HasFull;
            if (active)
            {
                if (gm.Mirror.HasSnapshot)
                {
                    byte es = gm.Mirror.Target.EnemyState;
                    uint all = gm.Mirror.Target.AllEnemies;
                    if (es != lastEnemy || all != lastEnemies)
                    {
                        lastEnemy = es;
                        lastEnemies = all;
                        enemyChanged = true;
                    }
                }
                MpSession s = Plugin.Instance != null ? Plugin.Instance.Session : null;
                bool hostPaused = s != null && s.Guest != null && s.Guest.HostPaused;
                PlusEnemyRegistry.TickGuest(hostPaused);
            }
        }

        /// <summary>After the game's own updates and animation: the actors stand where the host has them.</summary>
        public void LateUpdate()
        {
            if (!active) return;
            double now = MpSession.Now;
            float t = Time.realtimeSinceStartup;
            bool unknown = false;
            bool warnedMissing = false;
            Replay.Begin();
            try
            {
                foreach (KeyValuePair<string, ActorMirror.Entry> kv in mirror.Entries)
                {
                    ActorDef d = registry.Get(kv.Key);
                    if (d == null)
                    {
                        if (!missingSince.ContainsKey(kv.Key)) missingSince[kv.Key] = t;
                        else if (t - missingSince[kv.Key] > WarnMissingAfter && warned.Add(kv.Key))
                            MpLog.Warn("the host's enemy actor " + kv.Key + " does not exist in this world; it stays invisible here");
                        if (warned.Contains(kv.Key)) warnedMissing = true;
                        else unknown = true;
                        continue;
                    }
                    missingSince.Remove(kv.Key);
                    warned.Remove(kv.Key);
                    if (Taken(kv.Key))
                    {
                        applied.Remove(kv.Key); // applied again in full when the mirror has it back
                        continue;
                    }
                    int v;
                    applied.TryGetValue(kv.Key, out v);
                    try
                    {
                        ActorRegistry.Apply(d, kv.Value, now, ref v, ref stats);
                    }
                    catch (Exception e)
                    {
                        ApplyErrors++;
                        if (ApplyErrors <= 5) MpLog.Error("could not show the enemy actor " + kv.Key + ": " + e);
                    }
                    applied[kv.Key] = v;
                }
            }
            finally
            {
                Replay.End();
            }
            bool rescan = (unknown && (enemyChanged || t - lastScan > RescanInterval))
                || (warnedMissing && (enemyChanged || t - lastScan > SlowRescanInterval));
            enemyChanged = false;
            if (rescan)
            {
                lastScan = t;
                registry.Scan(false, plusWorld);
            }
        }

        string VisibleIds()
        {
            var v = new List<string>();
            foreach (KeyValuePair<string, ActorMirror.Entry> kv in mirror.Entries)
                if (kv.Value.Latest != null && kv.Value.Latest.Visible) v.Add(kv.Key);
            return v.Count == 0 ? "none" : string.Join(", ", v.ToArray());
        }
    }
}
