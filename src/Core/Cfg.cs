using BepInEx.Configuration;
using UnityEngine;

namespace LateJoin.Core
{
    public enum SpawnLocation
    {
        Truck,
        NearHost,
    }

    public enum TimeoutAction
    {
        /// <summary>Stop waiting for the joiner (barriers ignore them) but keep them in the room.</summary>
        Exclude,
        /// <summary>Exclude and kick them with the game's own kick event.</summary>
        Kick,
    }

    internal static class Cfg
    {
        internal static ConfigEntry<bool> Enabled;

        internal static ConfigEntry<bool> AllowInTruck;
        internal static ConfigEntry<bool> AllowInShop;
        internal static ConfigEntry<bool> AllowInLevel;
        internal static ConfigEntry<bool> CloseWhenAllExtracted;
        internal static ConfigEntry<bool> CloseWhenAllDead;
        internal static ConfigEntry<int> MaxLoadingJoiners;
        internal static ConfigEntry<bool> SoftClose;
        internal static ConfigEntry<float> ReopenDelaySeconds;
        internal static ConfigEntry<KeyCode> LockToggleKey;
        internal static ConfigEntry<bool> KickBlockingJoiner;
        internal static ConfigEntry<float> BlockingGraceSeconds;
        internal static ConfigEntry<bool> EarlyStartRelease;

        internal static ConfigEntry<SpawnLocation> Spawn;
        internal static ConfigEntry<bool> RejoinKeepsDeath;
        internal static ConfigEntry<bool> HoldSpawnPosition;

        internal static ConfigEntry<int> RpcsPerFrame;
        internal static ConfigEntry<float> InSceneTimeout;
        internal static ConfigEntry<float> GeneratedTimeout;
        internal static ConfigEntry<float> JoinedTimeout;
        internal static ConfigEntry<TimeoutAction> OnTimeout;

        // Host-side catch-up for late joiners WITHOUT the mod (docs/vanilla-sync-research.md; item numbers in brackets).
        internal static ConfigEntry<bool> HoldLoadingScreen;
        internal static ConfigEntry<float> HoldMaxSeconds;
        internal static ConfigEntry<bool> StatsCache;
        internal static ConfigEntry<bool> BroomBreak;
        internal static ConfigEntry<bool> HeadCosmeticsCache;
        internal static ConfigEntry<bool> HeadSetupRepair;
        internal static ConfigEntry<bool> ClownFanout;
        internal static ConfigEntry<bool> FloorWithhold;
        internal static ConfigEntry<bool> ExtractionReplay;
        internal static ConfigEntry<bool> FogTour;
        internal static ConfigEntry<bool> VehicleRebuild;
        internal static ConfigEntry<bool> BlenderPop;
        internal static ConfigEntry<bool> PropSwitchGhost;
        internal static ConfigEntry<bool> MapToolSync;
        internal static ConfigEntry<bool> GrabUpgrades;
        internal static ConfigEntry<bool> EnemyTargetCache;
        internal static ConfigEntry<bool> TumbleRefresh;
        internal static ConfigEntry<bool> VoiceMixerRepair;
        internal static ConfigEntry<bool> HotbarGuard;
        internal static ConfigEntry<bool> AvoidBadServers;
        internal static ConfigEntry<string> AvoidServers;
        internal static ConfigEntry<bool> LoadingWatchdog;
        internal static ConfigEntry<bool> GhostRepair;
        internal static ConfigEntry<bool> QuietLateRpcs;
        internal static ConfigEntry<bool> SpeechSynthGuard;

        internal static ConfigEntry<bool> ClientFixes;
        internal static ConfigEntry<bool> LoadingStatus;
        internal static ConfigEntry<bool> Verbose;
        internal static ConfigEntry<bool> IgnorePendingInArenaAndTruck;
        internal static ConfigEntry<bool> JoinDiagnostics;
        internal static ConfigEntry<bool> JoinRecordFile;
        internal static ConfigEntry<bool> DropStreakNotice;

        /// <summary>
        /// Audit [2]/[4]: BlockingGraceSeconds as used. Capped so other clients stay under vanilla's 25 s "stuck in loading"
        /// prompt even with an older config that still holds the former default of 25.
        /// </summary>
        internal static float BlockingGrace => Mathf.Clamp(BlockingGraceSeconds.Value, 0f, 12f);

