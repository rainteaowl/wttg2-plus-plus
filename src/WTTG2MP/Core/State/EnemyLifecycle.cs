using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using WTTG2MP.Core.Protocol;

namespace WTTG2MP.Core.State
{
    /// <summary>
    /// Lifecycle phase of a WTTG2+ enemy (plus-plan 4.2): absent (not in this game or disabled by difficulty/event),
    /// waiting (not yet released), released (timer ticking down), visiting (active in the building), or removed (e.g. Tarot Vengeance).
    /// </summary>
    public enum EnemyPhase : byte
    {
        Absent = 0,
        Waiting = 1,
        Released = 2,
        Visiting = 3,
        Removed = 4,
    }

    /// <summary>One enemy's lifecycle status as reported by the host (protocol 1.18, plus-plan 4.2).</summary>
    public struct EnemyLifecycleEntry : IEquatable<EnemyLifecycleEntry>
    {
        /// <summary>The game's ENEMY_STATE value (e.g. <see cref="EnemySet.Executioner"/>).</summary>
        public byte EnemyState;
        public EnemyPhase Phase;
        /// <summary>Current visible step while <see cref="EnemyPhase.Visiting"/>; <see cref="ThreatStep.None"/> otherwise.</summary>
        public ThreatStep Step;
        /// <summary>Seconds until the next visit while <see cref="EnemyPhase.Released"/>; negative when no timer runs.</summary>
        public float TimerSeconds;

        /// <summary>Rounded whole seconds for change detection (-1 when no timer runs).</summary>
        public int TimerBucket
        {
            get
            {
                if (TimerSeconds < 0f || float.IsNaN(TimerSeconds) || float.IsInfinity(TimerSeconds)) return -1;
                double s = Math.Ceiling(TimerSeconds);
                return s >= int.MaxValue ? int.MaxValue : (int)s;
            }
        }

        public bool DiscreteSameAs(EnemyLifecycleEntry o)
        {
            return EnemyState == o.EnemyState && Phase == o.Phase && Step == o.Step;
        }

        public bool Equals(EnemyLifecycleEntry o)
        {
            return DiscreteSameAs(o) && TimerBucket == o.TimerBucket;
        }

        public override bool Equals(object obj) { return obj is EnemyLifecycleEntry && Equals((EnemyLifecycleEntry)obj); }

        public override int GetHashCode() { return EnemyState | ((int)Phase << 8) | ((int)Step << 16); }

        public override string ToString()
        {
            string name = EnemyState >= EnemySet.FirstPlus ? EnemySet.PlusName(EnemyState) : "Enemy " + EnemyState;
            string s = name + ": " + Phase;
            if (Phase == EnemyPhase.Visiting && Step != ThreatStep.None) s += " (" + Step + ")";
            else if (Phase == EnemyPhase.Released && TimerBucket >= 0) s += " (" + TimerBucket + "s)";
            return s;
        }
    }

    /// <summary>
    /// Host-authoritative lifecycle states of WTTG2+ enemies (protocol 1.18, plus-plan 4.2 & 4.3). Carried by
    /// <see cref="EnemyStatesMsg"/> so the guest's UI, debug overlay and future threat board know which enemies are waiting,
    /// released (with countdown), visiting or removed.
    /// </summary>
    public sealed class EnemyStates
    {
        public const byte FormatVersion = 1;
        public const int MaxEntries = 32;

        public readonly List<EnemyLifecycleEntry> Entries = new List<EnemyLifecycleEntry>();

        public void Clear() { Entries.Clear(); }

