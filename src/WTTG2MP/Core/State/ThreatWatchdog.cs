namespace WTTG2MP.Core.State
{
    /// <summary>
    /// The host's safety net for the game state that drives the operator's banner and refusals (the enemy mutex and the
    /// breaker lock-out). A threat may hold them as long as something of it is in the world or the game waits for the hacker
    /// (power off after a trip, the doll maker's trigger in the apartment); a hold with neither for <see cref="Limit"/> seconds,
    /// and no threat event in that time, is stale: a path the game never finishes (the doll maker's visit that started while
    /// the hacker was away from the PC, 11 Oct 2026). The caller then releases the game's state.
    /// </summary>
    public sealed class ThreatWatchdog
    {
        /// <summary>Seconds of real time a hold may last with nothing behind it.</summary>
        public double Limit = 300.0;

        byte heldState;
        bool heldLock;
        double since = -1;

        public bool Holding { get { return since >= 0; } }

        /// <summary>Seconds the current hold has had nothing behind it (0 when none).</summary>
        public double StaleFor(double now) { return since >= 0 ? now - since : 0; }

        /// <summary>
        /// One look at the game: true when the hold (<paramref name="enemyState"/> not idle or the night's end, or the
        /// lock-out) has had nothing behind it for <see cref="Limit"/> seconds. The timer restarts when the hold changes.
        /// </summary>
        public bool Stale(byte enemyState, bool lockedOut, bool somethingInWorld, bool waitingOnHacker, double now)
        {
            bool held = (enemyState != ThreatBoard.EnemyIdle && enemyState != ThreatBoard.EnemyLocked) || (lockedOut && enemyState != ThreatBoard.EnemyLocked);
            if (!held || somethingInWorld || waitingOnHacker)
            {
                since = -1;
                return false;
            }
            if (since < 0 || enemyState != heldState || lockedOut != heldLock)
            {
                heldState = enemyState;
                heldLock = lockedOut;
                since = now;
                return false;
            }
            return now - since >= Limit;
        }

        /// <summary>A threat event (a start, a step): the threat is moving, the timer restarts.</summary>
        public void Progress(double now)
        {
            if (since >= 0) since = now;
        }

        public void Reset() { since = -1; }

        /// <summary>
        /// Whether releasing a stale hold should keep the save lock for now because WTTG2+ still has another active enemy
        /// bit (R176). On the original game, or when no enemy bit remains, the save lock clears at once.
        /// </summary>
        public static bool KeepSaveLock(bool plus, uint remainingEnemies)
        {
            return plus && remainingEnemies != 0u;
        }

        /// <summary>
        /// Whether a save lock deferred during an earlier watchdog release can now be cleared: the flag is set, the enemy
        /// state is idle (not <see cref="ThreatBoard.EnemyLocked"/>), no power lock-out is held, and no active enemy bits
        /// remain (R176).
        /// </summary>
        public static bool CanClearDeferredSaveLock(bool pending, byte enemyState, bool lockedOut, uint activeEnemies)
        {
            return pending && enemyState == ThreatBoard.EnemyIdle && !lockedOut && activeEnemies == 0u;
        }

        /// <summary>
        /// Whether a watchdog release of <paramref name="releasedEnemyState"/> should end <paramref name="kind"/> in
        /// <see cref="ThreatTracker"/>. On WTTG2+ when a specific enemy bit was released, only threats backed by that bit
        /// end so concurrent threats stay intact; otherwise (original game, or a power-lock-out-only release) every
        /// running threat ends (R176).
        /// </summary>
        public static bool ShouldEndThreat(bool plus, byte releasedEnemyState, ThreatKind kind)
        {
            if (plus && releasedEnemyState != ThreatBoard.EnemyIdle && releasedEnemyState != ThreatBoard.EnemyLocked)
                return ThreatBoard.EnemyStateOf(kind) == releasedEnemyState;
            return true;
        }
    }
}