        /// <summary>A joiner phase timeout in seconds as used: 0 or less = never.</summary>
        internal static float Timeout(ConfigEntry<float> seconds) => seconds.Value > 0f ? seconds.Value : float.PositiveInfinity;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind("General", "Enabled", true,
                "Turn the mod off completely (restart required).");

            AllowInTruck = c.Bind("Join", "AllowInTruck", true,
                "Host: keep the game joinable in the truck between levels.");
            AllowInShop = c.Bind("Join", "AllowInShop", true,
                "Host: keep the game joinable in the shop.");
            AllowInLevel = c.Bind("Join", "AllowInLevel", true,
                "Host: keep the game joinable during a level in progress.");
            CloseWhenAllExtracted = c.Bind("Join", "CloseWhenAllExtracted", true,
                "Host: close the game once every extraction point is done (the level is about to end).");
            CloseWhenAllDead = c.Bind("Join", "CloseWhenAllDead", true,
                "Host: close the game while everybody is dead, so a joiner cannot cancel the game over.");
            // Replaces OneJoinerAtATime (default on), so saved configs do not keep the old one-joiner limit.
            MaxLoadingJoiners = c.Bind("Join", "MaxLoadingJoiners", 0,
                "Host: how many players may be loading in at the same time; 0 = no limit. Several can join at once: one who enters while another is still building the level only plays a few seconds without fog and music until that one is done. The game still closes while a joiner's build looks stuck (frozen, crawling or over 45 s), or while everyone is already waiting for one.");
            SoftClose = c.Bind("Join", "SoftClose", true,
                "Host: when the game closes only because a joiner is loading or every extraction is done, first hide and lock the Steam lobby and keep the room itself open for up to 15 s, until anyone already let into the Steam lobby has arrived. Without this, a friend who clicked Join Game in that moment gets a \"game closed\" popup.");
            ReopenDelaySeconds = c.Bind("Join", "ReopenDelaySeconds", 3f,
                "Host: seconds to wait after a level is fully generated before it becomes joinable.");
            AvoidBadServers = c.Bind("Join", "AvoidBadServers", true,
                "Host: when you create a public lobby and Photon puts it on a game server where joining players kept losing their connection in your earlier lobbies (see BepInEx/JustLateJoin/servers.txt), ask Photon for another server, up to 5 times. The same for the lobby's voice chat server (up to 3 times, 8 s apart, see voice-servers.txt). Needs Debug.JoinRecordFile.");
            AvoidServers = c.Bind("Join", "AvoidServers", "",
                "Host: Photon game servers to refuse for a new public lobby and its voice chat, whatever their record: address prefixes separated by commas, for example 80.240.97 (a whole subnet) or 80.240.97.59 (one server). Empty = none.");
            LockToggleKey = c.Bind("Join", "LockToggleKey", KeyCode.None,
                "Host: key that locks/unlocks late joining for the current run. None = no key.");
            KickBlockingJoiner = c.Bind("Join", "KickBlockingJoiner", true,
                "Host: kick a joiner that never reported its level modules while it alone holds other players' level setup (fog, colour grading and music), or once it timed out without building the level (it keeps the game closed and would stall the next level).");
            BlockingGraceSeconds = c.Bind("Join", "BlockingGraceSeconds", 8f,
                "Host: seconds a joiner may hold the other players' level setup on its own before KickBlockingJoiner removes it (at most 12). A joiner whose scene never came up in this level is kicked 40-45 s into it (the others play without fog and music until then); one that is still building the level is kicked only after it timed out, or after 2 minutes if its game is frozen or crawling while a later joiner waits for it.");
            EarlyStartRelease = c.Bind("Join", "EarlyStartRelease", true,
                "Host: when only a loading joiner's avatar keeps everyone on the level-start loading screen, mark its loading as done after a few seconds (vanilla offers 'Press Back to exit' 15 s in). Off = only after the joiner timed out.");

