using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using WTTG2MP.Core.Avatar;
using WTTG2MP.Game.Patches;
using WTTG2MP.Game.Patches.Threats;

namespace WTTG2MP.Game
{
    /// <summary>One game member the mod depends on: a Harmony target, or a member read/written by reflection.</summary>
    internal sealed class HookTarget
    {
        public string Id;
        public string Purpose;
        public Func<MemberInfo> Resolve;
        public MethodInfo Prefix;
        public MethodInfo Postfix;

        public MemberInfo Resolved;
        public string Error;
        public bool Patched;
        /// <summary>An enum value Core copies (<see cref="HookTargets.AvatarEnumProblem"/>).</summary>
        public bool AvatarEnum;

        public bool IsPatch { get { return Prefix != null || Postfix != null; } }
    }

    /// <summary>
    /// Every Harmony target and reflected member in one table (plan 1.7). <see cref="Audit"/> resolves all of them at
    /// plugin start and logs any missing one, so a game update or a typo fails loudly instead of silently.
    /// </summary>
    internal static class HookTargets
    {
        public static readonly List<HookTarget> All = Build();

        static List<HookTarget> Build()
        {
            var l = new List<HookTarget>();

            // Save isolation (plan 1.6).
            l.Add(Patch(typeof(DataManager), "WriteData", "block disk writes for the guest / isolated worlds",
                typeof(SavePatches), "WriteDataPrefix", null));
            l.Add(Patch(typeof(DataManager), "ClearGameData", "block save deletion for the guest / isolated worlds",
                typeof(SavePatches), "ClearGameDataPrefix", null));
            l.Add(Patch(typeof(TitleManager), "loadGame", "force an isolated world whenever a guest starts a game",
                typeof(SavePatches), "LoadGamePrefix", null));
            l.Add(Field(typeof(DataManager), "_dataLookUp", "replaced by an empty lookup for isolated worlds"));
            l.Add(Field(typeof(DataManager), "_gameFileName", "the save file (the smoke's untouched-save check)"));
            l.Add(GameCompat.Plus ? Field(GameCompat.PlusMenuType, "Ins", "auto start: the title menu singleton")
                : Field(typeof(TitleMainMenuHook), "Ins", "auto start: the title menu singleton"));
            l.Add(GameCompat.Plus ? Method(GameCompat.PlusMenuType, "DismissMenu", "auto start: the title menu goes away")
                : Method(typeof(TitleMainMenuHook), "Dismiss", "auto start: the title menu goes away"));
            l.Add(Field(typeof(DataManager), "_continueFile", "set false for isolated worlds"));
            // mode D (plan M8 + M9 step 2): the remote pause raises the game's own pause events (not patched); its menu is hidden
            l.Add(Field(typeof(PauseManager), "GamePaused", "versus: the rival's pause raises the game's pause event"));
            l.Add(Field(typeof(PauseManager), "GameUnPaused", "versus: the end of the rival's pause raises the game's unpause event"));
            l.Add(Field(typeof(PauseMenuHook), "Ins", "versus: the game's pause menu hidden under the rival's pause card"));
            // mode D's coin guard (owner answer 10 Nov 2026, review M8 H-1): the ledger follows the game's own coin paths
            l.Add(Patch(GameCompat.CurrencyType, "SetCurrency", "versus: the coin guard follows the stage's coins",
                typeof(Modes.Versus.CoinGuard), "SetPrefix", null));
            l.Add(Patch(GameCompat.CurrencyType, "AddCurrency", "versus: the coin guard follows the game's (and the refunds') coins",
                typeof(Modes.Versus.CoinGuard), "AddPrefix", null));
            l.Add(Patch(GameCompat.CurrencyType, "RemoveCurrency", "versus: the coin guard follows purchases, losses and payments",
                typeof(Modes.Versus.CoinGuard), "RemovePrefix", null));
            l.Add(Patch(GameCompat.CurrencyType, "AddPendingCurrency", "versus: the coin guard follows the remote VPNs' coins",
                typeof(Modes.Versus.CoinGuard), "PendingPrefix", null));
            l.Add(Patch(GameCompat.CurrencyType, "processPendingCurrency", "versus: the coin guard follows the pending coins' payment",
                typeof(Modes.Versus.CoinGuard), "PayPendingPrefix", null));
            l.Add(Field(GameCompat.CurrencyType, "_currentCurrenyAMT", "versus smoke: a trainer's write of the coin counter"));
            l.Add(Field(GameCompat.CurrencyType, "_pendingCurrencyAMT", "versus: the pending coins the game's tick pays"));
            l.Add(Method(GameCompat.CurrencyType, "updateCurrencyText", "versus: the coin counter's text rolls back after a take-back"));
            // mode D's police tip-off (owner answer 10 Nov 2026, review M8 H-2): the roll at the trace's end, chance raised once
            l.Add(PatchBoth(typeof(PoliceManager), "attemptAttack", "versus: a tipped-off police roll at the trace's end",
                typeof(Modes.Versus.PoliceTipOff), "AttemptPrefix", "AttemptPostfix"));
            l.Add(Field(typeof(PoliceManager), "currentActiveWifiNetwork", "versus: the network whose roll the tip-off raises"));
            // Pause (plan 1.6, D14).
            l.Add(Patch(typeof(PauseManager), "Update", "guest cannot pause; Esc opens the mod menu",
                typeof(PausePatches), "UpdatePrefix", null));
            l.Add(Patch(typeof(CursorManager), "DisableCursor", "the operator console keeps the mouse free",
                typeof(CursorPatches), "DisableCursorPrefix", null));

            // The game's microphone check: off in a session unless the host's switch (owner answer 23 Oct 2026).
            if (!GameCompat.Plus) // WTTG2+ removed the microphone check
                l.Add(Patch(typeof(MicManager), "gameLive", "the game opens the microphone only with the Mic option: off in a session",
                    typeof(MicCheck), "GameLivePrefix", null));
            l.Add(new HookTarget
            {
                Id = "DataManager.WriteOptionData",
                Purpose = "the options file keeps the player's own Mic value while a session overrides it in memory",
                Resolve = () => AccessTools.Method(typeof(DataManager), "WriteOptionData"),
                Prefix = AccessTools.Method(typeof(MicCheck), "WriteOptionDataPrefix"),
                Postfix = AccessTools.Method(typeof(MicCheck), "WriteOptionDataPostfix"),
            });
            l.Add(Field(typeof(OptionDataHook), "Ins", "the game's options in a world (Mic)"));
            l.Add(Property(typeof(Options), "Mic", "the game's microphone check (Lucas' search, the hiding mic meter)"));

            // Session lifecycle.
            l.Add(Patch(typeof(GameManagerHook), "OnDestroy", "game world torn down",
                typeof(LifecyclePatches), "GameManagerHookOnDestroyPostfix", "postfix"));
            l.Add(Event(typeof(StageManager), "TheGameIsLive", "world is live"));
            l.Add(Method(typeof(TitleManager), "DismissTitle", "auto start of New Game"));
            l.Add(Field(typeof(TitleManager), "Ins", "title screen singleton"));

            // Esc skips the intro (IntroSkip).
            l.Add(Field(typeof(SplashManager), "startActive", "splash logo not started yet (intro skip)"));
            l.Add(Field(typeof(TitleManager), "stageTimeActive", "title still waiting to present (intro skip)"));
            l.Add(Method(typeof(TitleManager), "presentTitle", "start the title camera move now (intro skip)"));
            l.Add(Field(typeof(TitleHelpMeHook), "videoReadyToPlay", "the 'Help me' video about to play (intro skip)"));
            l.Add(Field(typeof(TitleHelpMeHook), "helpMeRawImage", "the 'Help me' video's picture (intro skip)"));

            // Avatar sources (no patch).
            l.Add(Field(typeof(roamController), "Ins", "local player root"));
            l.Add(Method(typeof(CameraManager), "Get", "main camera"));
            l.Add(Property(typeof(FlashLightBehaviour), "LightOn", "flashlight state"));
            l.Add(Property(typeof(StateManager), "PlayerState", "player state"));
            l.Add(Property(typeof(StateManager), "PlayerLocation", "player location"));
            // Core AvatarMotion's copies of the game's enum values (review M2), read from the installed game at run time
            // (a cast like (byte)PLAYER_STATE.BRACE is fixed when the mod is compiled and would not notice an update)
            l.Add(EnumValue(typeof(PLAYER_STATE), "DESK", AvatarMotion.StateDesk));
            l.Add(EnumValue(typeof(PLAYER_STATE), "COMPUTER", AvatarMotion.StateComputer));
            l.Add(EnumValue(typeof(PLAYER_STATE), "PEEPING", AvatarMotion.StatePeeping));
            l.Add(EnumValue(typeof(PLAYER_STATE), "HIDING", AvatarMotion.StateHiding));
            l.Add(EnumValue(typeof(PLAYER_STATE), "BRACE", AvatarMotion.StateBrace));
            l.Add(EnumValue(typeof(GAME_CONTROLLER_STATE), "IDLE", AvatarMotion.CtrlIdle));
            l.Add(EnumValue(typeof(GAME_CONTROLLER_STATE), "WALKING", AvatarMotion.CtrlWalking));
            l.Add(EnumValue(typeof(GAME_CONTROLLER_STATE), "RUNING", AvatarMotion.CtrlRunning));
            l.Add(EnumValue(typeof(GAME_CONTROLLER_STATE), "DUCKING", AvatarMotion.CtrlDucking));

            // Runtime facts dumped by the newgame smoke test.
            l.Add(Field(typeof(TimeKeeper), "secondsToMin", "clock speed (smoke dump)"));
            l.Add(Field(typeof(StageManager), "defaultController", "default controller (smoke dump)"));
            l.Add(Field(typeof(InteractionManager), "Layer", "interaction layer mask (smoke dump)"));
            l.Add(Field(typeof(baseController), "lockMouse", "mouse look lock while the mod menu is open"));
            l.Add(Field(typeof(baseController), "lockControl", "movement lock while the mod menu is open"));
            l.Add(Field(typeof(InteractionManager), "lockInteraction", "click lock while the mod menu is open"));

            // Steam (M11): is the game's Steam up, without creating its SteamManager ourselves.
            l.Add(Field(typeof(SteamManager), "s_instance", "Steam availability check for the Steam lobby"));

            // M2 guest kill-switch (plan 1.7): prefix-false on the guest only.
            Skip(l, typeof(TimeKeeper), "updateClock", "guest clock follows the host (also no time's-up or autosave of its own)");
            Skip(l, typeof(HitManManager), "stageHitmanPatrol", "no hitman on the guest");
            Skip(l, typeof(HitManManager), "keyWasDiscovered", "guest keys do not arm the hitman");
            Skip(l, typeof(HitManManager), "threatsActivated", "threat grace timer");
            Skip(l, typeof(CultManager), "attemptSpawn", "no cult normal spawn on the guest");
            if (!GameCompat.Plus) // WTTG2+ removed the calls
            {
                Skip(l, typeof(TutorialManager), "presentStartCall", "no tutorial call from Adam on the guest (nobody can answer it, it rang for ever)");
                Skip(l, typeof(TutorialManager), "PresentProductCall", "no product tutorial call on the guest");
            }
            Skip(l, typeof(CultManager), "powerWentOff", "no cult dark spawn on the guest");
            if (!GameCompat.Plus) Skip(l, typeof(CultManager), "attemptLightJump", "no cult lights-out jump on the guest");
            Skip(l, typeof(CultManager), "threatsActivated", "threat grace timer (also the forced-spawn timer)");
            Skip(l, typeof(CultManager), "keyWasDiscovered", "guest keys do not arm the cult");
            Skip(l, typeof(DollMakerManager), "triggerDollMakerSpawn", "no doll maker visit on the guest");
            Skip(l, typeof(DollMakerManager), "triggerMarkerTimesUp", "no doll maker kill on the guest");
            Skip(l, typeof(DollMakerManager), "forcePowerTrip", "no doll maker power trip on the guest");
            Skip(l, typeof(DollMakerManager), "rePlaceMarker", "no doll maker marker on the guest");
            Skip(l, typeof(DollMakerManager), "ReleaseTheDollMaker", "the doll maker is released on the host only");
            Skip(l, typeof(DollMakerManager), "threatsActivated", "threat grace timer");
            Skip(l, typeof(PoliceManager), "Update", "no police trace on the guest");
            Skip(l, typeof(PoliceManager), "threatsActivated", "threat grace timer");
            Skip(l, typeof(BreatherManager), "PlayerSpawnedToDeadDrop", "no breather roll on the guest");
            Skip(l, typeof(BreatherManager), "threatsActivated", "threat grace timer");
            Skip(l, typeof(PowerBehaviour), "Update", "no random blackout on the guest");
            Skip(l, typeof(PowerBehaviour), "threatsActivated", "threat grace timer");
            Skip(l, typeof(HackerManager), "Update", "no hacker attack on the guest");
            Skip(l, typeof(HackerManager), "RollHack", "no hacker roll on the guest");
            Skip(l, typeof(HackerManager), "activateThreats", "threat grace timer");
            Skip(l, typeof(VirusManager), "Update", "no virus ticks on the guest");
            l.Add(Patch(typeof(SteamSlinger), "UnlockSteamAchievement", "replayed host events unlock no achievements",
                typeof(GuestSchedulers), "AchievementPrefix", null));

            // WTTG2+'s own killers, timers, statistics and stream events (plus-plan P0). Its Kidnapper roll in the power and the
            // rotation at the dead drop sit in PowerBehaviour.Update and BreatherManager.PlayerSpawnedToDeadDrop, skipped above.
            if (GameCompat.Plus)
            {
                SkipPlus(l, "BombMakerManager", "no Bomb Maker of its own", "Update", "ReleaseTheBombMaker", "ReleaseTheBombMakerInstantly",
                    "ReleaseTheBombMakerFastDBG", "BombMakerPresence", "TriggerAutoPCLeave");
                l.Add(PlusHook("BombMakerManager", "triggerSulphurTimesUp", "WTTG2+ P2: guest skip; host Bomb Maker sulphur check",
                    typeof(BombMakerPatches), "SulphurTimesUpPrefix", "SulphurTimesUpPostfix"));
                l.Add(PlusSkipAndPost("BombMakerManager", "triggerBombMakerKill", "WTTG2+ P2: guest skip; host Bomb Maker ambush armed",
                    typeof(BombMakerPatches), "KillArmedPostfix"));
                l.Add(PlusSkipAndPost("BombMakerManager", "ClearPresenceState", "WTTG2+ P2: guest skip; host Bomb Maker presence end",
                    typeof(BombMakerPatches), "ClearPresencePostfix"));
                l.Add(PlusHook("BombMakerManager", "PlayLaugh", "WTTG2+ P2: host Bomb Maker laugh cue",
                    typeof(BombMakerPatches), null, "LaughPostfix"));
                l.Add(PlusHook("BombMakerManager", "PlayExplosion", "WTTG2+ P2: host Bomb Maker distant explosion 1 cue",
                    typeof(BombMakerPatches), null, "Explosion1Postfix"));
                l.Add(PlusHook("BombMakerManager", "PlayExplosion2", "WTTG2+ P2: host Bomb Maker distant explosion 2 cue",
                    typeof(BombMakerPatches), null, "Explosion2Postfix"));
                l.Add(PlusSkipAndPost("BombMakerDeskPresence", "AddComputerPresence", "WTTG2+ P2: guest skip; host Bomb Maker presence armed",
                    typeof(BombMakerPatches), "PresenceArmedPostfix"));
                l.Add(PlusSkipAndPost("BombMakerDeskPresence", "TriggerPresence", "WTTG2+ P2: guest skip; host Bomb Maker presence talk",
                    typeof(BombMakerPatches), "PresenceTalkPostfix"));
                SkipPlus(l, "BombMakerDeskJumper", "no Bomb Maker PC kill of its own", "AddComputerJump");
                l.Add(PlusSkipAndPost("BombMakerDeskJumper", "TriggerJump", "WTTG2+ P2: guest skip; host Bomb Maker PC kill",
                    typeof(BombMakerPatches), "PcKillPostfix"));
                SkipPlus(l, "BombMakerBehaviour", "no Bomb Maker door kill of its own", "StageBombMakerOutsideKill", "stageApartmentJump", "stageFloor8Jump", "stageFloor1Jump");
                l.Add(PlusHook("BombMakerApartmentJump", "ShoulderRotate", "WTTG2+ P2: host Bomb Maker main door kill",
                    typeof(BombMakerPatches), null, "DoorKillPostfix"));
                l.Add(PlusHook("BombMakerBehindJump", "ElbowRot", "WTTG2+ P2: host Bomb Maker hallway kill",
                    typeof(BombMakerPatches), null, "HallKillPostfix"));
                l.Add(PlusHook("HitmanBehaviour", "GunFlashBombMaker", "WTTG2+ P2: host Bomb Maker gunshot cue",
                    typeof(BombMakerPatches), null, "GunshotPostfix"));
                l.Add(Property(typeof(EnemyManager), "BombMakerManager", "WTTG2+ P2: Bomb Maker manager singleton"));
                l.Add(PlusProp("BombMakerManager", "IsBombMakerActive", "WTTG2+ P2: Bomb Maker released state"));
                foreach (string f in new[] { "SulphurTaken", "sulphurActive", "sulphurTimeStamp", "sulphurWindow", "packageHub", "explosionHub1", "explosionHub2" })
                    l.Add(PlusField("BombMakerManager", f, "WTTG2+ P2: Bomb Maker timer and audio hubs"));
                foreach (string f in new[] { "ArmBM", "hub" })
                    l.Add(PlusField("BombMakerPresenceGunJump", f, "WTTG2+ P2: Bomb Maker desk presence arm and hub"));
                foreach (string f in new[] { "BMNeck", "BMShoulder", "MouthTalkHub" })
                    l.Add(PlusField("BombMakerYoureUseless", f, "WTTG2+ P2: Bomb Maker PC kill bones and hub"));
                l.Add(PlusField("BombMakerApartmentJump", "shoulderBM", "WTTG2+ P2: Bomb Maker apartment kill bone"));
                l.Add(PlusField("BombMakerBehindJump", "elbowBM", "WTTG2+ P2: Bomb Maker hallway kill bone"));
                l.Add(PlusField("BombMakerRecolorer", "chosenMat", "WTTG2+ P2: Bomb Maker suit material"));
                foreach (string f in new[] { "BombMakerPresence", "BombMakerPCKill", "BombMakerApartmentJump", "BombMakerHallwayJump" })
                    l.Add(PlusField("CustomObjectLookUp", f, "WTTG2+ P2: Bomb Maker mirror puppet prefabs"));
                foreach (string f in new[] { "bombmaker", "bombmakertalk", "explosion", "youreuseless" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: Bomb Maker audio cues"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "BOMB_MAKER", Core.State.EnemySet.BombMaker, "WTTG2+ P2: Bomb Maker enemy state id"));
                SkipPlus(l, "KidnapperManager", "no Kidnapper of its own", "Update", "ReleaseKidnapper", "ExecutePowerOffEvent", "Jumps_PIKO");
                l.Add(PlusSkipAndPost("KidnapperManager", "AddKidnapperPowerEvent", "WTTG2+ P2: guest skip; host Kidnapper blackout start",
                    typeof(KidnapperPatches), "PowerEventPostfix"));
                l.Add(PlusHook("KidnapperManager", "KidnapperPass", "WTTG2+ P2: host Kidnapper lights check pass",
                    typeof(KidnapperPatches), null, "PassPostfix"));
                l.Add(PlusSkipAndPost("KidnapperManager", "Jumps_PCJump", "WTTG2+ P2: guest skip; host Kidnapper PC stalk",
                    typeof(KidnapperPatches), "PcStalkPostfix"));
                l.Add(PlusSkipAndPost("KidnapperManager", "Jumps_POKI", "WTTG2+ P2: guest skip; host Kidnapper door ambush",
                    typeof(KidnapperPatches), "DoorAmbushPostfix"));
                SkipPlus(l, "KidnapperNewBehaviour", "no Kidnapper kill of its own", "AddJump", "AddOutsideJump", "PunchPlayer");
                l.Add(PlusSkipAndPost("KidnapperNewBehaviour", "ExecPCAnimation", "WTTG2+ P2: guest skip; host Kidnapper PC jump",
                    typeof(KidnapperPatches), "PcJumpPostfix"));
                l.Add(PlusSkipAndPost("KidnapperNewBehaviour", "ExecOutsideAnimation", "WTTG2+ P2: guest skip; host Kidnapper door jump",
                    typeof(KidnapperPatches), "DoorJumpPostfix"));
                l.Add(PlusHook("KidnapperNewBehaviour", "UnstageInsideJumpscare", "WTTG2+ P2: host Kidnapper blackout end",
                    typeof(KidnapperPatches), null, "UnstagePostfix"));
                l.Add(Property(typeof(EnemyManager), "KidnapperManager", "WTTG2+ P2: Kidnapper manager singleton"));
                foreach (string f in new[] { "kidnapperTimerActive", "kidnapperTimeStamp", "kidnapperWindow",
                    "theAho", "myAho", "KidnapperTime", "CanDoom", "LeftHiding", "stairwayVector" })
                    l.Add(PlusField("KidnapperManager", f, "WTTG2+ P2: Kidnapper state and moving audio hub"));
                foreach (string f in new[] { "Ins", "myAnimator", "myAHO" })
                    l.Add(PlusField("KidnapperNewBehaviour", f, "WTTG2+ P2: Kidnapper figure and voice hub"));
                foreach (string f in new[] { "TheSource", "NothingHere", "KidnapperFootstep1", "KidnapperFootstep2", "KidnapperFootstep3",
                    "kidnapperjump", "kidnapperline", "punch" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: Kidnapper audio cues"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "KIDNAPPER", Core.State.EnemySet.Kidnapper, "WTTG2+ P2: Kidnapper enemy state id"));
                SkipPlus(l, "EXEManager", "no Executioner of its own", "Update", "ReleaseExecutor", "StagePatrol");
                l.Add(PlusSkipAndPost("EXEManager", "Spawn", "WTTG2+ P2: guest skip; host Executioner patrol start",
                    typeof(ExecutionerPatches), "SpawnPostfix"));
                l.Add(PlusSkipAndPost("EXEManager", "DeSpawn", "WTTG2+ P2: guest skip; host Executioner patrol end",
                    typeof(ExecutionerPatches), "DeSpawnPostfix"));
                l.Add(PlusHook("EXEManager", "TriggerJump", "WTTG2+ P2: guest skip; host Executioner alerted at PC",
                    typeof(ExecutionerPatches), "TriggerJumpPrefix", "TriggerJumpPostfix"));
                l.Add(PlusSkipAndPost("EXEManager", "ComputerJump", "WTTG2+ P2: guest skip; host Executioner desk jump",
                    typeof(ExecutionerPatches), "ComputerJumpPostfix"));
                l.Add(PlusSkipAndPost("EXEManager", "DoorKickKill", "WTTG2+ P2: guest skip; host Executioner door kick",
                    typeof(ExecutionerPatches), "DoorKickKillPostfix"));
                l.Add(PlusHook("EXEManager", "PunchPlayer", "WTTG2+ P2: guest skip; host Executioner punch",
                    typeof(ExecutionerPatches), "PunchPlayerPrefix", "PunchPlayerPostfix"));
                l.Add(PlusSkipAndPost("WalkingEXE", "stageMe", "WTTG2+ P2: guest skip; host Executioner hallway walk",
                    typeof(ExecutionerPatches), "WalkingStagePostfix"));
                l.Add(PlusHook("EXEAHOManager", "MoveMeToElevator", "WTTG2+ P2: host Executioner whistling down hallway",
                    typeof(ExecutionerPatches), null, "MoveMeToElevatorPostfix"));
                l.Add(PlusHook("EXEAHOManager", "MoveMeToStairwayDoor", "WTTG2+ P2: host Executioner leaving hallway",
                    typeof(ExecutionerPatches), null, "MoveMeToStairwayPostfix"));
                foreach (string f in new[] { "Ins", "fireTimeStamp", "fireWindow", "fireWindowActive", "IsActive", "jumpTriggered", "PUNCH", "myAnimator" })
                    l.Add(PlusField("EXEManager", f, "WTTG2+ P2: Executioner state and figure"));
                l.Add(PlusField("WalkingEXE", "WIDE", "WTTG2+ P2: Executioner wide walk scale"));
                foreach (string f in new[] { "Ins", "theAho", "stairwayVector" })
                    l.Add(PlusField("EXEAHOManager", f, "WTTG2+ P2: Executioner moving hallway audio hub"));
                l.Add(PlusMethod("TarotVengeance", "Killed", "WTTG2+ P2: enemy removed by Tarot Vengeance"));
                l.Add(PlusField("CustomObjectLookUp", "ExecutionerPrefab", "WTTG2+ P2: Executioner mirror puppet prefab"));
                foreach (string f in new[] { "hallDoorOpenClose", "whistlingReverb", "exeJump", "exePunch1" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: Executioner audio cues"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "EXECUTIONER", Core.State.EnemySet.Executioner, "WTTG2+ P2: Executioner enemy state id"));
                SkipPlus(l, "TannerManager", "no Tanner of its own", "Update", "StageTannerPatrol", "MainRoomAttackAction", "TheCallerTanner");
                l.Add(PlusSkipAndPost("TannerManager", "StageWindowPeak", "WTTG2+ P2: guest skip; host Tanner window knock",
                    typeof(TannerPatches), "WindowKnockPostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "TriggerWindowPeak", "WTTG2+ P2: guest skip; host Tanner window peek",
                    typeof(TannerPatches), "WindowPeekPostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "ExitWindowPeak", "WTTG2+ P2: guest skip; host Tanner window leave",
                    typeof(TannerPatches), "WindowLeavePostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "Spawn", "WTTG2+ P2: guest skip; host Tanner hall approach",
                    typeof(TannerPatches), "HallApproachPostfix"));
                l.Add(PlusHook("TannerManager", "PlayerEnteredPeepHole", "WTTG2+ P2: guest skip; host Tanner peephole scare",
                    typeof(TannerPatches), "PeepHolePrefix", "PeepHolePostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "KeypadDespawnTanner", "WTTG2+ P2: guest skip; host Tanner keypad blocked",
                    typeof(TannerPatches), "KeypadBlockedPostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "StageComputerJump", "WTTG2+ P2: guest skip; host Tanner desk stalk",
                    typeof(TannerPatches), "DeskStalkPostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "StageKickMainDoorJump", "WTTG2+ P2: guest skip; host Tanner door stalk",
                    typeof(TannerPatches), "DoorStalkPostfix"));
                l.Add(PlusSkipAndPost("TannerManager", "DeSpawn", "WTTG2+ P2: guest skip; host Tanner despawn",
                    typeof(TannerPatches), "DeSpawnPostfix"));
                SkipPlus(l, "TannerBehaviour", "no Tanner kill of its own", "TriggerKickDoorJump", "AddMainDoorJump", "RunAwayFromDoor");
                l.Add(PlusSkipAndPost("TannerBehaviour", "TriggerComputerJump", "WTTG2+ P2: guest skip; host Tanner desk jump",
                    typeof(TannerPatches), "DeskJumpPostfix"));
                l.Add(PlusSkipAndPost("TannerBehaviour", "TriggerRushPlayerJump", "WTTG2+ P2: guest skip; host Tanner door jump",
                    typeof(TannerPatches), "DoorJumpPostfix"));
                foreach (string f in new[] { "Ins", "IsHunting", "IsActive",
                    "fireTimeStamp", "fireWindow", "fireWindowActive", "JumpSFX", "NeedleSFX", "WindowKnockSFX" })
                    l.Add(PlusField("TannerManager", f, "WTTG2+ P2: Tanner state and audio"));
                foreach (string f in new[] { "Ins", "myAC", "syringe", "syringeAC", "voiceHub", "laughSFX", "havingFunSFX",
                    "TannerIsCustom", "processingFootSteps" })
                    l.Add(PlusField("TannerBehaviour", f, "WTTG2+ P2: Tanner figure, dual rig and audio"));
                foreach (string m in new[] { "SwitchToNormal", "SwitchToCustom", "ToggleFootSteps" })
                    l.Add(PlusMethod("TannerBehaviour", m, "WTTG2+ P2: guest mirrors Tanner rig swap and footsteps"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "TANNER", Core.State.EnemySet.Tanner, "WTTG2+ P2: Tanner enemy state id"));
                SkipPlus(l, "DelfalcoBehaviour", "no Delfalco of its own", "Update", "ReleaseMe", "StageBehindJump",
                    "PlayerStateChanged", "MainDoorOpened", "LobbyTriggerEntered", "PlayeredEnteredPackageTrigger",
                    "MoveIntoAlleyway", "StageDumpsterJump", "StageDoorJump", "CalledDelfalco", "SetKnowsApartment", "CamsClosed");
                l.Add(PlusHook("DelfalcoBehaviour", "StairCaseDoorOpened", "WTTG2+ P2: guest skip; host Delfalco stairwell trap",
                    typeof(DelfalcoPatches), "StairDoorPrefix", "StairDoorPostfix"));
                l.Add(PlusSkipAndPost("DelfalcoBehaviour", "ComeOutTheElevator", "WTTG2+ P2: guest skip; host Delfalco hallway chase",
                    typeof(DelfalcoPatches), "ChasePostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "CamsOpened", "WTTG2+ P2: guest skip; host Delfalco camera trap",
                    typeof(DelfalcoPatches), "CamsOpenedPrefix", "CamsOpenedPostfix"));
                l.Add(PlusSkipAndPost("DelfalcoBehaviour", "StartAlleywayPatrol", "WTTG2+ P2: guest skip; host Delfalco alley patrol",
                    typeof(DelfalcoPatches), "AlleyPatrolPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "AlleywayNoticePlayer", "WTTG2+ P2: guest skip; host Delfalco alley chase",
                    typeof(DelfalcoPatches), "AlleyNoticePrefix", "AlleyNoticePostfix"));
                l.Add(PlusSkipAndPost("DelfalcoBehaviour", "PlayerRanAway", "WTTG2+ P2: guest skip; host Delfalco alley end",
                    typeof(DelfalcoPatches), "RanAwayPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "TriggerHomePatrol", "WTTG2+ P2: guest skip; host Delfalco home approach",
                    typeof(DelfalcoPatches), "HomePatrolPrefix", "HomePatrolPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "EnterMainRoom", "WTTG2+ P2: guest skip; host Delfalco home search",
                    typeof(DelfalcoPatches), "EnterMainRoomPrefix", "EnterMainRoomPostfix"));
                l.Add(PlusSkipAndPost("DelfalcoBehaviour", "WalkOut", "WTTG2+ P2: guest skip; host Delfalco home leave",
                    typeof(DelfalcoPatches), "WalkOutPostfix"));
                l.Add(PlusSkipAndPost("DelfalcoBehaviour", "DeSpawn", "WTTG2+ P2: guest skip; host Delfalco despawn",
                    typeof(DelfalcoPatches), "DeSpawnPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "TriggerChaseJump", "WTTG2+ P2: guest skip; host Delfalco chase kill",
                    typeof(DelfalcoPatches), "ChaseKillPrefix", "ChaseKillPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "TriggerBehindJump", "WTTG2+ P2: guest skip; host Delfalco behind kill",
                    typeof(DelfalcoPatches), "BehindKillPrefix", "BehindKillPostfix"));
                l.Add(PlusHook("DelfalcoBehaviour", "TriggerDoorJump", "WTTG2+ P2: guest skip; host Delfalco door kill",
                    typeof(DelfalcoPatches), "DoorKillPrefix", "DoorKillPostfix"));
                foreach (string f in new[] { "myAnimator", "myAho", "alleywayCueAHO", "myFootstepController", "released",
                    "fireTimeStamp", "fireWindow", "fireWindowActive", "shortFireTimeStamp", "shortFireWindow", "shortFireWindowActive",
                    "chasingPlayer", "alleywayChase", "patrolStarted", "stagedCamsTrap", "hasAppearedOnCams",
                    "inApartment", "noticedPlayerAlleyway", "duringChaseKill", "stagedKill", "duringKill",
                    "stageKill", "alleywayPatrolActive", "canStageDumpsterJump" })
                    l.Add(PlusField("DelfalcoBehaviour", f, "WTTG2+ P2: Delfalco state, figure and audio"));
                foreach (string f in new[] { "running", "dismissFootsteps" })
                    l.Add(PlusField("DelfalcoFootstepController", f, "WTTG2+ P2: Delfalco footstep state"));
                foreach (string f in new[] { "delfalcoChaseLine", "delfalcoChaseJump", "delfalcoChaseJumpB", "delfalcoWhistle", "delfalcoBehindJump", "delfalcoJumpA" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: Delfalco audio cues"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "DELFALCO", Core.State.EnemySet.Delfalco, "WTTG2+ P2: Delfalco enemy state id"));
                SkipPlus(l, "FemaleNoirBehavior", "no new Noir of its own", "Update", "TriggerMaleNoirKill", "StageBehindJump", "PlayerRotated", "HammerHit", "FinalHit");
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "Stage8thFloor", "WTTG2+ P2: guest skip; host Female Noir floor 8 stage",
                    typeof(NewNoirPatches), "Floor8Postfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "Spawn8thFloor", "WTTG2+ P2: guest skip; host Female Noir floor 8 spawn",
                    typeof(NewNoirPatches), "Floor8Postfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "SpawnOnAlleywayEntry", "WTTG2+ P2: guest skip; host Female Noir alley spawn",
                    typeof(NewNoirPatches), "AlleySpawnPostfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "BeginMinigame", "WTTG2+ P2: guest skip; host Female Noir come closer",
                    typeof(NewNoirPatches), "ComeCloserPostfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "TriggerHeadTilt", "WTTG2+ P2: guest skip; host Female Noir head tilt",
                    typeof(NewNoirPatches), "HeadTiltPostfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "TriggerTooCloseKill", "WTTG2+ P2: guest skip; host Female Noir too close kill",
                    typeof(NewNoirPatches), "TooClosePostfix"));
                l.Add(PlusSkipAndPost("FemaleNoirBehavior", "TriggerBehindJump", "WTTG2+ P2: guest skip; host Female Noir behind jump",
                    typeof(NewNoirPatches), "FemaleJumpPostfix"));
                SkipPlus(l, "MaleNoirBehavior", "no new Noir of its own", "StageBehindJump", "TriggerPunch", "TriggerKick");
                l.Add(PlusSkipAndPost("MaleNoirBehavior", "Stage8thFloorHallwayJump", "WTTG2+ P2: guest skip; host Male Noir floor 8 door ambush",
                    typeof(NewNoirPatches), "MaleHallwayPostfix"));
                l.Add(PlusSkipAndPost("MaleNoirBehavior", "TriggerBehindJump", "WTTG2+ P2: guest skip; host Male Noir behind jump",
                    typeof(NewNoirPatches), "MaleJumpPostfix"));
                l.Add(PlusSkipAndPost("MaleNoirBehavior", "Trigger8thFloorHallwayJump", "WTTG2+ P2: guest skip; host Male Noir hallway jump",
                    typeof(NewNoirPatches), "MaleJumpPostfix"));
                l.Add(PlusField("PowerBehaviour", "FemaleNoir", "WTTG2+ P2: Female Noir staged for power on (watchdog backing)"));
                foreach (string f in new[] { "Ins", "animator", "hammer", "dontMove", "myAho", "behindJump", "checkPlayerRotation" })
                    l.Add(PlusField("FemaleNoirBehavior", f, "WTTG2+ P2: Female Noir figure, hammer, state and audio"));
                foreach (string f in new[] { "Ins", "animator" })
                    l.Add(PlusField("MaleNoirBehavior", f, "WTTG2+ P2: Male Noir figure and animator"));
                foreach (string f in new[] { "ComeCloser", "NotThatClose", "DontMove", "Boo", "MaleNoirJump" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: New Noir audio cues"));
                l.Add(CheckedEnum(typeof(ENEMY_STATE), "NEWNOIR", Core.State.EnemySet.NewNoir, "WTTG2+ P2: New Noir enemy state id"));
                SkipPlus(l, "HitManManager", "no hitman of WTTG2+'s new ways in", "HitmanEventDone", "StageLucasHolmes");
                SkipPlus(l, "DollMakerManager", "no forced marker", "ForceMarker");
                SkipPlus(l, "PhoneManager", "no phone calls of its own", "Update", "threatsActivated", "RingRing", "RingPhone", "PrepBreatherKill", "StageHarbinger");
                l.Add(PlusSkipAndPost("PhoneManager", "PlayerIgnoredCall", "WTTG2+ P2: guest skip; host phone call ignored",
                    typeof(PhoneLaserPatches), "PhoneIgnoredPostfix"));
                l.Add(PlusSkipAndPost("PhoneManager", "DespawnMe", "WTTG2+ P2: guest skip; host phone call ended",
                    typeof(PhoneLaserPatches), "PhoneDespawnPostfix"));
                l.Add(PlusSkipAndPost("PhoneManager", "ForceDespawnMe", "WTTG2+ P2: guest skip; host phone call force ended",
                    typeof(PhoneLaserPatches), "PhoneDespawnPostfix"));
                l.Add(PlusHook("PhoneManager", "StageBreatherKill", "WTTG2+ P2: guest skip; host phone Breather kill armed",
                    typeof(PhoneLaserPatches), "StageKillPrefix", "StageKillPostfix"));
                SkipPlus(l, "PhoneBehaviour", "no local phone actions on the guest", "AttemptCall", "leftClickAction", "HangUp", "StopCalling", "ClosePhone", "ForceClosePhone");
                l.Add(PlusHook("PhoneBehaviour", "Call", "WTTG2+ P2: guest skip; host apartment phone ringing",
                    typeof(PhoneLaserPatches), "PhoneCallPrefix", "PhoneCallPostfix"));
                l.Add(PlusHook("PhoneBehaviour", "Answer", "WTTG2+ P2: guest skip; host apartment phone answered",
                    typeof(PhoneLaserPatches), "PhoneAnswerPrefix", "PhoneAnswerPostfix"));
                SkipPlus(l, "BreatherNightNightJumper", "no phone night-night jump of its own", "AddComputerJump");
                l.Add(PlusSkipAndPost("BreatherNightNightJumper", "TriggerJump", "WTTG2+ P2: guest skip; host Breather night-night jump",
                    typeof(PhoneLaserPatches), "NightNightJumpPostfix"));
                SkipPlus(l, "BreatherFloor8Trigger", "no floor-8 Breather of its own", "SpawnBreatherFloor8");
                l.Add(PlusSkipAndPost("BreatherFloor8Trigger", "ActivateJumpscare", "WTTG2+ P2: guest skip; host Breather floor-8 jump",
                    typeof(PhoneLaserPatches), "Floor8JumpPostfix"));
                foreach (string f in new[] { "Ins", "phoneKilled", "IsActive" })
                    l.Add(PlusField("PhoneManager", f, "WTTG2+ P2: apartment phone manager state"));
                foreach (string f in new[] { "Ins", "pHONE_mODE", "myAHO", "screen", "screenRender", "callRender", "clockRender",
                    "callHolder", "clockHolder", "idleScreenMat", "callingScreenMat", "inCallScreenMat",
                    "vibration", "ringing", "accept", "hangup", "breathCalls" })
                    l.Add(PlusField("PhoneBehaviour", f, "WTTG2+ P2: apartment phone visuals and audio"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "OFF", Mirror.Threats.PhoneLaserMirror.ModeOff, "WTTG2+ P2: apartment phone mode"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "RINGING", Mirror.Threats.PhoneLaserMirror.ModeRinging, "WTTG2+ P2: apartment phone mode"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "IN_CALL", Mirror.Threats.PhoneLaserMirror.ModeInCall, "WTTG2+ P2: apartment phone mode"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "LOCKED_SCREEN", Mirror.Threats.PhoneLaserMirror.ModeLockedScreen, "WTTG2+ P2: apartment phone mode"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "BUSY", Mirror.Threats.PhoneLaserMirror.ModeBusy, "WTTG2+ P2: apartment phone mode"));
                l.Add(PlusCheckedEnum("PHONE_MODE", "PREP_CALL", Mirror.Threats.PhoneLaserMirror.ModePrepCall, "WTTG2+ P2: apartment phone mode"));
                foreach (string f in new[] { "me", "BreatherJumpscareObject", "BreatherAHO" })
                    l.Add(PlusField("BreatherNightNightTrigger", f, "WTTG2+ P2: Breather night-night jumpscare mirror"));
                foreach (string f in new[] { "me", "BreatherJumpscareObject" })
                    l.Add(PlusField("BreatherFloor8Trigger", f, "WTTG2+ P2: Breather floor-8 jumpscare mirror"));
                l.Add(PlusField("CustomObjectLookUp", "Floor8Breather", "WTTG2+ P2: Breather floor-8 mirror puppet prefab"));
                SkipPlus(l, "VoIPManager", "no phone calls of its own", "ShowVoIP");
                SkipPlus(l, "LucasLaserManager", "no laser of its own", "FixedUpdate", "moveLaser", "BathroomDoorWasOpened");
                l.Add(PlusSkipAndPost("LucasLaserManager", "SpawnLaser", "WTTG2+ P2: guest skip; host Lucas laser sweep start",
                    typeof(PhoneLaserPatches), "LaserSpawnPostfix"));
                l.Add(PlusSkipAndPost("LucasLaserManager", "DespawnLucasLaser", "WTTG2+ P2: guest skip; host Lucas laser sweep end",
                    typeof(PhoneLaserPatches), "LaserDespawnPostfix"));
                l.Add(PlusSkipAndPost("LucasLaserManager", "ExplodeGameOver", "WTTG2+ P2: guest skip; host Lucas laser kill",
                    typeof(PhoneLaserPatches), "LaserKillPostfix"));
                foreach (string f in new[] { "Ins", "myLaser", "laserActive" })
                    l.Add(PlusField("LucasLaserManager", f, "WTTG2+ P2: Lucas laser beam mirror"));
                foreach (string f in new[] { "breather_hearyou", "breather_nightnight", "booooom", "wttg1_laugh" })
                    l.Add(PlusField("CustomSoundLookUp", f, "WTTG2+ P2: phone Breather and Lucas laser audio cues"));
                SkipPlus(l, "KeypadManager", "no keypad timer of its own", "Update");
                SkipPlus(l, "RouterBehaviour", "no router jam timer of its own", "Update");
                SkipPlus(l, "RemoteVPNObject", "mirrored remote VPNs generate no local coins", "Update");
                SkipPlus(l, "TheSwan", "no Swan of its own", "ActivateTheSwan");
                SkipPlus(l, "HackerManager", "no forced hacks", "ForceTwitchHack", "ForceCustomHack");
                SkipPlus(l, "RandomDOSDrainer", "no DOS drainer of its own", "Update");
                SkipPlus(l, "TheCloud", "no nightmare or ending of its own", "attemptNightmare", "ForceInsanityEnding");
                SkipPlus(l, "TwitchManager", "Twitch acts on the host only", "InitDOSTwitch");
                SkipPlus(l, "DOSTwitch", "Twitch acts on the host only", "Update", "ChatMessageReceived");
                SkipPlus(l, "PowerBehaviour", "Twitch acts on the host only", "ForceTwitchPowerOff");
                SkipPlus(l, "HalloweenEvent", "the event's blackout and light lock would break the light mirror", "FireEvent");
                SkipPlus(l, "EventManager", "a mirrored night earns no event rewards or trophies", "AddEventRewards");
                SkipPlus(l, "StatisticsManager", "a mirrored night counts in no statistics", "HackLaunched", "HackBeaten", "StartRun", "BeatRun");
                l.Add(PlusPatch("NewMenuManager", "hackerModeAction", "WTTG2+: Hacker Mode does not start in a session", "HackerModePrefix"));
                foreach (string f in new[] { "LeetMode", "CasualMode", "Nightmare", "HackerMode" })
                    l.Add(Property(GameCompat.LeetType, f, "WTTG2+: the difficulty sent to the guest"));
                foreach (string f in GameCompat.EventFlags)
                    l.Add(Property(GameCompat.EventsType, f, "WTTG2+: the date events sent to the guest"));
                l.Add(Method(GameCompat.EventsType, "SetEvents", "WTTG2+: the guest's own date events after the session"));
                l.Add(Field(typeof(BreatherManager), "InvisiblePerson", "WTTG2+: the guard's roll brings the Breather himself"));

                // WTTG2+ building sync and Guard mode interactions (plus-plan P1, R161).
                l.Add(PlusHook("CustomElevatorManager", "ButtonPressed", "WTTG2+ P1: no 1-in-100 elevator death in MP; guard rides via host",
                    typeof(PlusBuildingPatches), "ElevatorButtonPrefix", null));
                l.Add(PlusHook("CallToElevator", "CallElevator", "WTTG2+ P1: guard calls elevator via host",
                    typeof(PlusBuildingPatches), "ElevatorCallPrefix", null));
                l.Add(PlusHook("CustomElevatorManager", "CallElevator", "WTTG2+ P1: host tracks elevator call target",
                    typeof(PlusBuildingPatches), null, "ElevatorCallPostfix"));
                l.Add(PlusHook("KeypadManager", "CheckCode", "WTTG2+ P1: guard locks keypad via host",
                    typeof(PlusBuildingPatches), "KeypadCheckPrefix", null));
                l.Add(PlusHook("RouterBehaviour", "leftClickAction", "WTTG2+ P1: guard switches router via host",
                    typeof(PlusBuildingPatches), "RouterLeftPrefix", null));
                l.Add(PlusHook("RouterBehaviour", "rightClickAction", "WTTG2+ P1: guard restarts router via host",
                    typeof(PlusBuildingPatches), "RouterRightPrefix", null));
                l.Add(PlusHook("TarotCardsBehaviour", "leftClickAction", "WTTG2+ P1: guard cannot draw tarot cards (R147)",
                    typeof(PlusBuildingPatches), "TarotPullPrefix", null));
                l.Add(Patch(typeof(RemoteVPNObject), "enterPlacementMode", "WTTG2+ P1: guard picks up remote VPN via host",
                    typeof(PlusBuildingPatches), "VpnTakePrefix", "prefix"));
                l.Add(Patch(typeof(RemoteVPNObject), "PlaceMe", "WTTG2+ P1: guard places remote VPN via host",
                    typeof(PlusBuildingPatches), "VpnPlacePrefix", "prefix"));
                l.Add(Patch(typeof(RemoteVPNManager), "ReturnRemoteVPN", "WTTG2+ P1: guard returns remote VPN via host",
                    typeof(PlusBuildingPatches), "VpnReturnPrefix", "prefix"));

                foreach (string f in new[] { "Ins", "myElevator", "myDoor", "WhereIAm", "Elevating", "iAmRiding", "myClose",
                    "floor1impostorDoor", "floor3impostorDoor", "floor5impostorDoor", "floor6impostorDoor", "floor8impostorDoor", "floor10impostorDoor" })
                    l.Add(PlusField("CustomElevatorManager", f, "WTTG2+ P1: elevator cabin state"));
                foreach (string m in new[] { "OpenMyDoor", "CloseMyDoor", "StartElevatorSequence" })
                    l.Add(PlusMethod("CustomElevatorManager", m, "WTTG2+ P1: elevator door and sequence"));
                l.Add(PlusField("CallToElevator", "MyElevatorFloor", "WTTG2+ P1: elevator call button floor"));
                foreach (string f in new[] { "interactLock", "isCloseUp" })
                    l.Add(PlusField("CloseUpTrigger", f, "WTTG2+ P1: elevator close-up state"));
                l.Add(PlusMethod("CloseUpTrigger", "MeLeaveClose", "WTTG2+ P1: leave elevator close-up"));
                l.Add(PlusMethod("CloseUpTrigger", "setNewCameraPos", "WTTG2+ P1: move elevator panel camera per floor"));
                l.Add(PlusProp("CloseUpTrigger", "getInteractionHook", "WTTG2+ P1: elevator panel interaction hook"));
                l.Add(PlusField("CustomSoundLookUp", "elevatorStart", "WTTG2+ P1: elevator departure sound"));
                l.Add(PlusField("CustomSoundLookUp", "elevatorDing", "WTTG2+ P1: elevator arrival sound"));
                l.Add(Method(typeof(audioSlinger), "PlaySoundWithCustomDelay", "WTTG2+ P1: elevator departure sound delay"));

                foreach (string f in new[] { "Ins", "Code", "doorLocked", "numpad", "currentCodeCombo", "myKeypad" })
                    l.Add(PlusField("KeypadManager", f, "WTTG2+ P1: keypad state"));
                l.Add(PlusProp("KeypadManager", "Owned", "WTTG2+ P1: keypad owned"));
                l.Add(PlusProp("KeypadManager", "Locked", "WTTG2+ P1: keypad locked including grace window"));
                foreach (string m in new[] { "BuyKeypad", "DevTriggerAction" })
                    l.Add(PlusMethod("KeypadManager", m, "WTTG2+ P1: keypad mirror and lock"));
                l.Add(PlusMethod("KeypadLookup", "Unlock", "WTTG2+ P1: reset keypad display after refusal"));

                l.Add(Method(typeof(LightTrigger), "KILLLIGHT", "WTTG2+ P1: mirror killed apartment lights"));
                l.Add(Field(typeof(InteractiveLight), "beforeForceOff", "WTTG2+ P1: keep killed apartment lights off after blackout recovery"));

                l.Add(PlusField("SulphurInventory", "SulphurAmount", "WTTG2+ P1: sulphur stock"));
                l.Add(PlusField("SulphurPackageObject", "Ins", "WTTG2+ P1: sulphur boxes"));
                l.Add(PlusMethod("SulphurPackageObject", "UpdateSulphurPackages", "WTTG2+ P1: sulphur box visuals"));

                foreach (string f in new[] { "Ins", "Owned", "RouterIsActive", "routerHubSwitch", "IsJammed", "RouterLocked", "myMeshRenderer",
                    "matReset", "matOn1", "matOn2", "matOn3", "matOn4", "matOn1234",
                    "matOnLY1JJ", "matOnLY2JJ", "matOnLY3JJ", "matOnLY4JJ", "matOnAllJJ" })
                    l.Add(PlusField("RouterBehaviour", f, "WTTG2+ P1: router state and LED materials"));
                l.Add(PlusMethod("RouterBehaviour", "MoveMe", "WTTG2+ P1: router placement"));

                foreach (string f in new[] { "Ins", "Owned", "CardsOnTable" })
                    l.Add(PlusField("TarotCardsBehaviour", f, "WTTG2+ P1: tarot deck state"));
                l.Add(PlusMethod("TarotCardsBehaviour", "MoveMe", "WTTG2+ P1: tarot deck placement"));
                foreach (string f in new[] { "Ins", "currentCard", "cards" })
                    l.Add(PlusField("TarotCardPullAnim", f, "WTTG2+ P1: tarot deck cards remaining"));
                l.Add(PlusMethod("TarotRefiller", "RefillCards", "WTTG2+ P1: tarot deck refill"));

                l.Add(PlusField("CamHookBehaviour", "BoughtCameras", "WTTG2+ P1: hallway camera owned"));
                l.Add(PlusMethod("CamHookBehaviour", "InstallCamera", "WTTG2+ P1: hallway camera install"));
                l.Add(PlusField("DelfalcoBehaviour", "Ins", "WTTG2+ P1: hallway camera install waits for Delfalco"));
                l.Add(PlusField("AppCreator", "SecCamsIconObject", "WTTG2+ P1: hallway camera install waits for the PC icon"));
                l.Add(PlusField("AppCreator", "RouterDocIcon", "WTTG2+ P1: router placement waits for the PC icon"));
                l.Add(Property(typeof(FlashLightBehaviour), "getFlashlight", "WTTG2+ P1: strong flashlight upgrade"));
                l.Add(CheckedEnum(typeof(HARDWARE_PRODUCTS), "STRONG_FLASHLIGHT", Mirror.BuildingObjects.StrongFlashlightProduct, "WTTG2+ P1: strong flashlight product id"));

                foreach (string f in new[] { "currentlyOwnedVPNS", "currentRemoteVPN", "myData", "RemoteVPNWasPlaced", "RemoteVPNWasReturned" })
                    l.Add(Field(typeof(RemoteVPNManager), f, "WTTG2+ P1: remote VPN sync"));
                l.Add(new HookTarget
                {
                    Id = "RemoteVPNObject.Placed (setter)",
                    Purpose = "WTTG2+ P1: remote VPN placed state",
                    Resolve = () =>
                    {
                        PropertyInfo p = AccessTools.Property(typeof(RemoteVPNObject), "Placed");
                        return p != null ? p.GetSetMethod(true) : null;
                    },
                });
                foreach (string f in new[] { "myMeshRenderer", "myInteractionHook", "myLevel" })
                    l.Add(Field(typeof(RemoteVPNObject), f, "WTTG2+ P1: remote VPN object"));
                l.Add(Field(typeof(RemoteVPNPlacementBehaviour), "remoteVPNObjectMeshRenderer", "WTTG2+ P1: remote VPN preview mesh"));
                l.Add(Field(typeof(VPNVolume), "currentPlacedRemoteVPNS", "WTTG2+ P1: remote VPN room volume list"));
                l.Add(Method(typeof(VPNVolume), "clearRemoteVPNFromList", "WTTG2+ P1: detach remote VPN from room volume"));
            }

            // M2 world mirror: host reads, guest applies (Mirror/WorldObjects.cs).
            l.Add(Patch(typeof(PowerBehaviour), "SwitchPowerOn", "host: a power-on by the breaker is replayed with the breaker",
                typeof(PowerPatches), "SwitchPowerOnPostfix", "postfix"));
            l.Add(Property(typeof(LookUp), "Doors", "door ids = LookUp.Doors field names"));
            l.Add(Field(typeof(DoorTrigger), GameCompat.DoorOpenField, "door open state"));
            l.Add(Field(typeof(DoorTrigger), "amBusy", "door animation state"));
            l.Add(Property(typeof(DoorTrigger), "Locked", "door lock state"));
            l.Add(Method(typeof(DoorTrigger), "rightClickAction", "guest replays a lock toggle"));
            l.Add(Method(typeof(DoorTrigger), "ForceOpenDoor", "guest replays an open"));
            l.Add(Method(typeof(DoorTrigger), "ForceDoorClose", "guest replays a close"));
            l.Add(Property(typeof(DoorTrigger), "LockOutAutoClose", "mirrored doors do not auto-close on the guest"));
            l.Add(Field(typeof(LightTrigger), "myID", "light switch id (the game's own save id)"));
            l.Add(Field(typeof(LightTrigger), "amBusy", "light switch cooldown"));
            l.Add(Method(typeof(LightTrigger), "triggerLights", "guest replays a light switch"));
            l.Add(Method(typeof(PowerBehaviour), "powerOff", "quiet power cycle around light switches in a blackout"));
            l.Add(Method(typeof(PowerBehaviour), "ForcePowerOff", "guest replays a blackout"));
            l.Add(Method(typeof(PowerBehaviour), "ForcePowerOn", "guest replays a power-on"));
            l.Add(Field(typeof(PowerBehaviour), "LockedOut", "power lock-out mirrored"));
            l.Add(Property(typeof(EnvironmentManager), "PowerState", "power state"));
            if (GameCompat.Plus)
            {
                foreach (string f in new[] { "HasEnemyState", "AddEnemyState", "RemoveEnemyState", "IsEnemyStateLocked", "LockEnemyState", "UnlockEnemyState" })
                    l.Add(Method(GameCompat.EnemyStateType, f, "WTTG2+: enemy mutex mirrored"));
                foreach (string f in new[] { "IsLocked", "AddPowerStateLock", "RemovePowerStateLock" })
                    l.Add(Method(GameCompat.PowerStateType, f, "WTTG2+: power lock-out mirrored"));
                l.Add(PlusField("PowerStateManager", "_powerStateStackPool", "WTTG2+ P2: per-enemy power lock (watchdog backing)"));
            }
            else l.Add(Field(typeof(EnemyManager), "State", "enemy mutex mirrored"));
            l.Add(Field(typeof(TimeKeeper), "gameHour", "guest clock written from the host"));
            l.Add(Field(typeof(TimeKeeper), "gameMin", "guest clock written from the host"));
            l.Add(Field(typeof(TimeKeeper), "curTimeStamp", "guest clock written from the host"));
            l.Add(Field(typeof(TimeKeeper), "UpdateClockEvents", "wall clocks update"));
            l.Add(Event(typeof(StageManager), "ThreatsNowActivated", "threat activation reported to the guest"));
            l.Add(Field(typeof(StageManager), "threatsActivated", "threat activation flag"));
            l.Add(Method(typeof(StageManager), "ManuallyActivateThreats", "smoke: kill-switch audit on the guest"));

            // M3 operator console (Game/Modes/Operator, Patches/OperatorFeed.cs). Host postfixes check HostActive.
            l.Add(Patch(typeof(MotionSensorManager), "motionSensorWasTripped", "host: motion sensor trips for the operator",
                typeof(OperatorFeed), "SensorTrippedPostfix", "postfix"));
            l.Add(Field(typeof(MotionSensorManager), "currentlyOwnedMotionSensors", "host: placed motion sensors for the operator"));
            l.Add(Patch(typeof(HitManManager), "triggerHitmanPatrol", "host: hitman patrol starts (operator log)",
                typeof(OperatorFeed), "HitmanPatrolPostfix", "postfix"));
            l.Add(Patch(typeof(HitManManager), "DeSpawn", "host: hitman gone (operator log)",
                typeof(OperatorFeed), "HitmanDeSpawnPostfix", "postfix"));
            l.Add(Patch(typeof(CultSpawnDefinition), "InvokeSpawnEvent", "host: cult spawn (operator log)",
                typeof(OperatorFeed), "CultSpawnPostfix", "postfix"));
            l.Add(Patch(typeof(CultManager), "DeSpawn", "host: cult gone (operator log)",
                typeof(OperatorFeed), "CultDeSpawnPostfix", "postfix"));
            l.Add(Patch(typeof(DollMakerManager), "triggerDollMakerSpawn", "host: the doll maker's visit waits while the hacker is away from the PC",
                typeof(DollMakerPatches), "SpawnPrefix", "prefix"));
            l.Add(Field(typeof(DollMakerManager), "warningTrigger", "host: threat watchdog (the doll maker waits in the apartment)"));
            l.Add(Field(typeof(EnemyHotZoneTrigger), "isActive", "host: threat watchdog (the doll maker waits in the apartment)"));
            l.Add(Method(typeof(DollMakerManager), "stageDoorSpawn", "host: threat watchdog unhooks a stale doll maker visit"));
            l.Add(Patch(typeof(DollMakerManager), "stageDoorSpawn", "host: doll maker at the door (operator log)",
                typeof(OperatorFeed), "DollMakerDoorPostfix", "postfix"));
            l.Add(Patch(typeof(DollMakerManager), "ClearWarningTrigger", "host: doll maker left the door (operator log)",
                typeof(OperatorFeed), "DollMakerClearPostfix", "postfix"));
            l.Add(PatchBoth(typeof(PoliceManager), "processAttack", "host: police raid and its branch (operator log)",
                typeof(OperatorFeed), "PoliceAttackPrefix", "PoliceAttackPostfix"));
            l.Add(Patch(typeof(PoliceManager), "triggerWarning", "host: police scanner warning (operator log)",
                typeof(OperatorFeed), "PoliceWarningPostfix", "postfix"));
            l.Add(PatchBoth(typeof(BreatherManager), "PlayerSpawnedToDeadDrop", "host: breather roll won (operator log)",
                typeof(OperatorFeed), "BreatherRollPrefix", "BreatherRollPostfix"));
            l.Add(Patch(typeof(BreatherManager), "TriggerSafeDeSpawn", "host: breather gone (operator log)",
                typeof(OperatorFeed), "BreatherSafeDeSpawnPostfix", "postfix"));
            l.Add(Property(typeof(StateManager), "BeingHacked", "host: the hacker is being hacked (operator status)"));
            if (!GameCompat.Plus)
                l.Add(new HookTarget
                {
                    Id = "InventoryManager.GetProductCount(HARDWARE_PRODUCTS)()",
                    Purpose = "host: police scanner owned (operator banner)",
                    Resolve = () => AccessTools.Method(typeof(InventoryManager), "GetProductCount", new[] { typeof(HARDWARE_PRODUCTS) }),
                });
            foreach (string f in new[] { "renderers", "lights", "interactiveLights", "bounds", "cullDistance" })
                l.Add(Field(typeof(DistanceLOD), f, "operator feeds show areas the game hides by distance from Camera.main"));
            l.Add(Method(typeof(PowerBehaviour), "SwitchPowerOn", "host: operator flips the breaker on"));
            l.Add(Field(typeof(PowerBehaviour), "fireWindowActive", "host: operator's power cut disarms the random blackout"));
            l.Add(Property(typeof(DoorTrigger), "AudioHub", "host: operator's fake knock plays at the main door"));
            l.Add(Field(typeof(SoundLookUp), "LoudDoorBang", "fake knock sound"));
            l.Add(Field(typeof(SoundLookUp), "CantBuyItem", "operator ping sound on the host"));
            l.Add(Field(typeof(SoundLookUp), "JumpHit1", "WTTG2+ P2: Bomb Maker console jump cue"));
            l.Add(Field(typeof(SoundLookUp), "JumpHit4", "WTTG2+ P2: New Noir console jump cue"));
            l.Add(Field(typeof(SoundLookUp), "JumpHit7", "WTTG2+ P2: Floor 8 Breather console jump cue"));
            l.Add(Method(typeof(baseController), "SetMasterLock", "operator: the guest's player is locked"));
            l.Add(Method(typeof(InteractionManager), "LockInteraction", "operator: the guest cannot click the world"));
            l.Add(Method(typeof(crossHairBehaviour), "HideCrossHairGroup", "operator: no crosshair on the console"));
            l.Add(Property(typeof(LocationVolume), "Location", "light switch -> room names and camera dump"));
            l.Add(Method(typeof(MotionSensorManager), "spawnMotionSensor", "smoke: the host gets a motion sensor"));

            // M4 threat mirror. Host: visible steps of each threat and the hacker's death (Patches/Threats). The actors
            // themselves are read and written without patches (Mirror/Threats/ActorRegistry.cs).
            l.Add(Patch(typeof(HitManManager), "SpawnHitman", "host: the hitman walks to the main door (step)",
                typeof(HitmanPatches), "SpawnHitmanPostfix", "postfix"));
            l.Add(Patch(typeof(HitmanBehaviour), "TriggerAnim", "host: lock pick, entering, leaving (steps)",
                typeof(HitmanPatches), "TriggerAnimPostfix", "postfix"));
            l.Add(Patch(typeof(HitmanPatrolBehaviour), "mainRoomHunt", "host: the hitman searches the apartment (step)",
                typeof(HitmanPatches), "MainRoomHuntPostfix", "postfix"));
            l.Add(Patch(typeof(HitManManager), "outSideMainRoomAction", "host: the hitman waits outside (step)",
                typeof(HitmanPatches), "OutsideActionPostfix", "postfix"));
            l.Add(new HookTarget
            {
                Id = "CultSpawner.Spawn(Vector3, Vector3)",
                Purpose = "host: a cult figure appears (step)",
                Resolve = () => AccessTools.Method(typeof(CultSpawner), "Spawn", new[] { typeof(UnityEngine.Vector3), typeof(UnityEngine.Vector3) }),
                Postfix = AccessTools.Method(typeof(CultPatches), "SpawnPostfix"),
            });
            l.Add(Patch(typeof(DollMakerManager), "forcePowerTrip", "host: the doll maker cuts the power (step)",
                typeof(DollMakerPatches), "PowerTripPostfix", "postfix"));
            l.Add(Patch(typeof(DollMakerManager), "DoorPowerTrip", "host: the doll maker cuts the power after the peephole (step)",
                typeof(DollMakerPatches), "PowerTripPostfix", "postfix"));
            l.Add(Patch(typeof(DollMakerManager), "PlayerHitWarningTrigger", "host: the doll maker's talk (step)",
                typeof(DollMakerPatches), "TalkPostfix", "postfix"));
            l.Add(Patch(typeof(DollMakerManager), "MarkerWasPlaced", "host: the doll maker's marker placed (step)",
                typeof(DollMakerPatches), "MarkerPlacedPostfix", "postfix"));
            l.Add(Patch(typeof(PoliceManager), "TriggerRaidRoomRoam", "host: SWAT breaks in (step)",
                typeof(PolicePatches), "RaidRoomRoamPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherManager), "triggerDoorPatrol", "host: the breather walks in (step)",
                typeof(BreatherPatches), "DoorPatrolPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherBehaviour), "TriggerWalkToDoor", "host: the breather at the door (step)",
                typeof(BreatherPatches), "WalkToDoorPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherManager), "triggerOpenDoor", "host: the breather pushes the door (step)",
                typeof(BreatherPatches), "OpenDoorPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherBehaviour), "TriggerWalkAwayFromDoor", "host: the breather walks away (step)",
                typeof(BreatherPatches), "WalkAwayPostfix", "postfix"));
            l.Add(PatchBoth(typeof(BreatherManager), "PlayerLeftDeadDrop", "host: leaving the dead drop ends the breather",
                typeof(BreatherPatches), "LeftDeadDropPrefix", "LeftDeadDropPostfix"));
            l.Add(Patch(typeof(UIManager), "TriggerGameOver", "host: the hacker died (kill); guest: never in a mirror world",
                typeof(ThreatGuards), "GameOverPrefix", null));
            l.Add(Patch(typeof(UIManager), "TriggerHardGameOver", "host: the hacker died (kill); guest: never in a mirror world",
                typeof(ThreatGuards), "GameOverPrefix", null));
            l.Add(Patch(typeof(UIManager), "TriggerLoadEnding", "host: the end of the night; guest: never in a mirror world",
                typeof(ThreatGuards), "LoadEndingPrefix", null));
            l.Add(Patch(typeof(DollMakerBehaviour), "TriggerTheTalk", "guest: the talk's voice only (no speech timers)",
                typeof(ThreatGuards), "TalkPrefix", null));
            // Guest: no kill and no camera hit from a replayed animation event (the plain sound events stay).
            Skip(l, typeof(CultManager), "StageCloseJump", "no cult close jump on the guest (plan M4)");
            Skip(l, typeof(HitManManager), "GunFlashGameOver", "no hitman kill on the guest");
            Skip(l, typeof(CultMaleBehaviour), "BodyHit", "replayed animation event hits the camera");
            Skip(l, typeof(CultMaleBehaviour), "HeadHit", "replayed animation event hits the camera");
            Skip(l, typeof(CultMaleBehaviour), "TriggerLoadEnding", "replayed animation event would load the ending");
            Skip(l, typeof(CultFemaleBehaviour), "HammerHit", "replayed animation event hits the camera");
            Skip(l, typeof(DollMakerBehaviour), "TriggerPower", "replayed animation event would cut the guest's power");
            Skip(l, typeof(DollMakerBehaviour), "TriggerStab", "replayed animation event hits the camera");
            Skip(l, typeof(DollMakerBehaviour), "TriggerSlash", "replayed animation event hits the camera");
            Skip(l, typeof(BreatherBehaviour), "KnifeStab", "replayed animation event hits the camera");
            Skip(l, typeof(BreatherBehaviour), "QuickKnifeStab", "replayed animation event hits the camera");
            Skip(l, typeof(BreatherBehaviour), "KnifeSlash", "replayed animation event hits the camera");
            Skip(l, typeof(BreatherBehaviour), "TriggerGameOver", "replayed animation event would end the run");
            // The breather's animator runs game logic on state exits (BreatherDoorMechBehaviour, BreatherLeftDoorMechBehaviour):
            // the replayed walk to the door would start the door attempts in the guest's world, where nobody braces, so the
            // guest ran the door kill on its own (jump sound, the console's camera pulled onto the breather) while the hacker
            // survived (owner's play session, 11 Oct 2026).
            Skip(l, typeof(BreatherManager), "TriggerDoorMech", "replayed animation state exit would start the door attempts (and their kill) on the guest");
            Skip(l, typeof(BreatherManager), "triggerDoorDoom", "no breather door kill on the guest");
            Skip(l, typeof(BreatherBraceJumper), "TriggerDoorJump", "the breather never takes the guest's camera");
            Skip(l, typeof(BreatherPatrolBehaviour), "LeftDoorPatrol", "replayed animation state exit would start a patrol of the guest's own");
            Skip(l, typeof(SwatManBehaviour), "TossFlashBang", "replayed animation event would blind the guest");
            Skip(l, typeof(SwatManBehaviour), "TakeOverCamera", "a SWAT man never takes the guest's camera");
            // Members the actor mirror and the cues read.
            l.Add(Field(typeof(BreatherManager), "deadDropDoor", "the dead drop door the breather pushes"));
            l.Add(Field(typeof(DollMakerManager), "dollMakerDoorHelperLight", "the light at the door during the doll maker's visit"));
            l.Add(Field(typeof(DollMakerManager), "dollMakerMusic", "guest: the doll maker's music (cue)"));
            l.Add(Field(typeof(DollMakerBehaviour), "hardVoiceSource", "guest: the doll maker's talk (voice only)"));
            l.Add(Field(typeof(DollMakerBehaviour), "theTalkClip", "guest: the doll maker's talk (voice only)"));
            l.Add(Field(typeof(BreatherBehaviour), "voiceAudioHub", "guest: the breathing at the door (cue)"));
            l.Add(Field(typeof(BreatherBehaviour), "breathing", "guest: the breathing at the door (cue)"));
            l.Add(Property(typeof(HitmanBehaviour), "FootStepSounds", "the hitman's footsteps are mirrored"));
            l.Add(Property(typeof(DollMakerBehaviour), "ManikinTransform", "the doll maker's manikin pose is mirrored"));
            l.Add(Field(typeof(SoundLookUp), "DoorKnobSFX", "guest: the door knob while the hitman picks the lock (cue)"));

            // Operator intel: the host reads the hacker's PC for the console (no patches).
            l.Add(Field(typeof(AnnBehaviour), "lastURL", "host: the address in the hacker's browser"));
            l.Add(Field(typeof(WindowBehaviour), "Window", "host: the browser window is open"));
            l.Add(Field(typeof(WindowBehaviour), "IAmMinned", "host: the browser window is minimized"));
            l.Add(Field(typeof(TheCloud), "curWebsiteDef", "host: the site the game resolved the address to"));
            l.Add(Field(typeof(TheCloud), "curWebPageDef", "host: the page the game resolved the address to"));
            l.Add(Field(typeof(TheCloud), "Websites", "host: the timed deep-web sites and their rolled addresses"));
            l.Add(Method(typeof(TheCloud), "SoftValidateURL", "host: a real-web address counts as found"));
            l.Add(Field(typeof(WebSiteDefinition), "HasWindow", "host: a site that answers only part of each hour"));
            l.Add(Field(typeof(WebSiteDefinition), "WindowTime", "host: which part of the hour"));
            l.Add(Field(typeof(ComputerPowerHook), "Ins", "host: the PC is on"));
            l.Add(Method(typeof(WifiManager), "GetCurrentConnectedNetwork", "host: the hacker's wifi network"));
            l.Add(Patch(typeof(WifiManager), "GenereatePageLoadingTime", "director: slow internet multiplies the browser's page loading time",
                typeof(NetThrottle), "PageLoadingPostfix", "postfix"));
            if (!GameCompat.Plus) l.Add(Field(typeof(PoliceManager), "threatsActive", "host: the police trace runs only once the threats began"));
            l.Add(Field(typeof(StageManager), "threatTimerActive", "host: the game's timer to the threats runs"));
            l.Add(Field(typeof(StageManager), "threatTimeStamp", "host: the game's timer to the threats"));
            l.Add(Field(typeof(StageManager), "threatWindow", "host: the game's timer to the threats"));
            l.Add(Field(typeof(PoliceManager), "triggerActive", "host: the police trace's countdown runs"));
            l.Add(Field(typeof(PoliceManager), "triggerTimeWindow", "host: the police trace's countdown"));
            l.Add(Field(typeof(PoliceManager), "triggerTimeStamp", "host: the police trace's countdown"));
            l.Add(Field(typeof(PoliceManager), "currentActiveWifiNetwork", "host: the traced network"));
            l.Add(Field(typeof(PoliceManager), "hotNetworks", "host: a network left recently keeps its trace time"));
            l.Add(Field(typeof(BreatherManager), "keyDiscoveryCount", "host: keys found (the counter that always counts)"));
            l.Add(Property(GameCompat.CurrencyType, "CurrentCurrency", "host: the hacker's DOS coins"));

            // Operator + anomalies (host): the threats the danger limit sends, the coins, the hitman's re-arm after our visit.
            l.Add(new HookTarget
            {
                Id = "HitManManager.DeSpawn (escalation)",
                Purpose = "host: after a hitman visit our escalation started for an unarmed hitman, disarm him again",
                Resolve = () => AccessTools.Method(typeof(HitManManager), "DeSpawn"),
                Postfix = AccessTools.Method(typeof(Modes.Operator.Anomalies.Escalation), "HitmanDeSpawnPostfix"),
            });
            foreach (string f in new[] { "fireWindow", "fireTimeStamp", "fireWindowActive", "hitmanActivated" })
                l.Add(Field(typeof(HitManManager), f, "host: the danger limit sends the hitman through his own fire window"));
            l.Add(Method(typeof(CultManager), "attemptSpawn", "host: the danger limit sends a cult figure for the hacker's room"));
            l.Add(Field(typeof(CultManager), "normalSpawnLookUp", "host: the cult has a spawn for the hacker's room (gate)"));
            l.Add(Field(typeof(CultManager), "normalSpawns", "host, mode B: the cult's spawn spots (the director's map pins, a chosen spot)"));
            l.Add(Method(typeof(HackerManager), "triggerHack", "host: the danger limit sends a hacker attack (the VPN still rolls)"));
            l.Add(Property(typeof(HackerManager), "OpenForHacks", "host: a hack may be sent (gate)"));
            l.Add(Property(typeof(GameManager), "HackerManager", "host: the hacker attack's manager"));
            l.Add(Method(GameCompat.CurrencyType, "AddCurrency", "host: DOS coins for the hacker per correct report"));
            l.Add(Field(typeof(DoorTrigger), "DoorTransform", "anomalies: a door target's own door (open doors end a Door anomaly)"));

            // Cheats (host or single player; Game/Cheats): the game's own entry points and the "no threats" switch.
            l.Add(new HookTarget
            {
                Id = "CultManager.DeSpawn (cheats/escalation)",
                Purpose = "host: a cult figure we sent for an unarmed cult does not leave the cult armed",
                Resolve = () => AccessTools.Method(typeof(CultManager), "DeSpawn"),
                Postfix = AccessTools.Method(typeof(Modes.Operator.Anomalies.Escalation), "CultDeSpawnPostfix"),
            });
            foreach (string m in GameCompat.Plus ? new[] { "attemptSpawn", "powerWentOff" } : new[] { "attemptSpawn", "powerWentOff", "attemptLightJump" })
                l.Add(new HookTarget
                {
                    Id = "CultManager." + m + " (no threats)",
                    Purpose = "host: no cult roll while the no-threats cheat is on",
                    Resolve = () => AccessTools.Method(typeof(CultManager), m),
                    Prefix = AccessTools.Method(typeof(Cheats.CheatPatches), m == "attemptSpawn" ? "CultSpawnPrefix" : "CultRollPrefix"),
                });
            l.Add(new HookTarget
            {
                Id = "BreatherManager.PlayerSpawnedToDeadDrop (cheats)",
                Purpose = "host: the breather cheat wins his next roll, no threats loses it",
                Resolve = () => AccessTools.Method(typeof(BreatherManager), "PlayerSpawnedToDeadDrop"),
                Prefix = AccessTools.Method(typeof(Cheats.CheatPatches), "BreatherRollPrefix"),
                Postfix = AccessTools.Method(typeof(Cheats.CheatPatches), "BreatherRollPostfix"),
            });
            l.Add(Field(typeof(CultManager), "darkSpawns", "host, mode B: the cult's power-cut spawns (the director's map pins, a chosen spot)"));
            l.Add(Field(typeof(CultManager), "normalSpawnTimeStamp", "cheats: no threats holds the cult's window"));
            l.Add(Field(typeof(CultManager), "normalSpawnFireWindowActive", "cheats/escalation: the cult's spawn window"));
            l.Add(Field(typeof(CultManager), "normalSpawnActivated", "cheats/escalation: the game armed the cult's normal spawns"));
            l.Add(Method(typeof(PoliceManager), "triggerWarning", "cheats: the police scanner's warning"));
            l.Add(Field(typeof(PowerBehaviour), "fireWindowTimeStamp", "cheats: no threats holds the random blackout"));
            l.Add(Field(typeof(PowerBehaviour), "fireWindow", "cheats: no threats holds the random blackout"));
            l.Add(Field(typeof(HackerManager), "fireWindow", "cheats: no threats holds the hacker attack"));
            l.Add(Field(typeof(HackerManager), "freezeAddTime", "cheats: no threats holds the hacker attack"));
            l.Add(Field(typeof(CultManager), "normalSpawnFireWindow", "cheats: no threats holds the cult's window"));
            l.Add(Method(typeof(ShadowProductObject), "RefreshMe", "cheats: an open shop shows a free delivery as shipped"));
            l.Add(Field(typeof(HackerManager), "fireWindowTimeStamp", "cheats: no threats holds the hacker attack"));
            l.Add(Field(typeof(HackerManager), "fireWindowActive", "cheats: a hacker attack now"));
            foreach (string f in new[] { "delayTimeStamp", "delayWindow", "markerTimeStamp", "markerWindow", "delayActive", GameCompat.DollReleasedField, "dollMakerActivated", "myDollMakerData" })
                l.Add(Field(typeof(DollMakerManager), f, "cheats: the doll maker now (only before his quest)"));
            l.Add(Method(typeof(DollMakerManager), "triggerDollMakerSpawn", "cheats: the doll maker now"));
            l.Add(Method(typeof(DollMakerManager), "ReleaseTheDollMaker", "cheats: the doll maker now"));
            l.Add(Field(typeof(BreatherManager), "threatsActive", "cheats: the breather's rolls have begun"));
            l.Add(Field(typeof(BreatherManager), "firstProductWasPickedUp", "cheats: the breather comes after the first delivery"));
            l.Add(Method(typeof(HitManManager), "stageHitmanPatrol", "cheats: the hitman now"));
            l.Add(Method(typeof(VirusManager), "ForceVirus", "cheats: a virus"));
            foreach (string f in new[] { "gameHour", "gameMin", "curTimeStamp", "myTimeData" })
                l.Add(Field(typeof(TimeKeeper), f, "cheats: skip time"));
            l.Add(Method(typeof(TimeKeeper), "GetCurrentTimeString", "cheats: skip time"));
            l.Add(Method(typeof(ProductsManager), "ShipProduct", "cheats: a free delivery"));
            l.Add(Property(typeof(ProductsManager), "ShadowMarketProducts", "cheats: a free delivery"));
            l.Add(Field(typeof(TheCloud), "keys", "cheats: reveal the next key"));
            l.Add(Field(typeof(TextDocManager), "currentTextDocIcons", "cheats: reveal the next key"));
            l.Add(Method(typeof(TextDocManager), "CreateTextDoc", "cheats: reveal the next key"));
            l.Add(Field(typeof(SoundLookUp), "KeyFound", "cheats: reveal the next key"));
            // 0.13.3: the keys the game really shows the hacker (Patches/KeyWatch.cs), for every console's PC panel
            l.Add(Patch(typeof(audioSlinger), "PlaySound", "host: the key-found sound of a click on a key site (keys found)",
                typeof(KeyWatch), "PlaySoundPostfix", "postfix"));
            l.Add(Patch(typeof(TextDocManager), "CreateTextDoc", "host: a Key<N>.txt on the desktop (keys found)",
                typeof(KeyWatch), "CreateTextDocPostfix", "postfix"));
            l.Add(Field(typeof(TextDocManager), "myData", "host: key files of a loaded game count as found"));
            // 0.15.2: the keys that need no click (owner report 10 Nov 2026)
            l.Add(Patch(typeof(AnnBehaviour), "checkToSeeIfPageIsTapped", "host: a plain-sight key written on the page the browser shows (keys found)",
                typeof(KeyWatch), "PageShownPostfix", "postfix"));
            l.Add(Patch(typeof(TheCloud), "GetCurrentPageSourceCode", "host: a source-code key in the source view the hacker opened (keys found)",
                typeof(KeyWatch), "SourceShownPostfix", "postfix"));
            foreach (string m in new[] { "PLAIN_SIGHT", "SOURCE_CODE", "CLICK_TO_FILE", "CLICK_TO_PLAIN_SIGHT" })
                l.Add(Field(typeof(KEY_DISCOVERY_MODES), m, "host: the four ways a page hides its key (keys found)"));
            l.Add(Field(typeof(WebSiteDefinition), "IsTapped", "host: key sites visited"));
            // fixes of the game's own browser bugs (Patches/BrowserFixes.cs): dead pages and wiki links, stuck Ctrl/Alt/Shift
            l.Add(PatchBoth(typeof(AnnBehaviour), "pageLoaded", "browser fix: a page's click functions and wiki links are set up on the page that loaded",
                typeof(BrowserFixes), "PageLoadedPrefix", "PageLoadedPostfix"));
            l.Add(Patch(typeof(ZenFulcrum.EmbeddedBrowser.Browser), "get_IsLoaded", "browser fix: a loaded page counts as loaded while pageLoaded sets it up",
                typeof(BrowserFixes), "IsLoadedPostfix", "postfix"));
            l.Add(Patch(typeof(ZenFulcrum.EmbeddedBrowser.Browser), "HandleInput", "browser fix: a modifier whose key-up was lost is released",
                typeof(BrowserFixes), "HandleInputPostfix", "postfix"));
            l.Add(Field(typeof(ZenFulcrum.EmbeddedBrowser.Browser), "loadPending", "browser fix: no new navigation since the load event"));
            l.Add(Field(typeof(ZenFulcrum.EmbeddedBrowser.Browser), "browserId", "browser fix: the native browser a key-up goes to"));
            // fix of the game's 50 Hz walking (Patches/SmoothWalk.cs)
            l.Add(PatchBoth(typeof(moveableController), "FixedUpdate", "smooth walk: the camera before and after a movement step",
                typeof(SmoothWalk), "StepPrefix", "StepPostfix"));
            l.Add(Field(typeof(baseController), "MyCamera", "smooth walk: the camera drawn between two steps"));
            // 0.14.0: the Assistant panel reads the key cue, the cracked networks and the key list
            l.Add(Field(typeof(DesktopUI), "ANN_KEY_CUE", "assistant: the key cue lit up on a page"));
            l.Add(Property(typeof(InventoryManager), "OwnsKeyCue", "assistant: the hacker owns the key cue"));
            l.Add(Field(typeof(SteamSlinger), "crackedWifiNetworks", "assistant: the networks the hacker cracked"));
            l.Add(Field(typeof(WifiNetworkDefinition), "networkPassword", "assistant: the password a cracked network showed"));
            l.Add(Method(typeof(WifiManager), "GetAllWifiNetworks", "assistant: every network of the building"));
            // 0.14.1: the Wifi helper, Tenants, Threats and Lucas trainer tabs
            l.Add(Field(typeof(WifiManager), "wifiHotSpots", "assistant: the dongle spots with the networks each reaches"));
            l.Add(Method(typeof(WifiManager), "GetCurrentWifiNetworks", "assistant: the networks in range of the dongle now"));
            l.Add(GameCompat.Plus ? Property(typeof(InventoryManager), "WifiDongleLevel", "assistant: the bars the dongle adds") : Method(typeof(InventoryManager), "GetWifiBoostLevel", "assistant: the bars the dongle adds"));
            l.Add(Property(GameCompat.LeetType, "LeetMode", "assistant: the difficulty"));
            l.Add(Field(typeof(WifiHotspotObject), "myWifiNetworks", "assistant: the networks of one dongle spot"));
            l.Add(Field(typeof(WifiHotspotObject), "HighlightBase", "assistant: where a dongle spot is (its room)"));
            foreach (string f in new[] { "networkTrackRate", "networkTrackProbability", "networkChannel", "networkStrength", "networkRandPortStart", "networkRandPortEnd",
                "networkInjectionRandStart", "networkInjectionRandEnd", "networkMaxInjectionAmount", "networkInjectionCoolOffTime", "networkCoolOffTime", "networkSecurity" })
                l.Add(Field(typeof(WifiNetworkDefinition), f, "assistant: the wifi helper's numbers"));
            foreach (string f in new[] { "minScanTime", "maxScanTime", "minCrackTime", "maxCrackTime" })
            {
                l.Add(Field(typeof(skyBreakWEPBehavior), f, "assistant: the WEP cracker's times"));
                l.Add(Field(typeof(skyBreakWPABehavior), f, "assistant: the WPA cracker's times"));
                l.Add(Field(typeof(skyBreakWPA2Behavior), f, "assistant: the WPA2 cracker's times"));
            }
            l.Add(Field(typeof(skyBreakBehavior), "wpaCracking", "assistant: is the WPA cracker owned"));
            l.Add(Field(typeof(skyBreakBehavior), "wpa2Cracking", "assistant: is the WPA2 cracker owned"));
            l.Add(Field(typeof(TenantTrackManager), "tenantData", "assistant: the building's tenants"));
            foreach (string f in new[] { "tenantUnit", "tenantName", "tenantAge", "tenantNotes", "tenantSex", "canBeTagged" })
                l.Add(Field(typeof(TenantData), f, "assistant: a tenant of the building"));
            l.Add(Property(typeof(HitManManager), "Data", "assistant: Lucas's numbers"));
            foreach (string f in new[] { "KeysRequiredToTrigger", "FireWindowMin", "FireWindowMax", "LockPickingTime", "MaxPeakCount", "CheckPeakingInterval" })
                l.Add(Field(typeof(HitmanDataDefinition), f, "assistant: Lucas's numbers"));
            foreach (string f in new[] { Core.Assistant.LucasTrainer.LockPickId, "LoudDoorBang", "SlamOpenDoor", "SlamOpenDoor2", "ItemPickUp1", "ItemPickUp2", "ItemPutDown1", "HolyClick",
                "MouseClick", "FloorHit", "BodyHit", "HeadHit", "MenuClick", "PuzzleGoodClick", "PuzzleFailClick", "CantBuyItem" })
                l.Add(Field(typeof(SoundLookUp), f, "assistant: a sound of the Lucas trainer"));
            l.Add(Field(typeof(WebPageDefinition), "KeyDiscoverMode", "host: a key sound on a click-to-show page"));
            l.Add(Method(typeof(TheCloud), "CheckIfSiteWasTapped", "host: a key sound on a tapped page"));
            l.Add(Method(GameCompat.CurrencyType, "RemoveCurrency", "cheats: remove coins"));

            // Mode A (M5): the guard's clicks on shared things are requests to the host (guest prefixes, Patches/GuestInteractions.cs);
            // the mirror's own replays pass. The host's doors measure the guard too before they close.
            l.Add(Patch(typeof(DoorTrigger), "leftClickAction", "guard: a door click is a request to the host", typeof(GuestInteractions), "DoorLeftClickPrefix", null));
            l.Add(Patch(typeof(DoorTrigger), "rightClickAction", "guard: a lock click is a request to the host", typeof(GuestInteractions), "DoorRightClickPrefix", null));
            l.Add(Patch(typeof(LightTrigger), "triggerLights", "guard: a light switch is a request to the host", typeof(GuestInteractions), "LightPrefix", null));
            l.Add(Patch(typeof(PowerBehaviour), "SwitchPowerOn", "guard: the breaker is a request to the host", typeof(GuestInteractions), "BreakerPrefix", null));
            l.Add(Patch(typeof(PowerComputerTrigger), "powerOnComputer", "guard: the PC's power button is the hacker's", typeof(GuestInteractions), "PcPrefix", null));
            l.Add(Patch(typeof(switchToComputerController), "switchToComputerCon", "guard: the PC is the hacker's", typeof(GuestInteractions), "PcPrefix", null));
            l.Add(Patch(typeof(ShippedProductObject), "pickUpPackage", "guard: picking up a box is a request (it goes into the hacker's inventory)", typeof(GuestInteractions), "PackagePrefix", null));
            l.Add(Patch(typeof(MotionSensorObject), "enterPlacementMode", "guard: picking up a motion sensor is a request", typeof(GuestInteractions), "SensorTakePrefix", null));
            l.Add(Patch(typeof(MotionSensorObject), "PlaceMe", "guard: placing a motion sensor is a request", typeof(GuestInteractions), "SensorPlacePrefix", null));
            l.Add(Patch(typeof(MotionSensorManager), "ReturnMotionSensor", "guard: putting a sensor back is a request", typeof(GuestInteractions), "SensorReturnPrefix", null));
            l.Add(Patch(typeof(DollMakerMarkerBehaviour), "wasPickedUp", "guard: picking up the doll maker's marker is a request", typeof(GuestInteractions), "MarkerTakePrefix", null));
            l.Add(Patch(typeof(DollMakerMarkerTrigger), "placeMarker", "guard: placing the marker is a request", typeof(GuestInteractions), "MarkerPlacePrefix", null));
            l.Add(Patch(typeof(DoorTrigger), "updatePlayerDistance", "host, mode A: a door does not close while the guard stands in it", typeof(GuestInteractions), "DoorDistancePostfix", "postfix"));
            l.Add(Field(typeof(DoorTrigger), "playersCurrentDistance", "host, mode A: the door's measured distance includes the guard"));
            l.Add(Field(typeof(DoorTrigger), "DoorIsLockedSFX", "guard: a refused door sounds locked"));
            // Mode A: the guard world (Game/Modes/Guard/GuardObjects.cs), read on the host and replayed on the guest.
            foreach (string f in new[] { "currentShippedProducts" })
                l.Add(Field(typeof(ProductsManager), f, "mode A: the delivered boxes"));
            l.Add(Method(typeof(ProductsManager), "directShipProduct", "guest, mode A: a box that is already down"));
            l.Add(Method(typeof(ProductsManager), "productWasPickedUp", "guest, mode A: a picked-up box goes back to the pool"));
            l.Add(Property(typeof(ProductsManager), "ShippedProductParent", "mode A: a box the drone let go of"));
            foreach (string f in new[] { "myProduct", "myInteractionHook", "pickUpPackageSFX" })
                l.Add(Field(typeof(ShippedProductObject), f, "mode A: a delivered box"));
            l.Add(Method(typeof(ShippedProductObject), "pickUpPackage", "host, mode A: the guard's pick-up runs the game's"));
            // 0.12.1 (decisions R104): a box waiting for the busy drone is not landed; a picked-up box stays out of the pool
            // until the pick-up's timer has moved it; the guest's drone lets go of a box picked up on the host
            l.Add(Patch(typeof(ProductsManager), "productWasPickedUp", "host, mode A: a picked-up box stays out of the pool until its timer ran", typeof(Modes.Guard.GuardHost), "PickedUpPostfix", "postfix"));
            l.Add(Field(typeof(ProductsManager), "shippedProductPool", "host, mode A: a picked-up box held back from the pool"));
            l.Add(Property(typeof(BehaviourManager), "DroneBehaviour", "mode A: the delivery drone"));
            foreach (string f in new[] { "pendingProducts", "currentShippingProduct" })
                l.Add(Field(typeof(DroneBehaviour), f, "mode A: a box waiting for the drone or carried by it is not landed"));
            foreach (string f in new[] { "currentActiveMotionSensor", "myData", "MotionSensorPlaced", "MotionSensorWasReturned" })
                l.Add(Field(typeof(MotionSensorManager), f, "mode A: the motion sensors the guard carries and places"));
            foreach (string f in new[] { GameCompat.SensorPlacedField, "myMeshRenderer", "myInteractionHook" })
                l.Add(Field(typeof(MotionSensorObject), f, "mode A: a motion sensor shown, hidden or placed"));
            l.Add(Method(typeof(MotionSensorObject), "enterPlacementMode", "guest, mode A: the guard picks up a sensor"));
            l.Add(Method(typeof(MotionSensorObject), "SetPlaceMe", "mode A: a sensor placed like a saved one"));
            l.Add(Field(typeof(MotionSensorPlacementBehaviour), "motionSensorObjectMeshRenderer", "guest, mode A: the placement preview"));
            l.Add(Method(typeof(SerTrans), "Convert", "mode A: a placed sensor's transform"));
            foreach (string f in new[] { "theMaker", "markerTriggers", "activeUnitNumber", "markerDefaultSpawnPOS", "markerDefaultSpawnROT" })
                l.Add(Field(typeof(DollMakerManager), f, "mode A: the doll maker's marker"));
            foreach (string f in new[] { "myMesh", "myInteractionHook" })
                l.Add(Field(typeof(DollMakerMarkerBehaviour), f, "mode A: the doll maker's marker"));
            l.Add(Field(typeof(DollMakerMarkerTrigger), "lockedOut", "mode A: the tenant doors that still take the marker"));

            // Mode A co-op threat rules (M6, Game/Modes/Guard/CoopHost.cs and CoopGuest.cs): the host picks when a threat goes for
            // the guard, the guard's machine runs it with the kill-switch lifted for that threat only.
            l.Add(Patch(typeof(CultSpawnDefinition), "InvokeSpawnEvent", "host, mode A: a cult spawn rolls its target (the guard gets one of the guard's place)", typeof(Modes.Guard.CoopHost), "CultSpawnPrefix", null));
            l.Add(Patch(typeof(HitmanPatrolBehaviour), "mainRoomHunt", "host, mode A: the hitman's search watches the guard", typeof(Modes.Guard.CoopHost), "HuntPostfix", "postfix"));
            l.Add(Patch(typeof(HitmanPatrolBehaviour), "ReachedPatrolExitPoint", "host, mode A: the search is over", typeof(Modes.Guard.CoopHost), "HuntEndPostfix", "postfix"));
            l.Add(Patch(typeof(HitManManager), "DeSpawn", "host, mode A: the hitman's visit is over", typeof(Modes.Guard.CoopHost), "HuntEndPostfix", "postfix"));
            l.Add(Patch(typeof(HitManManager), "outSideMainRoomAction", "host, mode A: he waits behind the hacker's doors (held shut for the guard)", typeof(Modes.Guard.CoopHost), "OutsidePostfix", "postfix"));
            l.Add(Patch(typeof(HitmanBehaviour), "TriggerAnim", "host, mode A: the lock pick (the guard at the peephole delays it)", typeof(Modes.Guard.CoopHost), "HitmanAnimPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherManager), "PlayerSpawnedToDeadDrop", "guard: arriving at the dead drop asks the host's breather roll", typeof(Modes.Guard.CoopGuest), "EnteredDeadDropPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherManager), "PlayerLeftDeadDrop", "guard: leaving the dead drop", typeof(Modes.Guard.CoopGuest), "LeftDeadDropPostfix", "postfix"));
            l.Add(Patch(typeof(BreatherManager), "TriggerSafeDeSpawn", "guard: the breather walked away (survived)", typeof(Modes.Guard.CoopGuest), "BreatherGonePostfix", "postfix"));
            l.Add(Patch(typeof(CultManager), "DeSpawn", "guard: the cult figure left (survived)", typeof(Modes.Guard.CoopGuest), "CultGonePostfix", "postfix"));
            foreach (string f in new[] { "normalSpawns", "darkSpawns", "normalSpawnLookUp", "darkSpawnLookUp" })
                l.Add(Field(typeof(CultManager), f, "mode A: the cult spawn the guard's machine runs"));
            l.Add(Method(typeof(CultSpawnDefinition), "InvokeSpawnEvent", "guard: the cult spawn of the guard's place"));
            l.Add(Property(typeof(HitManManager), "LockPickTimer", "host, mode A: the guard at the peephole delays the lock pick"));
            l.Add(Property(typeof(HitManManager), "Data", "host, mode A: the hitman's peek rules for the guard"));
            foreach (string f in new[] { "CheckPeakingInterval", "MaxPeakCount", "LockPickingTime" })
                l.Add(Field(typeof(HitmanDataDefinition), f, "host, mode A: the hitman's rules for the guard"));
            l.Add(Field(typeof(Timer), "duration", "host, mode A: the lock pick's timer grows by the guard's delay"));
            l.Add(Method(typeof(HitManManager), "GunFlashGameOver", "guard: the hitman's jump ends in the game's own shot"));
            l.Add(Field(typeof(HitmanBehaviour), "GunFlashDoneEvents", "guard: the hitman's jump ends in the game's own shot"));
            l.Add(Field(typeof(hideController), "PlayerPeakingEvent", "guard: a look out of a hiding spot (the host's search counts it)"));
            foreach (string f in new[] { "doubleVis", "lensDistBlurPost" })
                l.Add(Field(typeof(MainCameraHook), f, "guard down: the jump's camera effects are switched off for the console"));
            l.Add(Method(typeof(deskController), "switchToRoamController", "guard: the respawn stands the guard up"));
            l.Add(Field(typeof(SpawnToLobbyTrigger), "LobbyPOS", "guard: the respawn puts the guard in the lobby"));
            l.Add(Method(typeof(roamController), "SpawnMeTo", "guard: the respawn puts the guard in the lobby"));
            foreach (string j in new[] { "HitmanFloor1Jump", "HitmanFloor3Jump", "HitmanFloor5Jump", "HitmanFloor6Jump", "HitmanFloor8Jump", "HitmanFloor10Jump",
                "HitmanStairWayDoor1Jump", "HitmanStairWayDoor3Jump", "HitmanStairWayDoor5Jump", "HitmanStairWayDoor6Jump", "HitmanStairWayDoor8Jump", "HitmanStairWayDoor10Jump" })
                l.Add(TypeNamed(j, "guard: the hitman's hallway ambush (the game's jump class)"));
            // Core CoopRules' copies of the game's enum values (the rules table reads the guard's mirrored location and state)
            string[] locs = { "UNKNOWN", "MAIN_ROON", "BATH_ROOM", "HALL_WAY10", "HALL_WAY8", "HALL_WAY6", "HALL_WAY5", "HALL_WAY3", "HALL_WAY1", "STAIR_WAY",
                "MAINTENANCE_ROOM", "LOBBY", "OUTSIDE", "DEAD_DROP", "LOBBY_COMPUTER", "DEAD_DROP_ROOM" };
            for (int i = 0; i < locs.Length; i++) l.Add(RuleEnum(typeof(PLAYER_LOCATION), locs[i], (byte)i));
            l.Add(RuleEnum(typeof(PLAYER_STATE), "ROAMING", Core.Rules.CoopRules.StateRoaming));
            l.Add(RuleEnum(typeof(PLAYER_STATE), "DESK", Core.Rules.CoopRules.StateDesk));
            l.Add(RuleEnum(typeof(PLAYER_STATE), "PEEPING", Core.Rules.CoopRules.StatePeeping));
            l.Add(RuleEnum(typeof(PLAYER_STATE), "HIDING", Core.Rules.CoopRules.StateHiding));
            l.Add(RuleEnum(typeof(PLAYER_STATE), "BRACE", Core.Rules.CoopRules.StateBrace));

            // Building cameras: a feed lights what Camera.main's distance culling would show at its spot (no patches).
            foreach (string f in new[] { "renderers", "lights", "interactiveLights", "bounds", "cullDistance" })
                l.Add(Field(typeof(DistanceLOD), f, "guest: a camera feed switches on the area hidden by distance"));
            foreach (string f in new[] { "enableForceEnableHotZones", "enableHotZones" })
                l.Add(Field(typeof(DistanceLOD), f, "guest: a camera in a hot zone shows what the game shows a player standing there"));
            foreach (string f in new[] { "lodLight", "center", "beginFadeDistance", "endFadeDistance", "defaultIntensity", "defaultRange", "intensity", "range", "defaultShadows" })
                l.Add(Field(typeof(LightFadeLOD), f, "guest: a camera feed lights the stairwell lamps as seen from its spot"));
            return l;
        }

        static HookTarget PatchBoth(Type t, string method, string purpose, Type patchClass, string prefix, string postfix)
        {
            return new HookTarget
            {
                Id = t.Name + "." + method + " (pre+post)",
                Purpose = purpose,
                Resolve = () => AccessTools.Method(t, method),
                Prefix = AccessTools.Method(patchClass, prefix),
                Postfix = AccessTools.Method(patchClass, postfix),
            };
        }

        static void Skip(List<HookTarget> l, Type t, string method, string purpose)
        {
            l.Add(Patch(t, method, "guest kill-switch: " + purpose, typeof(GuestSchedulers), "SkipPrefix", null));
        }

        /// <summary>The kill-switch on methods only WTTG2+ has, by type name (a missing type shows up in the audit).</summary>
        static void SkipPlus(List<HookTarget> l, string type, string purpose, params string[] methods)
        {
            foreach (string m in methods) l.Add(PlusPatch(type, m, "guest kill-switch on WTTG2+: " + purpose, "SkipPrefix"));
        }

        static HookTarget PlusPatch(string type, string method, string purpose, string prefix)
        {
            return PlusHook(type, method, purpose, typeof(GuestSchedulers), prefix, null);
        }

        static HookTarget PlusHook(string type, string method, string purpose, Type patchClass, string prefix, string postfix)
        {
            return new HookTarget
            {
                Id = type + "." + method,
                Purpose = purpose,
                Resolve = () => GameCompat.TypeOf(type) != null ? AccessTools.Method(GameCompat.TypeOf(type), method) : null,
                Prefix = prefix != null ? AccessTools.Method(patchClass, prefix) : null,
                Postfix = postfix != null ? AccessTools.Method(patchClass, postfix) : null,
            };
        }

        static HookTarget PlusSkipAndPost(string type, string method, string purpose, Type patchClass, string postfix)
        {
            return new HookTarget
            {
                Id = type + "." + method,
                Purpose = purpose,
                Resolve = () => GameCompat.TypeOf(type) != null ? AccessTools.Method(GameCompat.TypeOf(type), method) : null,
                Prefix = AccessTools.Method(typeof(GuestSchedulers), "SkipPrefix"),
                Postfix = AccessTools.Method(patchClass, postfix),
            };
        }

        static HookTarget PlusField(string type, string name, string purpose)
        {
            return new HookTarget
            {
                Id = type + "." + name,
                Purpose = purpose,
                Resolve = () => GameCompat.TypeOf(type) != null ? AccessTools.Field(GameCompat.TypeOf(type), name) : null,
            };
        }

        static HookTarget PlusMethod(string type, string name, string purpose)
        {
            return new HookTarget
            {
                Id = type + "." + name + "()",
                Purpose = purpose,
                Resolve = () => GameCompat.TypeOf(type) != null ? AccessTools.Method(GameCompat.TypeOf(type), name) : null,
            };
        }

        static HookTarget PlusProp(string type, string name, string purpose)
        {
            return new HookTarget
            {
                Id = type + "." + name,
                Purpose = purpose,
                Resolve = () => GameCompat.TypeOf(type) != null ? AccessTools.Property(GameCompat.TypeOf(type), name) : null,
            };
        }

        static HookTarget Patch(Type t, string method, string purpose, Type patchClass, string patchMethod, string kind)
        {
            MethodInfo pm = AccessTools.Method(patchClass, patchMethod);
            return new HookTarget
            {
                Id = t.Name + "." + method,
                Purpose = purpose,
                Resolve = () => AccessTools.Method(t, method),
                Prefix = kind == "postfix" ? null : pm,
                Postfix = kind == "postfix" ? pm : null,
            };
        }

        static HookTarget Method(Type t, string name, string purpose)
        {
            return new HookTarget { Id = t.Name + "." + name + "()", Purpose = purpose, Resolve = () => AccessTools.Method(t, name) };
        }

        static HookTarget Field(Type t, string name, string purpose)
        {
            return new HookTarget { Id = t.Name + "." + name, Purpose = purpose, Resolve = () => AccessTools.Field(t, name) };
        }

        static HookTarget Property(Type t, string name, string purpose)
        {
            return new HookTarget { Id = t.Name + "." + name, Purpose = purpose, Resolve = () => AccessTools.Property(t, name) };
        }

        /// <summary>An enum member of the game that must still have <paramref name="expected"/> as its value.</summary>
        static HookTarget EnumValue(Type t, string name, byte expected)
        {
            return new HookTarget
            {
                Id = t.Name + "." + name + " = " + expected,
                Purpose = "player model: the other player's pose from the mirrored states (Core AvatarMotion)",
                AvatarEnum = true,
                Resolve = () =>
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Static);
                    if (f == null) return null;
                    long v = Convert.ToInt64(f.GetValue(null));
                    if (v != expected) throw new InvalidOperationException("the game has " + v + ", Core AvatarMotion uses " + expected);
                    return f;
                },
            };
        }

        /// <summary>An enum member of the game that must still have <paramref name="expected"/> as its value (not tied to the player model).</summary>
        static HookTarget CheckedEnum(Type t, string name, byte expected, string purpose)
        {
            return new HookTarget
            {
                Id = t.Name + "." + name + " = " + expected,
                Purpose = purpose,
                Resolve = () =>
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Static);
                    if (f == null) return null;
                    long v = Convert.ToInt64(f.GetValue(null));
                    if (v != expected) throw new InvalidOperationException("the game has " + v + ", mod expects " + expected);
                    return f;
                },
            };
        }

        /// <summary>An enum member of a WTTG2+-only enum type resolved by name.</summary>
        static HookTarget PlusCheckedEnum(string type, string name, byte expected, string purpose)
        {
            return new HookTarget
            {
                Id = type + "." + name + " = " + expected,
                Purpose = purpose,
                Resolve = () =>
                {
                    Type t = GameCompat.TypeOf(type);
                    if (t == null) return null;
                    FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Static);
                    if (f == null) return null;
                    long v = Convert.ToInt64(f.GetValue(null));
                    if (v != expected) throw new InvalidOperationException("the game has " + v + ", mod expects " + expected);
                    return f;
                },
            };
        }

        /// <summary>An enum member of the game whose value Core CoopRules copies (M6); a mismatch fails the audit.</summary>
        static HookTarget RuleEnum(Type t, string name, byte expected)
        {
            return new HookTarget
            {
                Id = t.Name + "." + name + " = " + expected + " (co-op rules)",
                Purpose = "mode A: the co-op rules read the guard's mirrored location and state (Core CoopRules)",
                Resolve = () =>
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Static);
                    if (f == null) return null;
                    long v = Convert.ToInt64(f.GetValue(null));
                    if (v != expected) throw new InvalidOperationException("the game has " + v + ", Core CoopRules uses " + expected);
                    return f;
                },
            };
        }

        /// <summary>A game type the mod creates by name (the hitman's jump classes).</summary>
        static HookTarget TypeNamed(string name, string purpose)
        {
            return new HookTarget { Id = name + " (type)", Purpose = purpose, Resolve = () => AccessTools.TypeByName(name) };
        }

        /// <summary>
        /// Why the game model cannot read the mirrored states (an enum value changed or is missing), or null; the other player
        /// is then the primitive ghost.
        /// </summary>
        public static string AvatarEnumProblem()
        {
            foreach (HookTarget h in All)
            {
                if (!h.AvatarEnum) continue;
                if (h.Resolved == null && h.Error == null) Resolve(h);
                if (h.Error != null) return "game enum " + h.Id + ": " + h.Error;
            }
            return null;
        }

        static void Resolve(HookTarget h)
        {
            try
            {
                h.Resolved = h.Resolve();
                if (h.Resolved == null) h.Error = "not found";
                else if (h.IsPatch && (h.Prefix ?? h.Postfix) == null) h.Error = "patch method missing";
            }
            catch (Exception e)
            {
                h.Error = e.GetType().Name + ": " + e.Message;
            }
        }

        static HookTarget Event(Type t, string name, string purpose)
        {
            return new HookTarget
            {
                Id = t.Name + "." + name + " (event)",
                Purpose = purpose,
                Resolve = () => t.GetEvent(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic),
            };
        }

        /// <summary>Resolves every entry; returns the number of failures.</summary>
        public static int Audit()
        {
            int failed = 0;
            foreach (HookTarget h in All)
            {
                Resolve(h);
                if (h.Error != null)
                {
                    failed++;
                    MpLog.Error("hook audit: MISSING " + h.Id + " (" + h.Purpose + "): " + h.Error);
                }
            }
            MpLog.Info("hook audit: " + (All.Count - failed) + "/" + All.Count + " resolved" + (failed == 0 ? " (all green)" : ""));
            return failed;
        }

        public static void ApplyPatches(Harmony harmony)
        {
            foreach (HookTarget h in All)
            {
                if (!h.IsPatch || h.Error != null) continue;
                var original = h.Resolved as MethodBase;
                if (original == null) continue;
                try
                {
                    harmony.Patch(original,
                        h.Prefix != null ? new HarmonyMethod(h.Prefix) : null,
                        h.Postfix != null ? new HarmonyMethod(h.Postfix) : null);
                    h.Patched = true;
                }
                catch (Exception e)
                {
                    h.Error = "patch failed: " + e.Message;
                    MpLog.Error("could not patch " + h.Id + ": " + e);
                }
            }
        }

        public static bool AllGreen
        {
            get
            {
                foreach (HookTarget h in All)
                    if (h.Error != null || (h.IsPatch && !h.Patched)) return false;
                return true;
            }
        }
    }
}
