using System.Reflection;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Delfalco hooks (plus-plan P2, step 6): guest kill-switch prefixes and host visible-step postfixes for
    /// DelfalcoBehaviour. Uses <c>object</c> parameters so no WTTG2+ type is referenced at compile time.
    /// </summary>
    internal static class DelfalcoPatches
    {
        static bool SkipOnGuest(MethodBase m, out bool state)
        {
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(m))
            {
                state = false;
                GuestSchedulers.Count(m);
                return true;
            }
            state = false;
            return false;
        }

        // DelfalcoBehaviour.StairCaseDoorOpened(int)
        public static bool StairDoorPrefix(MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && GameCompat.HasEnemy((ENEMY_STATE)EnemySet.Delfalco);
            return true;
        }

        public static void StairDoorPostfix(bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (GameCompat.HasEnemy((ENEMY_STATE)EnemySet.Delfalco))
            {
                OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.Start);
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoStairwellTrap);
            }
        }

        // DelfalcoBehaviour.ComeOutTheElevator()
        public static void ChasePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoChase);
        }

        // DelfalcoBehaviour.CamsOpened()
        public static bool CamsOpenedPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.HasAppearedOnCams(__instance);
            return true;
        }

        public static void CamsOpenedPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.HasAppearedOnCams(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoCamTrap);
        }

        // DelfalcoBehaviour.StartAlleywayPatrol()
        public static void AlleyPatrolPostfix()
        {
            if (!OperatorFeed.HostActive() || DelfalcoAdapter.IsVengeanceKilled()) return;
            OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoAlleyPatrol);
        }

        // DelfalcoBehaviour.AlleywayNoticePlayer()
        public static bool AlleyNoticePrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.NoticedAlley(__instance);
            return true;
        }

        public static void AlleyNoticePostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.NoticedAlley(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoAlleyChase);
        }

        // DelfalcoBehaviour.PlayerRanAway()
        public static void RanAwayPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.End);
        }

        // DelfalcoBehaviour.TriggerHomePatrol()
        public static bool HomePatrolPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.PatrolStarted(__instance);
            return true;
        }

        public static void HomePatrolPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.PatrolStarted(__instance))
            {
                OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.Start);
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoHomeApproach);
            }
        }

        // DelfalcoBehaviour.EnterMainRoom()
        public static bool EnterMainRoomPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.InApartment(__instance);
            return true;
        }

        public static void EnterMainRoomPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.InApartment(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoHomeSearch);
        }

        // DelfalcoBehaviour.WalkOut()
        public static void WalkOutPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoHomeLeave);
        }

        // DelfalcoBehaviour.DeSpawn(bool noFireWindow)
        public static void DeSpawnPostfix(bool noFireWindow)
        {
            if (!OperatorFeed.HostActive() || noFireWindow) return;
            OperatorFeed.Add(ThreatKind.Delfalco, ThreatPhase.End);
        }

        // DelfalcoBehaviour.TriggerChaseJump()
        public static bool ChaseKillPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.DuringChaseKill(__instance);
            return true;
        }

        public static void ChaseKillPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.DuringChaseKill(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoChaseKill);
        }

        // DelfalcoBehaviour.TriggerBehindJump()
        public static bool BehindKillPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.StagedKill(__instance);
            return true;
        }

        public static void BehindKillPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.StagedKill(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoBehindKill);
        }

        // DelfalcoBehaviour.TriggerDoorJump(Vector3)
        public static bool DoorKillPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && DelfalcoAdapter.DuringKill(__instance);
            return true;
        }

        public static void DoorKillPostfix(object __instance, bool __state)
        {
            if (!OperatorFeed.HostActive() || __state) return;
            if (DelfalcoAdapter.DuringKill(__instance))
                OperatorFeed.Step(ThreatKind.Delfalco, ThreatStep.DelfalcoDoorKill);
        }
    }
}