        public bool TryGet(byte enemyState, out EnemyLifecycleEntry entry)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].EnemyState == enemyState)
                {
                    entry = Entries[i];
                    return true;
                }
            }
            entry = default(EnemyLifecycleEntry);
            return false;
        }

        public void Set(EnemyLifecycleEntry entry)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].EnemyState == entry.EnemyState)
                {
                    Entries[i] = entry;
                    return;
                }
            }
            if (Entries.Count < MaxEntries) Entries.Add(entry);
        }

        public void CopyFrom(EnemyStates o)
        {
            Entries.Clear();
            if (o != null) Entries.AddRange(o.Entries);
        }

        public EnemyStates Clone()
        {
            var c = new EnemyStates();
            c.CopyFrom(this);
            return c;
        }

        public bool DiscreteSameAs(EnemyStates o)
        {
            if (o == null || Entries.Count != o.Entries.Count) return false;
            for (int i = 0; i < Entries.Count; i++)
                if (!Entries[i].DiscreteSameAs(o.Entries[i])) return false;
            return true;
        }

        public bool SameAs(EnemyStates o)
        {
            if (o == null || Entries.Count != o.Entries.Count) return false;
            for (int i = 0; i < Entries.Count; i++)
                if (!Entries[i].Equals(o.Entries[i])) return false;
            return true;
        }

        public void Write(BinaryWriter w)
        {
            if (Entries.Count > MaxEntries) throw new InvalidOperationException("too many enemy state entries: " + Entries.Count);
            w.Write(FormatVersion);
            w.Write((byte)Entries.Count);
            foreach (EnemyLifecycleEntry e in Entries)
            {
                w.Write(e.EnemyState);
                w.Write((byte)e.Phase);
                w.Write((byte)e.Step);
                float timer = float.IsNaN(e.TimerSeconds) || float.IsInfinity(e.TimerSeconds) ? -1f : e.TimerSeconds;
                w.Write(timer);
            }
        }

        /// <summary>Reads a block written by <see cref="Write"/>. Like the other versioned Core blocks, a newer <see cref="FormatVersion"/> that keeps the v1 layout (including the fixed per-entry fields) and only appends fields after the entry list is accepted (trailing bytes are ignored by <see cref="Protocol.Codec.Decode"/>); version 0 is rejected.</summary>
        public void Read(BinaryReader r)
        {
            byte v = r.ReadByte();
            if (v < 1) throw new IOException("bad enemy states format " + v);
            int n = r.ReadByte();
            if (n > MaxEntries) throw new IOException("too many enemy state entries: " + n);
            Entries.Clear();
            uint seen = 0u;
            for (int i = 0; i < n; i++)
            {
                byte state = r.ReadByte();
                WorldState.CheckEnemyState(state);
                if (state == ThreatBoard.EnemyIdle || state == ThreatBoard.EnemyLocked)
                    throw new IOException("invalid enemy state in lifecycle entry: " + state);
                uint bit = 1u << state;
                if ((seen & bit) != 0)
                    throw new IOException("duplicate enemy state in lifecycle entries: " + state);
                seen |= bit;
                byte phaseByte = r.ReadByte();
                if (phaseByte > (byte)EnemyPhase.Removed)
                    throw new IOException("unknown enemy phase: " + phaseByte);
                var step = (ThreatStep)r.ReadByte();
                float timer = r.ReadSingle();
                if (float.IsNaN(timer) || float.IsInfinity(timer))
                    throw new IOException("non-finite enemy timer");
                Entries.Add(new EnemyLifecycleEntry
                {
                    EnemyState = state,
                    Phase = (EnemyPhase)phaseByte,
                    Step = step,
                    TimerSeconds = timer,
                });
            }
        }

        public string Summary()
        {
            if (Entries.Count == 0) return "none";
            var sb = new StringBuilder();
            for (int i = 0; i < Entries.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(Entries[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Host side: sends a full <see cref="EnemyStatesMsg"/> after <see cref="RequestFull"/> (guest Ready/resume), immediately on
    /// any phase or step change, and at most once per <see cref="TimerInterval"/> when only countdown timers tick.
    /// </summary>
    public sealed class EnemyStatesSender
    {
        public double TimerInterval = 1.0;

        EnemyStates lastSent;
        double lastSentAt = -1000.0;
        bool needFull = true;

        public int Sent { get; private set; }
        public bool NeedsFull { get { return needFull; } }

        public void RequestFull() { needFull = true; }

        public void Reset()
        {
            lastSent = null;
            lastSentAt = -1000.0;
            needFull = true;
        }

        public bool Update(EnemyStates current, double now, Func<IMessage, bool> send)
        {
            bool full = needFull || lastSent == null;
            if (!full)
            {
                bool discreteChanged = !lastSent.DiscreteSameAs(current);
                if (!discreteChanged)
                {
                    if (lastSent.SameAs(current)) return false;
                    if (now - lastSentAt < TimerInterval - 1e-6) return false;
                }
            }
            var msg = new EnemyStatesMsg { Full = full, State = current.Clone() };
            if (!send(msg))
            {
                needFull = true;
                return false;
            }
            if (lastSent == null) lastSent = current.Clone();
            else lastSent.CopyFrom(current);
            lastSentAt = now;
            needFull = false;
            Sent++;
            return true;
        }
    }
}
