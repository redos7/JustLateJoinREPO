using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using Steamworks.Data;
using UnityEngine;

namespace LateJoin.Client
{
    // G6(C): every extra buffered JoinSteamLobbyRPC copy makes a member re-enter the Steam lobby it is already in,
    // and OnLobbyEntered starts with currentLobby.Leave() without comparing ids, so the member drops out of it.
    // Clearing currentLobby first turns that Leave() into a no-op (id 0). Entering a different lobby is unchanged.
    [ClientFix]
    [HarmonyPatch(typeof(SteamLobbyManager), "OnLobbyEntered")]
    internal static class SteamLobbyStayIn
    {
        [HarmonyPrefix]
        private static void Prefix(SteamLobbyManager __instance, Lobby _lobby)
        {
            try
            {
                if (__instance == null) return;
                var cur = __instance.currentLobby;
                if (cur.Id.IsValid && cur.Id.Value == _lobby.Id.Value)
                {
                    __instance.currentLobby = default;
                    Log.Debug("client: asked to enter the Steam lobby we are already in; staying in it");
                }
            }
            catch (Exception e) { Log.Debug("client: lobby stay-in check failed: " + e.Message); }
        }
    }

    // Audit [1]: remembers which server-list rooms carry the LateJoin host's lobby-listed tag
    // (GateController.RoomListTag), from the same list vanilla builds its page from (acs/MenuPageServerList.cs:119-138).
    // Rebuilt on every update, as vanilla rebuilds its own roomList.
    [ClientFix]
    [HarmonyPatch(typeof(MenuPageServerList), nameof(MenuPageServerList.OnRoomListUpdate))]
    internal static class ServerListLateJoinRooms
    {
        private static readonly HashSet<string> Tagged = new HashSet<string>();

        internal static bool IsLateJoinHost(string roomName) => !string.IsNullOrEmpty(roomName) && Tagged.Contains(roomName);

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(List<RoomInfo> _roomList)
        {
            Tagged.Clear();
            if (_roomList == null) return;
            foreach (var room in _roomList)
            {
                if (room == null || room.RemovedFromList || room.CustomProperties == null) continue;
                if (room.CustomProperties.ContainsKey(Host.Gate.GateController.RoomListTag)) Tagged.Add(room.Name);
            }
        }
    }

    // G11: GameClosed ends the join with a popup. A late-join host closes its room briefly around level changes and
    // while another joiner loads, so retry the same room a few times first. Only GameClosed (a full room does not
    // free up in seconds), and only when the host is known to run LateJoin: its Steam lobby tag on the Steam path, its
    // lobby-listed room tag on the server-list path (audit [1]). Joining a closed vanilla room fails as fast as vanilla.
    // Fixes+ ServerListJoinRetry already retries server-list joins.
    [ClientFix]
    [HarmonyPatch(typeof(NetworkConnect), nameof(NetworkConnect.OnJoinRoomFailed))]
    internal static class JoinRetry
    {
        private const int MaxRetries = 3;
        private const float DelaySeconds = 4f;

        private static string _target;
        private static int _attempts;
        private static bool _bypass;

        internal static void OnJoined()
        {
            if (_attempts > 0) Log.Info($"client: joined after {_attempts} retr{(_attempts == 1 ? "y" : "ies")}");
            _attempts = 0;
            _target = null;
        }

        [HarmonyPrefix]
        private static bool Prefix(NetworkConnect __instance, short returnCode, string _cause)
        {
            try
            {
                if (_bypass || __instance == null) return true;
                if (returnCode != ErrorCode.GameClosed) return true;
                if (PhotonNetwork.InRoom) return true;
                string target = TargetRoom(__instance);
                if (string.IsNullOrEmpty(target)) return true;
                var gm = GameManager.instance;
                bool serverList = gm != null && gm.connectRandom;
                if (serverList && Compat.FixesPlusOn("ServerListJoinRetry")) return true; // Fixes+ owns server-list retries
                if (serverList ? !ServerListLateJoinRooms.IsLateJoinHost(target) : !HostRunsLateJoin()) return true;

                if (target != _target)
                {
                    _target = target;
                    _attempts = 0;
                }
                if (_attempts >= MaxRetries)
                {
                    Log.Info($"client: still \"{_cause}\" after {MaxRetries} retries; giving up");
                    _attempts = 0;
                    _target = null;
                    return true;
                }
                _attempts++;
                Log.Info($"client: join failed (\"{_cause}\"); retrying in {DelaySeconds:0}s ({_attempts}/{MaxRetries})");
                __instance.StartCoroutine(Retry(__instance, target, returnCode, _cause));
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("client: join retry failed, using the game's handling: " + e.Message);
                return true;
            }
        }

        // The LateJoin host tags its Steam lobby (GateController.SteamLobbyTag).
        internal static bool HostRunsLateJoin()
        {
            try
            {
                var slm = SteamLobbyManager.instance;
                return slm != null && slm.currentLobby.Id.IsValid && !string.IsNullOrEmpty(slm.currentLobby.GetData(Host.Gate.GateController.SteamLobbyTag));
            }
            catch { return false; }
        }

        // Same room the failed attempt used: OnConnectedToMaster joins networkJoinServerName on the server-list path
        // and TryJoiningRoom joins RoomName on the Steam path (NetworkConnect.cs:208-213, 313-353).
        private static string TargetRoom(NetworkConnect nc)
        {
            var gm = GameManager.instance;
            if (gm != null && gm.connectRandom)
                return DataDirector.instance != null ? DataDirector.instance.networkJoinServerName : null;
            return nc.RoomName;
        }

        private static IEnumerator Retry(NetworkConnect nc, string target, short returnCode, string cause)
        {
            yield return new WaitForSecondsRealtime(DelaySeconds);
            if (nc == null) yield break; // left the join scene (cancelled)

            bool sent = false;
            try
            {
                var state = PhotonNetwork.NetworkClientState;
                bool ready = PhotonNetwork.IsConnectedAndReady && !PhotonNetwork.InRoom
                             && (state == Photon.Realtime.ClientState.ConnectedToMasterServer || state == Photon.Realtime.ClientState.JoinedLobby);
                if (ready && TargetRoom(nc) == target)
                {
                    var gm = GameManager.instance;
                    if (gm != null && gm.connectRandom)
                    {
                        sent = PhotonNetwork.JoinRoom(target);
                    }
                    else
                    {
                        // Vanilla path: sets the password property, re-checks the lobby version, then JoinRoom.
                        nc.TryJoiningRoom();
                        sent = true;
                    }
                }
            }
            catch (Exception e) { Log.Debug("client: join retry send failed: " + e.Message); }

            if (sent) yield break;
            _attempts = 0;
            _target = null;
            _bypass = true;
            try { nc.OnJoinRoomFailed(returnCode, cause); }
            catch (Exception e) { Log.Warn("client: join failure handling threw: " + e.GetBaseException().Message); }
            finally { _bypass = false; }
        }
    }
}