            Spawn = c.Bind("Spawn", "SpawnLocation", SpawnLocation.Truck,
                "Host: where a late joiner appears. Truck = the level's normal spawn points. NearHost = next to the host.");
            RejoinKeepsDeath = c.Bind("Spawn", "RejoinKeepsDeath", true,
                "Host: a player who died in this level and rejoins it stays dead (spectating), as if they had never left. Off = they come back alive.");
            HoldSpawnPosition = c.Bind("Spawn", "HoldSpawnPosition", true,
                "Keep the avatar of a player who is still loading at their spawn point, instead of letting it jump between there and the spot their game reports before it has spawned them.");

            RpcsPerFrame = c.Bind("Advanced", "RpcsPerFrame", 8,
                "Host: catch-up messages sent to a joiner per frame. Lower it if the host hitches when someone joins.");
            InSceneTimeout = c.Bind("Advanced", "InSceneTimeoutSeconds", 120f,
                "Host: seconds a joiner may take to load the scene before the timeout action. 0 = no timeout.");
            GeneratedTimeout = c.Bind("Advanced", "GeneratedTimeoutSeconds", 120f,
                "Host: seconds a joiner may take to build the level after loading the scene. The building phase itself gets twice this (it has no progress signal; slow machines need up to 2 minutes). 0 = no timeout.");
            JoinedTimeout = c.Bind("Advanced", "JoinedTimeoutSeconds", 60f,
                "Host: seconds a joiner may take to finish joining after the level is built. 0 = no timeout.");
            OnTimeout = c.Bind("Advanced", "TimeoutAction", TimeoutAction.Exclude,
                "Host: Exclude = stop waiting for a stuck joiner. Kick = also kick them.");

            HoldLoadingScreen = c.Bind("Vanilla", "HoldLoadingScreen", true,
                "Host: hold a vanilla joiner's loading screen while catch-up that would look odd runs; up to HoldMaxSeconds longer.");
            HoldMaxSeconds = c.Bind("Vanilla", "HoldMaxSeconds", 10f,
                "Host: most seconds a vanilla joiner's loading screen is held after its level is built. Capped at 11 s minus the round trip (the game offers 'Press Back to exit' 15 s after that).");
            StatsCache = c.Bind("Vanilla", "StatsCache", true,
                "Host: cache the level-start stats for joiners, so their charging-station crystals and charge bar are right.");
            BroomBreak = c.Bind("Vanilla", "BroomBreak", true,
                "Host: show a vanilla joiner the wizard broom of a box that was already broken open.");
            HeadCosmeticsCache = c.Bind("Vanilla", "HeadCosmeticsCache", true,
                "Host: cache other players' death-head cosmetics for joiners.");
            HeadSetupRepair = c.Bind("Vanilla", "HeadSetupRepair", true,
                "Host: show a dead player to a vanilla joiner as dead (not a standing ghost with a live voice).");
            ClownFanout = c.Bind("Vanilla", "ClownFanout", true,
                "Host: keep clown nose-honk counts exact for vanilla joiners (sends the honk to each player separately).");
            FloorWithhold = c.Bind("Vanilla", "FloorWithhold", true,
                "Host: hold back breakable-floor breaks from a joiner that is still loading and replay them once it can apply them (no errors, no double break).");
            ExtractionReplay = c.Bind("Vanilla", "ExtractionReplay", true,
                "Host: show a vanilla joiner the map floors and tax counter of extraction points that are already done.");
            FogTour = c.Bind("Vanilla", "FogTour", true,
                "Host: reveal the already explored map rooms to a vanilla joiner while its loading screen is held.");
            VehicleRebuild = c.Bind("Vanilla", "VehicleRebuild", true,
                "Host: show a vanilla joiner a vehicle that is already wrecked as wrecked.");
            PropSwitchGhost = c.Bind("Vanilla", "PropSwitchGhost", true,
                "Host: where a valuable was taken before a vanilla player joined, show them the same empty spot as everyone else instead of the furniture or decor that only appears when no valuable spawned there. Done with a short-lived copy of the taken valuable, sent only to the joiner behind its loading screen.");
            MapToolSync = c.Bind("Vanilla", "MapToolSync", true,
                "Host: show a joiner the map tool of players who already have their map out (otherwise it looks put away until they next open it).");
            BlenderPop = c.Bind("Vanilla", "BlenderPop", true,
                "Host: show a vanilla joiner a blender that already popped as popped.");
            GrabUpgrades = c.Bind("Vanilla", "GrabUpgrades", true,
                "Host: give a vanilla player who rejoins their own grab strength, throw and range upgrades.");
            EnemyTargetCache = c.Bind("Vanilla", "EnemyTargetCache", true,
                "Host: cache enemy target registration so a vanilla joiner's enemies know the players already here.");
            TumbleRefresh = c.Bind("Vanilla", "TumbleRefresh", true,
                "Host: refresh other players' tumble launch level for a vanilla joiner (cosmetic).");
            VoiceMixerRepair = c.Bind("Vanilla", "VoiceMixerRepair", true,
                "Host: make sure a vanilla joiner hears players who joined earlier in the same level (re-applies their voice with a hidden revive message).");
            HotbarGuard = c.Bind("Vanilla", "HotbarGuard", true,
                "Host: watch the hotbar of a joiner without the mod in the level they joined into. A late join can skip registering their hotbar slots; then an item put into a slot disappears until the next level. Their hotbar works normally until the host has proof it is broken (they try to store a second item in a slot that already holds one): then the host gives the hidden items back and answers no more hotbar requests from them in that level. Off = vanilla behaviour.");
            LoadingWatchdog = c.Bind("Vanilla", "LoadingWatchdog", true,
                "Host: re-send the other players' 'loading done' messages (at most twice) to a joiner whose loading screen seems stuck. Also, when a joiner is still building the level 12-16 s after the host sent it all rooms, tell its game to stop waiting for missing ones (it may then get in with an unfinished room).");
            GhostRepair = c.Bind("Vanilla", "GhostRepair", true,
                "Host: when a player's game still uses an object that is already gone for everyone else (a leftover copy), remove that copy on their side only.");

