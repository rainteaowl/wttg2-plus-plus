using WTTG2MP.Core.State;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ New Noir pair hooks (plus-plan P2, step 5): host visible-step postfixes for FemaleNoirBehavior and
    /// MaleNoirBehavior. Guest kill-switch prefixes use <see cref="GuestSchedulers.SkipPrefix"/>.
    /// </summary>
    internal static class NewNoirPatches
    {
        // FemaleNoirBehavior.SpawnOnAlleywayEntry()
        public static void AlleySpawnPostfix()
        {
            if (!OperatorFeed.HostActive() || !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.NewNoir)) return;
            OperatorFeed.Add(ThreatKind.NewNoir, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirAlley);
        }

        // FemaleNoirBehavior.Stage8thFloor() and Spawn8thFloor()
        public static void Floor8Postfix()
        {
            if (!OperatorFeed.HostActive() || !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.NewNoir)) return;
            OperatorFeed.Add(ThreatKind.NewNoir, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirFloor8);
        }

        // FemaleNoirBehavior.BeginMinigame()
        public static void ComeCloserPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirComeCloser);
        }

        // FemaleNoirBehavior.TriggerHeadTilt()
        public static void HeadTiltPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirHeadTilt);
        }

        // FemaleNoirBehavior.TriggerTooCloseKill()
        public static void TooClosePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirTooClose);
        }

        // FemaleNoirBehavior.TriggerBehindJump()
        public static void FemaleJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirFemaleJump);
        }

        // MaleNoirBehavior.Stage8thFloorHallwayJump()
        public static void MaleHallwayPostfix()
        {
            if (!OperatorFeed.HostActive() || !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.NewNoir)) return;
            OperatorFeed.Add(ThreatKind.NewNoir, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirMaleHallway);
        }

        // MaleNoirBehavior.TriggerBehindJump() and Trigger8thFloorHallwayJump()
        public static void MaleJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.NewNoir, ThreatStep.NewNoirMaleJump);
        }
    }
}
