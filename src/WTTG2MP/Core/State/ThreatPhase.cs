using System;
using System.Collections.Generic;
using System.IO;

namespace WTTG2MP.Core.State
{
    /// <summary>Threats the host reports. Values are wire values.</summary>
    public enum ThreatKind : byte
    {
        None = 0,
        Hitman = 1,
        Cult = 2,
        DollMaker = 3,
        Police = 4,
        Breather = 5,
        // WTTG2+ (P2, protocol 1.18+):
        BombMaker = 6,
        Tanner = 7,
        Kidnapper = 8,
        Executioner = 9,
        Delfalco = 10,
        NewNoir = 11,
    }

    public enum ThreatPhase : byte
    {
        Start = 0,
        Warning = 1,
        End = 2,
        /// <summary>M4: a visible step inside a running threat (see <see cref="ThreatStep"/>).</summary>
        Step = 3,
        /// <summary>M4: the hacker died (or the night ended); the event's detail is the game's game-over text.</summary>
        Kill = 4,
    }

    /// <summary>Visible steps of a running threat (plan M4: "replay at the granularity of public steps"). Wire values.</summary>
    public enum ThreatStep : byte
    {
        None = 0,
        HitmanApproach = 1,
        HitmanLockPick = 2,
        HitmanEntering = 3,
        HitmanSearching = 4,
        HitmanLeaving = 5,
        HitmanWaitingOutside = 6,
        CultAppeared = 10,
        DollMakerTalk = 20,
        DollMakerPowerTrip = 21,
        DollMakerMarkerPlaced = 22,
        PoliceRoomRaid = 30,
        PoliceStairway = 31,
        PoliceHallway = 32,
        PoliceBreach = 33,
        BreatherPatrol = 40,
        BreatherAtDoor = 41,
        BreatherDoorOpening = 42,
        BreatherWalksAway = 43,
        // WTTG2+ Executioner (P2, protocol 1.18)
        ExecutionerHallEnter = 50,
        ExecutionerWhistle = 51,
        ExecutionerHallWalk = 52,
        ExecutionerHallLeave = 53,
        ExecutionerDoorKick = 54,
        ExecutionerAlerted = 55,
        ExecutionerDeskJump = 56,
        ExecutionerPunch = 57,
        // WTTG2+ Kidnapper (P2, protocol 1.18)
        KidnapperBlackout = 60,
        KidnapperBlackoutWalk = 61,
        KidnapperBlackoutLeave = 62,
        KidnapperSpotted = 63,
        KidnapperPcStalk = 64,
        KidnapperDoorAmbush = 65,
        KidnapperPcJump = 66,
        KidnapperDoorJump = 67,
        // WTTG2+ Tanner (P2, protocol 1.18)
        TannerWindowKnock = 70,
        TannerWindowPeek = 71,
        TannerWindowLeave = 72,
        TannerHallApproach = 73,
        TannerPeepholeScare = 74,
        TannerKeypadBlocked = 75,
        TannerDeskStalk = 76,
        TannerDoorStalk = 77,
        TannerDeskJump = 78,
        TannerDoorJump = 79,
        // WTTG2+ Bomb Maker (P2, protocol 1.18)
        BombMakerPresenceArmed = 80,
        BombMakerPresenceTalk = 81,
        BombMakerAmbushArmed = 82,
        BombMakerPcKill = 83,
        BombMakerDoorKill = 84,
        BombMakerHallKill = 85,
        BombMakerSulphurTaken = 86,
        BombMakerKeypadDelay = 87,
        BombMakerLaugh = 88,
        BombMakerExplosion = 89,
        BombMakerGunshot = 90,
        // WTTG2+ New Noir pair (P2, protocol 1.18)
        NewNoirAlley = 100,
        NewNoirFloor8 = 101,
        NewNoirComeCloser = 102,
        NewNoirHeadTilt = 103,
        NewNoirDontMove = 104,
        NewNoirTooClose = 105,
        NewNoirFemaleJump = 106,
        NewNoirMaleHallway = 107,
        NewNoirMaleJump = 108,
        // WTTG2+ Delfalco (P2, protocol 1.18)
        DelfalcoStairwellTrap = 110,
        DelfalcoChase = 111,
        DelfalcoCamTrap = 112,
        DelfalcoAlleyPatrol = 113,
        DelfalcoAlleyChase = 114,
        DelfalcoHomeApproach = 115,
        DelfalcoHomeSearch = 116,
        DelfalcoHomeLeave = 117,
        DelfalcoChaseKill = 118,
        DelfalcoBehindKill = 119,
        DelfalcoDoorKill = 120,
        // WTTG2+ Breather by phone & Lucas's laser (P2, protocol 1.18)
        BreatherPhoneRing = 130,
        BreatherPhoneAnswered = 131,
        BreatherPhoneIgnored = 132,
        BreatherPhoneKillArmed = 133,
        BreatherNightNightJump = 134,
        BreatherFloor8Jump = 135,
        HitmanLaserSweep = 140,
        HitmanLaserGone = 141,
        HitmanLaserKill = 142,
    }