            ClientFixes = c.Bind("Client", "Fixes", true,
                "Fixes that help this machine when it joins someone else's game late (the host does not need them, but they make joining smoother). Restart required.");
            LoadingStatus = c.Bind("Client", "LoadingStatus", true,
                "This machine: show a status plate above the name tag of a player who is joining: how far they are, for how long, what they are doing, and their ping. STUCK (host only) = their load timed out. Once they are in: CONNECTED for a few seconds, or NO VOICE while their game is not in the voice chat. Their name and the plate show without looking at them until they are fully in. In Russian when the game is set to Russian.");
            IgnorePendingInArenaAndTruck = c.Bind("Advanced", "IgnorePendingInArenaAndTruck", true,
                "Host: arena game over, crown and race winner, and truck departure ignore late joiners who are still loading or timed out. In the arena race, a player who arrives after the vehicles were handed out is left out and spectates.");
            QuietLateRpcs = c.Bind("Debug", "QuietLateRpcs", true,
                "Host: do not log the game's 'this PhotonView does not exist' warning for messages about an object the host destroyed earlier in this level (players' games send them before the destroy reaches them). One summary line per level instead.");
            SpeechSynthGuard = c.Bind("Debug", "SpeechSynthGuard", true,
                "This machine: stop the text-to-speech 'IndexOutOfRangeException: index + length > size' error (a bug in the game's speech library) by clamping its buffer clear. Restart required.");
            Verbose = c.Bind("Debug", "VerboseLogging", false,
                "Log every catch-up step.");
            JoinDiagnostics = c.Bind("Debug", "JoinDiagnostics", true,
                "Host: log what each joiner does: a line when they enter and leave (time in room, messages received, phases, room state), how far they are while they load, and warnings about a broken room. Off = no such lines, notices or join record file; stuck joiners are still noticed and AvoidBadServers still keeps its record.");
            JoinRecordFile = c.Bind("Debug", "JoinRecordFile", true,
                "Host: also append the join and leave lines to BepInEx/JustLateJoin/joins-YYYYMMDD.log (kept 7 days), so a game restart does not lose them. Needs JoinDiagnostics.");
            DropStreakNotice = c.Bind("Debug", "DropStreakNotice", true,
                "Host: show a notice when several new players in a row leave within seconds without sending anything; recreating the lobby usually fixes that room. Needs JoinDiagnostics.");
        }
    }
}
