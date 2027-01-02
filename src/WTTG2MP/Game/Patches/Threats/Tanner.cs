using System.Reflection;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Tanner hooks (plus-plan P2, step 3): guest kill-switch prefixes and host visible-step postfixes for
    /// TannerManager and TannerBehaviour. Uses <c>object</c> parameters so no WTTG2+ type is referenced at compile time.
    /// </summary>
    internal static class TannerPatches
    {
        // TannerManager.StageWindowPeak()
        public static void WindowKnockPostfix(object __instance)
        {
            if (!OperatorFeed.HostActive() || GameCompat.Difficulty == GameDifficulty.Casual) return;
            if (!TannerAdapter.IsManagerActive(__instance) || !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.Tanner)) return;
            OperatorFeed.Add(ThreatKind.Tanner, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerWindowKnock);
        }

        // TannerManager.TriggerWindowPeak()
        public static void WindowPeekPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerWindowPeek);
        }

        // TannerManager.ExitWindowPeak()
        public static void WindowLeavePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerWindowLeave);
        }

        // TannerManager.Spawn()
        public static void HallApproachPostfix(object __instance)
        {
            if (!OperatorFeed.HostActive()) return;
            if (!TannerAdapter.IsManagerActive(__instance) || !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.Tanner)) return;
            OperatorFeed.Add(ThreatKind.Tanner, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerHallApproach);
        }

        // TannerManager.PlayerEnteredPeepHole()
        public static bool PeepHolePrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(__originalMethod))
            {
                __state = false;
                GuestSchedulers.Count(__originalMethod);
                return false;
            }
            __state = OperatorFeed.HostActive() && TannerAdapter.IsHunting(__instance);
            return true;
        }

        public static void PeepHolePostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || !__state) return;
            if (!TannerAdapter.IsHunting(__instance))
                OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerPeepholeScare);
        }

        // TannerManager.KeypadDespawnTanner()
        public static void KeypadBlockedPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerKeypadBlocked);
        }

        // TannerManager.StageComputerJump()
        public static void DeskStalkPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerDeskStalk);
        }

        // TannerManager.StageKickMainDoorJump()
        public static void DoorStalkPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerDoorStalk);
        }

        // TannerBehaviour.TriggerComputerJump()
        public static void DeskJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerDeskJump);
        }

        // TannerBehaviour.TriggerRushPlayerJump()
        public static void DoorJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Tanner, ThreatStep.TannerDoorJump);
        }

        // TannerManager.DeSpawn()
        public static void DeSpawnPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Tanner, ThreatPhase.End);
        }
    }
}
