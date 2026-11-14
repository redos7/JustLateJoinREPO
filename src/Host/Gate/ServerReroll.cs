using System;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Gate
{
    // Which Photon game server a new room lives on is the master server's choice; a client cannot name one. But the
    // choice is visible before anything is committed: the master answers CreateGame (227) with the game server's address
    // (parameter 230) and the generated room name, and only then does the client disconnect from the master and create
    // the room on that game server (verify-rt/Photon.Realtime/LoadBalancingClient.cs:1602-1640). Until it does, the room
    // is only a reservation on the master, the same as when a client drops between the two servers.
    //
    // Field records (2026-11-13/14): every joiner that lost its connection while joining was in a lobby on one game-server
    // subnet (17 of 67 on 80.240.97.x, 0 of 176 on three others). So when the host creates a public lobby and the master
    // offers a server the host wants to avoid (Cfg.AvoidServers, or a bad record in servers.txt with Cfg.AvoidBadServers),
    // this prefix does not follow the offer: it puts the client back to "connected to the master" (what Photon itself does
    // when a create fails, :1612-1615) and sends the same CreateGame again, up to MaxRerolls times. The game never notices;
    // it is still waiting for OnCreatedRoom.
    //
    // Only for a create with a server-generated room name (the public lobby, acs/NetworkConnect.cs:190-241): a create with
    // a fixed name (a private lobby is named after its Steam lobby) would find its own reservation and get the same server
    // or "already exists". Only PUN's client, never Photon Voice's (its own LoadBalancingClient).
    [LatePatch]
    [HarmonyPatch(typeof(LoadBalancingClient), nameof(LoadBalancingClient.OnOperationResponse))]
    internal static class ServerReroll
    {
        private const byte OpCreateGame = 227;
        private const byte KeyAddress = 230;
        private const int MaxRerolls = 5;
        /// <summary>A reroll older than this belongs to an earlier lobby.</summary>
        private const float SeriesSeconds = 30f;

        private static int _rerolls;
        private static float _lastAt = -100f;

        // No [HarmonyWrapSafe] on an acting prefix (docs/DESIGN.md): its own try/catch falls back to the original.
        [HarmonyPrefix]
        private static bool Prefix(LoadBalancingClient __instance, OperationResponse operationResponse, EnterRoomParams ___enterRoomParamsCache, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (operationResponse == null || operationResponse.OperationCode != OpCreateGame || operationResponse.ReturnCode != 0) return true;
                if (!ReferenceEquals(__instance, PhotonNetwork.NetworkingClient) || __instance.Server != ServerConnection.MasterServer) return true;

                float now = Time.realtimeSinceStartup;
                if (now - _lastAt > SeriesSeconds) _rerolls = 0;

                var p = ___enterRoomParamsCache; // private in Photon.Realtime: injected by Harmony
                string address = operationResponse[KeyAddress] as string;
                if (p == null || !string.IsNullOrEmpty(p.RoomName) || string.IsNullOrEmpty(address)) return true;

                if (!JoinDiagnostics.ServerAvoided(address, out string why))
                {
                    if (_rerolls > 0) Log.Info($"lobby server: got {address} after asking {_rerolls} more time(s)");
                    _rerolls = 0;
                    return true;
                }
                if (_rerolls >= MaxRerolls)
                {
                    Log.Warn($"lobby server: Photon offered {address} again after {_rerolls} tries ({why}); creating the lobby there");
                    _rerolls = 0;
                    return true;
                }

                // As the failed-create branch: back to the master's idle state, then the same request again.
                var before = __instance.State;
                __instance.State = ClientState.ConnectedToMasterServer;
                if (!__instance.OpCreateRoom(p))
                {
                    __instance.State = before;
                    Log.Warn($"lobby server: Photon offered {address} ({why}), but asking again failed; creating the lobby there");
                    return true;
                }
                _rerolls++;
                _lastAt = now;
                Log.Info($"lobby server: Photon offered {address} ({why}); asked for another one ({_rerolls}/{MaxRerolls})");
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("lobby server check failed: " + e.GetBaseException().Message);
                return true;
            }
        }
    }
}
