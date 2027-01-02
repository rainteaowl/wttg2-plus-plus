using System.Reflection;
using UnityEngine;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Executioner hooks (plus-plan P2, step 1): guest kill-switch prefixes and host visible-step postfixes for
    /// EXEManager, EXEAHOManager and WalkingEXE. Uses <c>object</c> parameters so no WTTG2+ type is referenced at compile time.
    /// </summary>
    internal static class ExecutionerPatches
    {
        static float patrolStartedAt = -1000f;

        public static void OnWorldReset()
        {
            patrolStartedAt = -1000f;
        }

        // EXEManager.Spawn()
        public static void SpawnPostfix(object __instance)
        {
            if (!OperatorFeed.HostActive() || __instance == null) return;
            if (!ExecutionerAdapter.IsManagerActive(__instance) || ExecutionerAdapter.IsVengeanceKilled()) return;
            patrolStartedAt = Time.time;
            OperatorFeed.Add(ThreatKind.Executioner, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerHallEnter);
        }

        // EXEManager.DeSpawn()
        public static void DeSpawnPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            patrolStartedAt = -1000f;
            OperatorFeed.Add(ThreatKind.Executioner, ThreatPhase.End);
        }

        // EXEAHOManager.MoveMeToElevator(float)
        public static void MoveMeToElevatorPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerWhistle);
        }

        // EXEAHOManager.MoveMeToStairwayDoor(float): first call is at Spawn (t = 0), second call is patrol leave.
        public static void MoveMeToStairwayPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            if (patrolStartedAt >= 0f && Time.time - patrolStartedAt > 1f)
                OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerHallLeave);
        }

        // WalkingEXE.stageMe()
        public static void WalkingStagePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerHallWalk);
        }

        // EXEManager.TriggerJump()
        public static bool TriggerJumpPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(__originalMethod))
            {
                __state = false;
                GuestSchedulers.Count(__originalMethod);
                return false;
            }
            __state = OperatorFeed.HostActive() && ExecutionerAdapter.IsJumpTriggered(__instance);
            return true;
        }

        public static void TriggerJumpPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (ExecutionerAdapter.IsJumpTriggered(__instance))
                OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerAlerted);
        }

        // EXEManager.ComputerJump()
        public static void ComputerJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerDeskJump);
        }

        // EXEManager.DoorKickKill()
        public static void DoorKickKillPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerDoorKick);
        }

        // EXEManager.PunchPlayer()
        public static bool PunchPlayerPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(__originalMethod))
            {
                __state = false;
                GuestSchedulers.Count(__originalMethod);
                return false;
            }
            __state = OperatorFeed.HostActive() && ExecutionerAdapter.IsPunchArmed(__instance);
            return true;
        }

        public static void PunchPlayerPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || !__state) return;
            if (!ExecutionerAdapter.IsPunchArmed(__instance))
                OperatorFeed.Step(ThreatKind.Executioner, ThreatStep.ExecutionerPunch);
        }
    }
}
