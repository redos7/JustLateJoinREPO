using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace LateJoin.Host.Gate
{
    /// <summary>
    /// G6: the Steam lobby id goes to each player once, targeted, and only to players who are not in the
    /// lobby already. The vanilla buffered broadcast (acs/RunManagerPUN.cs:36) makes members who receive
    /// another copy leave the lobby they are in (SteamLobbyManager.OnLobbyEntered has no same-id check, :179-182).
    /// Public/matchmaking games only, like vanilla: in a private game the joiner came through the Steam lobby.
    /// </summary>
    internal static class SteamLobbySync
    {
        /// <summary>Item 19: what the host can tell about a player's Steam lobby membership.</summary>
        private enum Membership { Member, NotMember, Unknown }

        /// <summary>A copy sent to a Steam id is treated as still on its way for this long (item 19, InFlight).</summary>
        private const float InFlightSeconds = 20f;

        // Never cleared on a gate re-open (item 19): a failed enter leaves the joiner's currentLobby set, and any later copy
        // would make it enter and at once leave (OnLobbyEntered leaves currentLobby first, acs/SteamLobbyManager.cs:179-182).
        private static readonly HashSet<string> Sent = new HashSet<string>();
        // Steam id -> (lobby id, realtime sent, actor sent to). Covers a second session of the same Steam id while the first
        // join is in flight. Audit [18]: only while that actor is still in the room; a quick rejoiner is not blocked by its
        // own earlier session.
        private static readonly Dictionary<ulong, (ulong lobby, float at, int actor)> InFlight = new Dictionary<ulong, (ulong, float, int)>();
        private static string _room;
        private static bool _subscribed;

        /// <summary>
        /// Send JoinSteamLobbyRPC to one player if they need it. Never twice for the same actor and lobby, never to a member,
        /// never while membership is unknown (the steamID retry hook below asks again), and never while an earlier copy to the
        /// same Steam id may still be joining.
        /// </summary>
        internal static bool TrySend(Player p, string why)
        {
            if (!Net.IsHost || p == null || p.IsLocal || !GateController.Advertised()) return false;
            var slm = GateController.OwnedLobbyManager();
            var pun = RunManager.instance != null ? RunManager.instance.runManagerPUN : null;
            if (slm == null || pun == null || pun.photonView == null) return false;
            Subscribe();
            var lobby = slm.currentLobby;
            var member = IsMember(lobby, p, out ulong steamId);
            if (member != Membership.NotMember)
            {
                if (member == Membership.Unknown) Log.Debug($"Steam lobby for {p.NickName} ({p.ActorNumber}): membership unknown yet, not sending ({why})");
                return false;
            }

            string roomName = PhotonNetwork.CurrentRoom?.Name;
            if (roomName != _room) { Sent.Clear(); InFlight.Clear(); _room = roomName; }
            ulong lobbyId = lobby.Id;
            if (InFlight.TryGetValue(steamId, out var fl) && fl.lobby == lobbyId && Time.realtimeSinceStartup - fl.at < InFlightSeconds)
            {
                if (fl.actor != p.ActorNumber && Net.PlayerByActor(fl.actor) == null)
                {
                    InFlight.Remove(steamId); // audit [18]: the session it went to has left
                }
                else
                {
                    Log.Debug($"Steam lobby for {p.NickName} ({p.ActorNumber}): a copy sent {Time.realtimeSinceStartup - fl.at:0.0}s ago is still joining");
                    return false;
                }
            }
            string id = lobby.Id.ToString();
            string key = id + ":" + p.ActorNumber;
            if (!Sent.Add(key)) return false;

            // Same argument as the game's send site: the lobby id as a string.
            if (Net.Rpc(pun.photonView, "JoinSteamLobbyRPC", p, id))
            {
                InFlight[steamId] = (lobbyId, Time.realtimeSinceStartup, p.ActorNumber);
                Log.Info($"sent the Steam lobby to {p.NickName} ({p.ActorNumber}): {why}");
                return true;
            }
            Sent.Remove(key);
            return false;
        }

        // The member's join has landed: membership answers from now on.
        private static void Subscribe()
        {
            if (_subscribed) return;
            try
            {
                SteamMatchmaking.OnLobbyMemberJoined += OnMemberJoined;
                _subscribed = true;
            }
            catch (Exception e) { Log.Debug("Steam lobby member hook failed: " + e.Message); }
        }

        private static void OnMemberJoined(Lobby lobby, Friend friend)
        {
            try { InFlight.Remove((ulong)friend.Id); }
            catch { }
        }

        /// <summary>Every player whose scene is up and who is not in the Steam lobby (their RunManagerPUN view exists).</summary>
        internal static void SendToAllMissing(string why)
        {
            try
            {
                if (!Net.IsHost || !GateController.Advertised()) return;
                var nm = NetworkManager.instance;
                if (nm == null) return;
                foreach (var p in PhotonNetwork.PlayerListOthers)
                {
                    if (p != null && nm.instantiatedPlayerAvatarsList.Contains(p)) TrySend(p, why);
                }
            }
            catch (Exception e) { Log.Warn("Steam lobby sweep failed: " + e.GetBaseException().Message); }
        }

        /// <summary>A Photon player's Steam id (Photon user id, else the avatar's steamID), or 0 while it is not known.</summary>
        internal static ulong SteamIdOf(Player p)
        {
            if (p == null) return 0;
            if (ulong.TryParse(p.UserId, out ulong id) && id != 0) return id;
            var avatar = SemiFunc.PlayerAvatarGetFromPhotonPlayer(p);
            if (avatar != null && ulong.TryParse(avatar.steamID, out id) && id != 0) return id;
            if (p.IsLocal && SteamClient.IsValid) return (ulong)SteamClient.SteamId;
            return 0;
        }

        private static Membership IsMember(Lobby lobby, Player p, out ulong steamId)
        {
            steamId = SteamIdOf(p);
            // Item 19: unknown is not "not a member". Wait for the id (RetrySteamLobbyOnId) instead of risking a copy that
            // pulls a member out of the lobby.
            if (steamId == 0) return Membership.Unknown;
            try
            {
                foreach (var m in lobby.Members)
                {
                    if ((ulong)m.Id == steamId) return Membership.Member;
                }
                return Membership.NotMember;
            }
            catch (Exception e)
            {
                // Cannot tell: do not risk pulling a member out of the lobby.
                Log.Debug("Steam lobby member check failed: " + e.Message);
                return Membership.Unknown;
            }
        }
    }

    // Item 19 retry hook: the avatar's steamID becomes known here (the owner's AddToStatsManagerRPC, acs/PlayerAvatar.cs:588-606, or NetworkManager.OnPlayerEnteredRoom, acs/NetworkManager.cs:236-240),
    // which turns an Unknown membership into an answer. Same conditions as the other senders: the lobby menu (vanilla sends
    // there from RunManagerPUN.Start) or a Steam lobby the gate unlocked. TrySend's guards make repeats (every level's new
    // avatars) no-ops for members and for actors already sent to.
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.AddToStatsManagerForced))]
    internal static class RetrySteamLobbyOnId
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (!Net.IsHost || __instance == null || __instance.photonView == null || !GateController.Advertised()) return;
            var owner = __instance.photonView.Owner;
            if (owner == null || owner.IsLocal) return;
            if (SemiFunc.RunIsLobbyMenu() || GateController.SteamUnlocked) SteamLobbySync.TrySend(owner, "player id known");
        }
    }

    // G6 host: replace the buffered broadcast. Vanilla callers: RunManagerPUN.Start in the lobby menu (:26-29)
    // and HostSteamLobby after creating the lobby (:54, any scene).
    [HarmonyPatch(typeof(RunManagerPUN), "SendJoinSteamLobby")]
    internal static class GateSendJoinSteamLobby
    {
        [HarmonyPrefix]
        private static bool Prefix(RunManagerPUN __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            bool acted = false;
            try
            {
                if (!Net.IsHost || __instance == null || __instance.photonView == null) return true;
                var slm = SteamLobbyManager.instance;
                if (slm == null || !slm.currentLobby.Id.IsValid) return true;

                bool lobbyMenu = SemiFunc.RunIsLobbyMenu();
                acted = true;
                if (lobbyMenu) slm.UnlockLobby(_open: true); // vanilla, unchanged
                else if (GateController.IsOpen) GateController.UnlockSteam(Compat.SharePermissionsWhoCanJoin());

                PhotonNetwork.RemoveBufferedRPCs(__instance.photonView.ViewID, "JoinSteamLobbyRPC");
                // While the gate keeps the run closed the lobby stays locked; the gate's next open sends it.
                if (lobbyMenu || GateController.IsOpen) SteamLobbySync.SendToAllMissing("Steam lobby ready");
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("SendJoinSteamLobby replacement failed: " + e.GetBaseException().Message);
                return !acted; // fall back to vanilla only if nothing was sent yet
            }
        }
    }

    // G6: with the buffered copy gone, a lobby-menu joiner gets the id once its scene is up. In a run the
    // catch-up step (and the gate's open sweep) do it instead.
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.PlayerSpawnedRPC))]
    internal static class GateLobbyMenuSteamLobby
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            GateController.Ensure();
            if (!Net.IsHost || _info.Sender == null || !SemiFunc.RunIsLobbyMenu()) return;
            SteamLobbySync.TrySend(_info.Sender, "joined in the lobby menu");
        }
    }

    internal sealed class SteamLobbyStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 200;
        public string Name => "SteamLobby";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            yield return () =>
            {
                // A locked lobby would refuse the join; the gate's open sweep sends it when it unlocks.
                if (GateController.SteamUnlocked) SteamLobbySync.TrySend(e.Player, "late join");
            };
        }
    }
}
