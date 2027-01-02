using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Kidnapper hooks (plus-plan P2, step 2): host visible-step postfixes for KidnapperManager and
    /// KidnapperNewBehaviour. Guest kill-switch prefixes use <see cref="GuestSchedulers.SkipPrefix"/>.
    /// </summary>
    internal static class KidnapperPatches
    {
        // KidnapperManager.AddKidnapperPowerEvent()
        public static void PowerEventPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            if (KidnapperAdapter.IsDisabled() || KidnapperAdapter.IsVengeanceKilled()) return;
            KidnapperAdapter.ResetBlackoutWalkSeen();
            OperatorFeed.Add(ThreatKind.Kidnapper, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperBlackout);
        }

        // KidnapperManager.KidnapperPass()
        public static void PassPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Kidnapper, ThreatPhase.End);
        }

        // KidnapperManager.Jumps_PCJump()
        public static void PcStalkPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Kidnapper, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperPcStalk);
        }

        // KidnapperManager.Jumps_POKI()
        public static void DoorAmbushPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Kidnapper, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperDoorAmbush);
        }

        // KidnapperNewBehaviour.UnstageInsideJumpscare()
        public static void UnstagePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            if (KidnapperAdapter.ConsumeBlackoutWalkSeen())
                OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperBlackoutLeave);
            OperatorFeed.Add(ThreatKind.Kidnapper, ThreatPhase.End);
        }

        // KidnapperNewBehaviour.ExecPCAnimation()
        public static void PcJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperPcJump);
        }

        // KidnapperNewBehaviour.ExecOutsideAnimation()
        public static void DoorJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Kidnapper, ThreatStep.KidnapperDoorJump);
        }
    }
}
