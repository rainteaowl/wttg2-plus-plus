using System.Reflection;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Breather-by-phone and Lucas's laser hooks (plus-plan P2, step 7, R171): guest kill-switch prefixes and
    /// host visible-step postfixes for PhoneBehaviour, PhoneManager, BreatherNightNightJumper, BreatherFloor8Trigger
    /// and LucasLaserManager. Uses <c>object</c> parameters so no WTTG2+ type is referenced at compile time.
    /// </summary>
    internal static class PhoneLaserPatches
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

        // PhoneBehaviour.Call()
        public static bool PhoneCallPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && PhoneLaserMirror.IsPrepCall(__instance);
            return true;
        }

        public static void PhoneCallPostfix(bool __state)
        {
            if (!OperatorFeed.HostActive() || !__state) return;
            OperatorFeed.Add(ThreatKind.Breather, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherPhoneRing);
        }

        // PhoneBehaviour.Answer()
        public static bool PhoneAnswerPrefix(object __instance, MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && PhoneLaserMirror.IsRinging(__instance);
            return true;
        }

        public static void PhoneAnswerPostfix(bool __state)
        {
            if (!OperatorFeed.HostActive() || !__state) return;
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherPhoneAnswered);
        }

        // PhoneManager.PlayerIgnoredCall()
        public static void PhoneIgnoredPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherPhoneIgnored);
        }

        // PhoneManager.DespawnMe() and ForceDespawnMe()
        public static void PhoneDespawnPostfix(object __instance)
        {
            if (!OperatorFeed.HostActive() || PhoneLaserMirror.PhoneKilled(__instance)) return;
            OperatorFeed.Add(ThreatKind.Breather, ThreatPhase.End);
        }

        // PhoneManager.StageBreatherKill()
        public static bool StageKillPrefix(MethodBase __originalMethod, out bool __state)
        {
            if (SkipOnGuest(__originalMethod, out __state)) return false;
            __state = OperatorFeed.HostActive() && !StateManager.BeingHacked;
            return true;
        }

        public static void StageKillPostfix(bool __state)
        {
            if (!OperatorFeed.HostActive() || !__state) return;
            OperatorFeed.Add(ThreatKind.Breather, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherPhoneKillArmed);
        }

        // BreatherNightNightJumper.TriggerJump()
        public static void NightNightJumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherNightNightJump);
        }

        // BreatherFloor8Trigger.ActivateJumpscare()
        public static void Floor8JumpPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Breather, ThreatStep.BreatherFloor8Jump);
        }

        // LucasLaserManager.SpawnLaser()
        public static void LaserSpawnPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.Hitman, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.Hitman, ThreatStep.HitmanLaserSweep);
        }

        // LucasLaserManager.DespawnLucasLaser()
        public static void LaserDespawnPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Hitman, ThreatStep.HitmanLaserGone);
            // DespawnLucasLaser ends the hitman's visit through HitManManager.LaserDespawned (it drops the mutex, not DeSpawn):
            // end it here, as laserActive is already false, rather than wait for the mutex reconcile (R172)
            OperatorFeed.Add(ThreatKind.Hitman, ThreatPhase.End);
        }

        // LucasLaserManager.ExplodeGameOver()
        public static void LaserKillPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.Hitman, ThreatStep.HitmanLaserKill);
        }
    }
}