    /// <summary>One running threat as the host knows it.</summary>
    public struct ThreatStatus
    {
        public ThreatKind Kind;
        public ThreatStep Step;
    }

    /// <summary>
    /// The threat phase state machine (plan M4), used on both sides: the host feeds it the events of its postfixes and
    /// sends only the events that changed something (so a method the game calls twice reports once), the guest applies
    /// the same events, and a snapshot after Ready puts a guest that resumed mid-threat into the right phase.
    /// A step implies a start (a guest that missed the start still knows the threat runs); an end of a threat that is
    /// not running, a repeated start or a repeated step changes nothing.
    /// </summary>
    public sealed class ThreatTracker
    {
        /// <summary>How long the enemy mutex must disagree before <see cref="Reconcile"/> trusts it.</summary>
        public double ReconcileAfter = 2.0;

        /// <summary>Highest ThreatKind value tracked (NewNoir = 11).</summary>
        public const int MaxKind = (int)ThreatKind.NewNoir;
        const int SlotCount = 16;

        readonly bool[] active = new bool[SlotCount];
        readonly ThreatStep[] step = new ThreatStep[SlotCount];
        readonly double[] disagreeSince = new double[SlotCount];

        public bool HostDied { get; private set; }
        public ThreatKind Killer { get; private set; }
        public string KillReason { get; private set; }

        public ThreatTracker()
        {
            for (int i = 0; i < disagreeSince.Length; i++) disagreeSince[i] = -1;
        }

        /// <summary>True when <paramref name="k"/> is one of WTTG2+'s threats (BombMaker..NewNoir).</summary>
        public static bool IsPlus(ThreatKind k)
        {
            int i = (int)k;
            return i >= (int)ThreatKind.BombMaker && i <= MaxKind;
        }

        /// <summary>True when <paramref name="s"/> is a WTTG2+-only visible step (protocol 1.18+).</summary>
        public static bool IsPlusStep(ThreatStep s)
        {
            return (int)s >= (int)ThreatStep.ExecutionerHallEnter;
        }

        public bool IsActive(ThreatKind k) { return Index(k) >= 0 && active[Index(k)]; }

        public ThreatStep StepOf(ThreatKind k) { return Index(k) >= 0 ? step[Index(k)] : ThreatStep.None; }

        static int Index(ThreatKind k)
        {
            int i = (int)k;
            return i >= 1 && i <= MaxKind ? i : -1;
        }

