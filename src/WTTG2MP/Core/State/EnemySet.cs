using System;
using System.Collections.Generic;

namespace WTTG2MP.Core.State
{
    /// <summary>
    /// A set of enemies as bits, one per ENEMY_STATE value. WTTG2+ can hold several enemies at once; IDLE (0) and LOCKED (6) are
    /// no enemies and never in a set.
    /// </summary>
    public static class EnemySet
    {
        /// <summary>The original game's enemies (1 to 5).</summary>
        public const uint Original = 0x3E;
        const uint NoEnemies = 1u << ThreatBoard.EnemyIdle | 1u << ThreatBoard.EnemyLocked;
        /// <summary>The first enemy of WTTG2+ in its ENEMY_STATE.</summary>
        public const byte FirstPlus = 7;

        // WTTG2+'s ENEMY_STATE values (above LOCKED = 6).
        public const byte BombMaker = 7;
        public const byte Tanner = 8;
        public const byte Kidnapper = 9;
        public const byte Executioner = 10;
        public const byte Delfalco = 11;
        public const byte NewNoir = 12;

        /// <summary>WTTG2+ enemies with P2 adapters and ThreatEvents (expanded one enemy at a time through P2).</summary>
        public const uint PlusTracked = (1u << Executioner) | (1u << Kidnapper) | (1u << Tanner) | (1u << BombMaker) | (1u << NewNoir) | (1u << Delfalco);

        public static uint Of(byte state) { return state <= WorldState.MaxEnemyState ? Clean(1u << state) : 0; }

        public static uint Clean(uint set) { return set & ~NoEnemies; }

        public static bool Has(uint set, byte state) { return (set & Of(state)) != 0; }

        public static int Count(uint set)
        {
            int n = 0;
            for (; set != 0; set &= set - 1) n++;
            return n;
        }

        /// <summary>The operator's name for an enemy of WTTG2+.</summary>
        public static string PlusName(byte state)
        {
            switch (state)
            {
                case BombMaker: return "The Bomb Maker";
                case Tanner: return "Tanner";
                case Kidnapper: return "The Kidnapper";
                case Executioner: return "The Executioner";
                case Delfalco: return "Delfalco";
                case NewNoir: return "The new Noir";
                default: return "A stranger";
            }
        }

        /// <summary>"Tanner is here", "Tanner and Delfalco are here"; null without an enemy of WTTG2+ in the set.</summary>
        public static string PlusBanner(uint set)
        {
            return PlusBanner(set, null);
        }

        /// <summary>
        /// The same, letting a P2 enemy with a known step supply its own banner phrase while any other active WTTG2+ enemies
        /// keep the combined "&lt;names&gt; is/are here" phrasing.
        /// </summary>
        public static string PlusBanner(uint set, Func<byte, string> stepPhrase)
        {
            var custom = new List<string>();
            var plain = new List<string>();
            for (byte s = FirstPlus; s <= WorldState.MaxEnemyState; s++)
            {
                if (!Has(set, s)) continue;
                string phrase = stepPhrase != null ? stepPhrase(s) : null;
                if (!string.IsNullOrEmpty(phrase)) custom.Add(phrase);
                else plain.Add(PlusName(s));
            }
            if (plain.Count > 0)
                custom.Add(string.Join(" and ", plain.ToArray()) + (plain.Count == 1 ? " is here" : " are here"));
            if (custom.Count == 0) return null;
            return string.Join(" - ", custom.ToArray());
        }
    }
}