        /// <summary>Applies one event; true when it is new information (worth sending, logging, playing a cue).</summary>
        public bool Apply(ThreatKind kind, ThreatPhase phase, ThreatStep s, string detail)
        {
            if (phase == ThreatPhase.Kill)
            {
                if (HostDied) return false;
                HostDied = true;
                Killer = kind;
                KillReason = detail ?? "";
                return true;
            }
            int i = Index(kind);
            if (i < 0) return false;
            switch (phase)
            {
                case ThreatPhase.Start:
                    if (active[i]) return false;
                    active[i] = true;
                    step[i] = ThreatStep.None;
                    return true;
                case ThreatPhase.Warning:
                    return true; // an event (the police scanner warns again after every re-roll), not a state
                case ThreatPhase.Step:
                    if (active[i] && step[i] == s) return false;
                    active[i] = true;
                    step[i] = s;
                    return true;
                case ThreatPhase.End:
                    if (!active[i]) return false;
                    active[i] = false;
                    step[i] = ThreatStep.None;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Host side: the enemy mutex is the game's own truth. A threat the mutex shows for <see cref="ReconcileAfter"/>
        /// seconds without a start (a path the postfixes do not see, e.g. the hitman's proxy spawn or the cult's lights-out
        /// jump) starts; a running threat whose mutex value is gone for that long ends (a despawn path without a hook).
        /// The doll maker keeps running while the mutex is idle between its door visit and the marker check, so only its
        /// start is reconciled. Adds the resulting events to <paramref name="events"/>.
        /// </summary>
        public void Reconcile(byte enemyState, double now, List<ThreatEvent> events)
        {
            Reconcile(enemyState, 0, now, events);
        }

        /// <summary>The same with the enemies active besides the first one (WTTG2+).</summary>
        public void Reconcile(byte enemyState, uint moreEnemies, double now, List<ThreatEvent> events)
        {
            Reconcile(enemyState, moreEnemies, 0u, now, events);
        }

        /// <summary>The bit of <paramref name="k"/> in a set of backed threats (see <see cref="Reconcile(byte, uint, uint, double, List{ThreatEvent})"/>).</summary>
        public static uint KindBit(ThreatKind k)
        {
            int i = Index(k);
            return i >= 0 ? 1u << i : 0u;
        }

        /// <summary>
        /// The same with <paramref name="backedKinds"/> (<see cref="KindBit"/>): threats whose visit the game holds without
        /// the mutex (Delfalco's camera trap, Lucas's laser after the keypad, R172). A running backed threat is not ended for
        /// a missing mutex (it ends through its own End event); a mutex still starts a threat as before.
        /// </summary>
        public void Reconcile(byte enemyState, uint moreEnemies, uint backedKinds, double now, List<ThreatEvent> events)
        {
            uint all = EnemySet.Of(enemyState) | moreEnemies;
            if (enemyState == ThreatBoard.EnemyLocked) return; // the ending: nothing runs any more, keep the last picture
            for (int i = 1; i <= MaxKind; i++)
            {
                var kind = (ThreatKind)i;
                byte es = ThreatBoard.EnemyStateOf(kind);
                if (IsPlus(kind) && !EnemySet.Has(EnemySet.PlusTracked, es) && !active[i])
                {
                    disagreeSince[i] = -1;
                    continue;
                }
                bool mutex = EnemySet.Has(all, es);
                bool backed = (backedKinds & (1u << i)) != 0;
                bool disagree = mutex ? !active[i] : active[i] && kind != ThreatKind.DollMaker && !backed;
                if (!disagree)
                {
                    disagreeSince[i] = -1;
                    continue;
                }
                if (disagreeSince[i] < 0)
                {
                    disagreeSince[i] = now;
                    continue;
                }
                if (now - disagreeSince[i] < ReconcileAfter) continue;
                disagreeSince[i] = -1;
                var e = new ThreatEvent { Kind = kind, Phase = mutex ? ThreatPhase.Start : ThreatPhase.End };
                if (Apply(e.Kind, e.Phase, ThreatStep.None, null)) events.Add(e);
            }
        }

        public List<ThreatStatus> Snapshot()
        {
            var l = new List<ThreatStatus>();
            for (int i = 1; i <= MaxKind; i++) if (active[i]) l.Add(new ThreatStatus { Kind = (ThreatKind)i, Step = step[i] });
            return l;
        }

        /// <summary>Replaces the whole state with the host's (guest, after Ready). True when anything differed.</summary>
        public bool ApplySnapshot(IList<ThreatStatus> running, bool hostDied, ThreatKind killer, string reason)
        {
            bool changed = false;
            var nowActive = new bool[SlotCount];
            var nowStep = new ThreatStep[SlotCount];
            foreach (ThreatStatus s in running)
            {
                int i = Index(s.Kind);
                if (i < 0) continue;
                nowActive[i] = true;
                nowStep[i] = s.Step;
            }
            for (int i = 1; i <= MaxKind; i++)
            {
                if (active[i] != nowActive[i] || step[i] != nowStep[i]) changed = true;
                active[i] = nowActive[i];
                step[i] = nowStep[i];
                disagreeSince[i] = -1;
            }
            if (HostDied != hostDied) changed = true;
            HostDied = hostDied;
            Killer = hostDied ? killer : ThreatKind.None;
            KillReason = hostDied ? reason ?? "" : null;
            return changed;
        }

        public void Reset()
        {
            for (int i = 0; i < active.Length; i++)
            {
                active[i] = false;
                step[i] = ThreatStep.None;
                disagreeSince[i] = -1;
            }
            HostDied = false;
            Killer = ThreatKind.None;
            KillReason = null;
        }
    }

    /// <summary>A threat event as the host's postfixes produce it.</summary>
    public struct ThreatEvent
    {
        public ThreatKind Kind;
        public ThreatPhase Phase;
        public ThreatStep Step;
        public string Detail;
    }

    /// <summary>Texts for the operator's log and kill banner.</summary>
    public static class ThreatText
    {
        public const string Ending = "ENDING";
        /// <summary>Mode A (M6): the host's option made the guard's death end the run (the host's game over text).</summary>
        public const string GuardKilled = "THE GUARD WAS KILLED";

        /// <summary>The killer behind one of the game's game-over texts (UIManager.TriggerGameOver/TriggerHardGameOver).</summary>
        public static ThreatKind KillerOf(string reason)
        {
            string r = (reason ?? "").Trim().ToUpperInvariant();
            switch (r)
            {
                case "ASSASSINATED": return ThreatKind.Hitman;
                case "KILLED": return ThreatKind.Cult;
                case "YOU DISAPPOINTED THE DOLL MAKER": return ThreatKind.DollMaker;
                case "ARRESTED": return ThreatKind.Police;
                case "YOU WERE KILLED": return ThreatKind.Breather;
            }
            if (r.Contains("WAITING ROOM")) return ThreatKind.Executioner;
            if (r.Contains("KIDNAPPED")) return ThreatKind.Kidnapper;
            if (r.Contains("STATISTIC")) return ThreatKind.Tanner;
            if (r.Contains("BOMB MAKER")) return ThreatKind.BombMaker;
            if (r == "YOU WERE CAUGHT" || r == "YOU WERE FOUND") return ThreatKind.Delfalco;
            return ThreatKind.None;
        }

        /// <summary>The kill banner, e.g. "THE HACKER IS DEAD (ASSASSINATED)".</summary>
        public static string KillBanner(string reason)
        {
            string r = (reason ?? "").Trim();
            if (r == Ending) return "THE HACKER MADE IT TO THE END OF THE NIGHT";
            if (r == GuardKilled) return "THE GUARD'S DEATH ENDED THE RUN";
            if (r.ToUpperInvariant() == "ARRESTED") return "THE HACKER WAS ARRESTED";
            if (r.ToUpperInvariant().StartsWith("TIME", StringComparison.Ordinal)) return "TIME IS UP";
            return "THE HACKER IS DEAD" + (r.Length > 0 ? " (" + r.ToUpperInvariant() + ")" : "");
        }

        public static string Step(ThreatStep s, string detail)
        {
            switch (s)
            {
                case ThreatStep.HitmanApproach: return "Someone is walking to the main door";
                case ThreatStep.HitmanLockPick: return "Someone is picking the main door's lock";
                case ThreatStep.HitmanEntering: return "Someone is coming in through the main door";
                case ThreatStep.HitmanSearching: return "Someone is searching the apartment";
                case ThreatStep.HitmanLeaving: return "The intruder is leaving the apartment";
                case ThreatStep.HitmanWaitingOutside: return "Someone is waiting for the hacker outside the apartment";
                case ThreatStep.CultAppeared: return "A figure is standing there";
                case ThreatStep.DollMakerTalk: return "The visitor is talking to the hacker";
                case ThreatStep.DollMakerPowerTrip: return "The visitor cut the power";
                case ThreatStep.DollMakerMarkerPlaced: return "The marker was placed" + (string.IsNullOrEmpty(detail) ? "" : " (unit " + detail + ")");
                case ThreatStep.PoliceRoomRaid: return "SWAT team at the main door";
                case ThreatStep.PoliceStairway: return "SWAT team waiting in the stairwell";
                case ThreatStep.PoliceHallway: return "SWAT team waiting in the hallway";
                case ThreatStep.PoliceBreach: return "SWAT team is breaking in";
                case ThreatStep.BreatherPatrol: return "Something is walking behind the dead drop";
                case ThreatStep.BreatherAtDoor: return "Something is breathing at the dead drop door";
                case ThreatStep.BreatherDoorOpening: return "Something is pushing the dead drop door";
                case ThreatStep.BreatherWalksAway: return "Something walked away from the dead drop door";
                case ThreatStep.ExecutionerHallEnter: return "The Executioner entered the 8th floor hallway";
                case ThreatStep.ExecutionerWhistle: return "Whistling in the 8th floor hallway";
                case ThreatStep.ExecutionerHallWalk: return "The Executioner is walking past the apartment";
                case ThreatStep.ExecutionerHallLeave: return "The Executioner left through the stairwell door";
                case ThreatStep.ExecutionerDoorKick: return "The Executioner kicked the main door in";
                case ThreatStep.ExecutionerAlerted: return "The Executioner heard a sound at the PC";
                case ThreatStep.ExecutionerDeskJump: return "The Executioner ambushed the hacker at the desk";
                case ThreatStep.ExecutionerPunch: return "The Executioner struck the hacker";
                case ThreatStep.KidnapperBlackout: return "The Kidnapper cut the power: the hacker must hide";
                case ThreatStep.KidnapperBlackoutWalk: return "Heavy footsteps are walking down the 8th floor hallway";
                case ThreatStep.KidnapperBlackoutLeave: return "The Kidnapper left the 8th floor hallway";
                case ThreatStep.KidnapperSpotted: return "The Kidnapper heard the hacker leave hiding";
                case ThreatStep.KidnapperPcStalk: return "The Kidnapper is behind the hacker's desk";
                case ThreatStep.KidnapperDoorAmbush: return "The Kidnapper is waiting at the main door";
                case ThreatStep.KidnapperPcJump: return "The Kidnapper grabbed the hacker at the desk";
                case ThreatStep.KidnapperDoorJump: return "The Kidnapper grabbed the hacker at the main door";
                case ThreatStep.TannerWindowKnock: return "Someone is knocking on the apartment window";
                case ThreatStep.TannerWindowPeek: return "Tanner stared through the apartment window";
                case ThreatStep.TannerWindowLeave: return "Tanner left the apartment window";
                case ThreatStep.TannerHallApproach: return "Tanner is walking down the 8th floor hallway";
                case ThreatStep.TannerPeepholeScare: return "Tanner was scared off at the peephole";
                case ThreatStep.TannerKeypadBlocked: return "The locked keypad turned Tanner away";
                case ThreatStep.TannerDeskStalk: return "Tanner is waiting behind the hacker's desk";
                case ThreatStep.TannerDoorStalk: return "Tanner is waiting outside the main door";
                case ThreatStep.TannerDeskJump: return "Tanner ambushed the hacker at the desk";
                case ThreatStep.TannerDoorJump: return "Tanner broke in through the main door";
                case ThreatStep.BombMakerPresenceArmed: return "The Bomb Maker is waiting behind the desk";
                case ThreatStep.BombMakerPresenceTalk: return "The Bomb Maker is threatening the hacker at the desk";
                case ThreatStep.BombMakerAmbushArmed: return "The Bomb Maker is waiting to ambush the hacker";
                case ThreatStep.BombMakerPcKill: return "The Bomb Maker ambushed the hacker at the desk";
                case ThreatStep.BombMakerDoorKill: return "The Bomb Maker ambushed the hacker at the main door";
                case ThreatStep.BombMakerHallKill: return "The Bomb Maker ambushed the hacker in the hallway";
                case ThreatStep.BombMakerSulphurTaken: return "The Bomb Maker took a sulphur box";
                case ThreatStep.BombMakerKeypadDelay: return "The locked keypad delayed the Bomb Maker";
                case ThreatStep.BombMakerLaugh: return "A laugh echoed in the apartment";
                case ThreatStep.BombMakerExplosion: return "A distant explosion shook the building";
                case ThreatStep.BombMakerGunshot: return "A gunshot rang out";
                case ThreatStep.NewNoirAlley: return "The new Noir is waiting in the alley";
                case ThreatStep.NewNoirFloor8: return "The new Noir is waiting on the 8th floor";
                case ThreatStep.NewNoirComeCloser: return "The new Noir told the hacker to come closer";
                case ThreatStep.NewNoirHeadTilt: return "The new Noir tilted her head";
                case ThreatStep.NewNoirDontMove: return "The new Noir told the hacker not to move";
                case ThreatStep.NewNoirTooClose: return "The hacker stepped too close to the new Noir";
                case ThreatStep.NewNoirFemaleJump: return "The new Noir ambushed the hacker from behind";
                case ThreatStep.NewNoirMaleHallway: return "The male Noir is waiting at the 8th floor door";
                case ThreatStep.NewNoirMaleJump: return "The male Noir ambushed the hacker";
                case ThreatStep.DelfalcoStairwellTrap: return "Delfalco is waiting by the elevator";
                case ThreatStep.DelfalcoChase: return "Delfalco is chasing the hacker down the hallway";
                case ThreatStep.DelfalcoCamTrap: return "Delfalco appeared on the hallway camera";
                case ThreatStep.DelfalcoAlleyPatrol: return "Delfalco is patrolling the alley";
                case ThreatStep.DelfalcoAlleyChase: return "Delfalco spotted the hacker in the alley";
                case ThreatStep.DelfalcoHomeApproach: return "Delfalco is whistling down the 8th floor hallway";
                case ThreatStep.DelfalcoHomeSearch: return "Delfalco is searching the apartment";
                case ThreatStep.DelfalcoHomeLeave: return "Delfalco is leaving the apartment";
                case ThreatStep.DelfalcoChaseKill: return "Delfalco caught the hacker";
                case ThreatStep.DelfalcoBehindKill: return "Delfalco ambushed the hacker from behind";
                case ThreatStep.DelfalcoDoorKill: return "Delfalco ambushed the hacker at the dead drop";
                case ThreatStep.BreatherPhoneRing: return "The apartment phone is ringing";
                case ThreatStep.BreatherPhoneAnswered: return "The hacker answered the phone";
                case ThreatStep.BreatherPhoneIgnored: return "The hacker ignored the phone call";
                case ThreatStep.BreatherPhoneKillArmed: return "The Breather is coming to the apartment";
                case ThreatStep.BreatherNightNightJump: return "The Breather ambushed the hacker at the desk";
                case ThreatStep.BreatherFloor8Jump: return "The Breather ambushed the hacker in the 8th floor hallway";
                case ThreatStep.HitmanLaserSweep: return "A red laser is sweeping the apartment";
                case ThreatStep.HitmanLaserGone: return "The laser disappeared";
                case ThreatStep.HitmanLaserKill: return "The laser struck the apartment";
                default: return null;
            }
        }
    }

    /// <summary>The wire form of the tracker's state (sent after every Ready).</summary>
    public static class ThreatSnapshotCodec
    {
        public static void Write(BinaryWriter w, IList<ThreatStatus> running, bool hostDied, ThreatKind killer, string reason)
        {
            w.Write((byte)running.Count);
            foreach (ThreatStatus s in running)
            {
                w.Write((byte)s.Kind);
                w.Write((byte)s.Step);
            }
            w.Write(hostDied);
            w.Write((byte)killer);
            w.Write(reason ?? "");
        }

        public static void Read(BinaryReader r, List<ThreatStatus> running, out bool hostDied, out ThreatKind killer, out string reason)
        {
            int n = r.ReadByte();
            if (n > 16) throw new IOException("too many running threats: " + n);
            running.Clear();
            for (int i = 0; i < n; i++) running.Add(new ThreatStatus { Kind = (ThreatKind)r.ReadByte(), Step = (ThreatStep)r.ReadByte() });
            hostDied = r.ReadBoolean();
            killer = (ThreatKind)r.ReadByte();
            reason = r.ReadString();
            if (reason.Length > 120) reason = reason.Substring(0, 120); // as ThreatEventMsg.Detail
        }
    }

    /// <summary>
    /// Wire compatibility helpers for guests older than <see cref="Protocol.ProtocolInfo.PlusEnemiesMinor"/> (1.18):
    /// filters WTTG2+-only actor ids, downgrades threat events and snapshots so pre-1.18 guests still see original-threat
    /// visits (Breather by phone, Lucas's laser) and kills without receiving unknown enum values.
    /// </summary>
    public static class ThreatWire
    {
        /// <summary>Prefix shared by every WTTG2+ actor id (figures, moving sound hubs, phone and laser).</summary>
        public const string PlusActorPrefix = "Plus";

        /// <summary>True when <paramref name="guestMinor"/> understands WTTG2+ P2 threats, steps and actors.</summary>
        public static bool SupportsPlus(ushort guestMinor)
        {
            return guestMinor >= Protocol.ProtocolInfo.PlusEnemiesMinor;
        }

        /// <summary>True when <paramref name="id"/> belongs to a WTTG2+-only actor (filtered out for pre-1.18 guests).</summary>
        public static bool IsPlusActorId(string id)
        {
            return id != null && id.StartsWith(PlusActorPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Adapts <paramref name="ev"/> for a guest at <paramref name="guestMinor"/>. Returns false when the event should
        /// be dropped; otherwise writes the wire event into <paramref name="downgraded"/>.
        /// For pre-1.18 guests: WTTG2+-only kinds are dropped except Kill (remapped to <see cref="ThreatKind.None"/> with
        /// no step); original kinds carrying a WTTG2+ step downgrade Step to Start with no step (matching snapshot
        /// behaviour, while the guest tracker ignores repeated Starts), keep Kill with no step, drop Warning, and strip the
        /// step on Start/End.
        /// </summary>
        public static bool ForGuest(ThreatEvent ev, ushort guestMinor, out ThreatEvent downgraded)
        {
            downgraded = ev;
            if (SupportsPlus(guestMinor)) return true;
            if (ThreatTracker.IsPlus(ev.Kind))
            {
                if (ev.Phase != ThreatPhase.Kill) return false;
                downgraded.Kind = ThreatKind.None;
                downgraded.Step = ThreatStep.None;
                return true;
            }
            if (ThreatTracker.IsPlusStep(ev.Step))
            {
                if (ev.Phase == ThreatPhase.Kill)
                {
                    downgraded.Step = ThreatStep.None;
                    return true;
                }
                if (ev.Phase == ThreatPhase.Warning) return false;
                if (ev.Phase == ThreatPhase.Step)
                {
                    downgraded.Phase = ThreatPhase.Start;
                    downgraded.Step = ThreatStep.None;
                    downgraded.Detail = null;
                    return true;
                }
                downgraded.Step = ThreatStep.None;
                return true;
            }
            return true;
        }

        /// <summary>
        /// Builds the wire <see cref="Protocol.ThreatSnapshotMsg"/> for a guest at <paramref name="guestMinor"/> from
        /// <paramref name="tracker"/>, dropping WTTG2+-only kinds and clearing WTTG2+ steps on original kinds for pre-1.18
        /// guests.
        /// </summary>
        public static Protocol.ThreatSnapshotMsg SnapshotForGuest(ThreatTracker tracker, ushort guestMinor)
        {
            bool plusOk = SupportsPlus(guestMinor);
            ThreatKind wireKiller = !plusOk && ThreatTracker.IsPlus(tracker.Killer) ? ThreatKind.None : tracker.Killer;
            var msg = new Protocol.ThreatSnapshotMsg
            {
                HostDied = tracker.HostDied,
                Killer = wireKiller,
                Reason = tracker.KillReason ?? "",
            };
            foreach (ThreatStatus ts in tracker.Snapshot())
            {
                if (!plusOk && ThreatTracker.IsPlus(ts.Kind)) continue;
                msg.Running.Add(!plusOk && ThreatTracker.IsPlusStep(ts.Step)
                    ? new ThreatStatus { Kind = ts.Kind, Step = ThreatStep.None }
                    : ts);
            }
            return msg;
        }
    }
}
