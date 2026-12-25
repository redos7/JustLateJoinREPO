using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using Photon.Voice.PUN;
using UnityEngine;

namespace LateJoin.Host.Gate
{
    // Voice chat runs on its own Photon client (PunVoiceClient, a second LoadBalancingClient with the Voice app id) in its
    // own room, "<PUN room name>_voice_", which every client joins with JoinOrCreate on its own
    // (pv/unity/Photon.Voice/VoiceFollowClient.cs JoinVoiceRoom; pv/pun/.../PunVoiceClient.cs GetVoiceRoomName). The voice
    // master picks the voice room's game server when the first client asks, and that is the host: it joins the voice room
    // right after it created the PUN room. So the voice room can land on a game server that some players cannot reach,
    // the same as the PUN room (ServerReroll): those players play without hearing anyone, and nobody hears them. Vanilla
    // retries every 5 s, then 30 s, but always to the same server.
    //
    // Host only, nothing for the joiner to install:
    //  - VoiceServerWatch: records which voice server the room's voice chat is on, and for every player who enters the
    //    room whether their voice client shows up in the voice room within VoiceCheckSeconds. Kept per server subnet in
    //    BepInEx/JustLateJoin/voice-servers.txt, as servers.txt is for the PUN room.
    //  - VoiceServerReroll: when the host's voice client is the first in a new voice room and the voice master offers a
    //    server the host wants to avoid (Cfg.AvoidServers, a bad record in servers.txt, or one in voice-servers.txt), it
    //    does not follow the offer. It keeps the client on the master (what Photon does after a failed join) and lets
    //    vanilla's own retry ask again RetryDelaySeconds later, up to MaxRerolls times. The name is fixed, so an
    //    immediate retry would find the master's reservation for it; the delay lets that reservation run out.

    /// <summary>Which voice server the room's voice chat is on, and which players never reached it.</summary>
    internal static class VoiceServerWatch
    {
        /// <summary>A voice client joins within a few seconds of its PUN join, also while its level is still loading.</summary>
        private const float VoiceCheckSeconds = 45f;
        private const string PunActorKey = "punActorNumber"; // PunVoiceClient's own player property in the voice room

        private sealed class Pending { internal string Name; internal float EnteredAt; }

        private static readonly Dictionary<int, Pending> Waiting = new Dictionary<int, Pending>();
        private static string _voiceRoom;
        private static string _voiceAddress;
        private static int _roomMisses;

        internal static LoadBalancingClient VoiceClient()
        {
            var v = PunVoiceClient.ExistingInstance;
            return v != null ? v.Client : null;
        }

        internal static string ExpectedRoom()
            => PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null && !string.IsNullOrEmpty(PhotonNetwork.CurrentRoom.Name)
                ? PhotonNetwork.CurrentRoom.Name + PunVoiceClient.VoiceRoomNameSuffix
                : null;

        /// <summary>Our voice client while it is in the current room's voice room, else null.</summary>
        private static LoadBalancingClient JoinedClient()
        {
            var c = VoiceClient();
            string expected = ExpectedRoom();
            return c != null && expected != null && c.InRoom && c.CurrentRoom != null && c.CurrentRoom.Name == expected ? c : null;
        }

        /// <summary>Is this player's voice client in the voice room? Works on every machine, not only the host. Null while
        /// ours is not in it: then we cannot tell.</summary>
        internal static bool? InVoice(int punActor)
        {
            var c = JoinedClient();
            return c != null ? InVoiceRoom(c, punActor) : (bool?)null;
        }

        /// <summary>The host does not want the voice room on this server.</summary>
        internal static bool Avoided(string address, out string why)
        {
            if (JoinDiagnostics.ServerAvoided(address, out why)) return true;
            if (Cfg.AvoidBadServers != null && Cfg.AvoidBadServers.Value && Cfg.JoinRecordFile != null && Cfg.JoinRecordFile.Value
                && VoiceHistory.Bad(address, out int misses, out int enters))
            {
                why = $"{misses} of {enters} players never got into the voice chat on {JoinDiagnostics.ServerHistory.Key(address)}.x before";
                return true;
            }
            return false;
        }

        internal static void OnRoomChanged()
        {
            Waiting.Clear();
            if (_roomMisses > 0) Log.Info($"voice record room summary: {_roomMisses} player(s) never got into the voice chat on {_voiceAddress}");
            VoiceHistory.Flush();
            _voiceRoom = _voiceAddress = null;
            _roomMisses = 0;
        }

        internal static void OnPlayerEntered(Player p)
        {
            if (p == null || p.IsLocal || !Net.IsHost) return;
            Waiting[p.ActorNumber] = new Pending { Name = p.NickName, EnteredAt = Time.realtimeSinceStartup };
        }

        internal static void OnPlayerLeft(Player p)
        {
            if (p != null) Waiting.Remove(p.ActorNumber); // left before the check: no verdict
        }

        /// <summary>Per frame from JoinTracker.Update, host only.</summary>
        internal static void Tick()
        {
            try
            {
                var c = JoinedClient();
                if (c == null) return; // judged only while the host itself is in voice

                if (_voiceRoom != c.CurrentRoom.Name)
                {
                    _voiceRoom = c.CurrentRoom.Name;
                    _voiceAddress = c.GameServerAddress;
                    JoinDiagnostics.Note($"voice server: {_voiceAddress} ({c.CurrentRoom.PlayerCount} in the voice room)");
                    VoiceHistory.EnterRoom(_voiceAddress);
                }
                if (Waiting.Count == 0) return;

                float now = Time.realtimeSinceStartup;
                List<int> done = null;
                foreach (var kv in Waiting)
                {
                    bool inVoice = InVoiceRoom(c, kv.Key);
                    float age = now - kv.Value.EnteredAt;
                    if (!inVoice && age < VoiceCheckSeconds) continue;
                    (done ??= new List<int>()).Add(kv.Key);
                    if (!Net.InRoom(PhotonNetwork.CurrentRoom.GetPlayer(kv.Key))) continue;
                    VoiceHistory.Record(_voiceAddress, missed: !inVoice);
                    if (inVoice)
                    {
                        Log.Debug($"voice: {kv.Value.Name} ({kv.Key}) is in the voice chat after {age:0.0}s");
                        continue;
                    }
                    _roomMisses++;
                    Log.Warn($"voice: {kv.Value.Name} ({kv.Key}) is not in the voice chat {age:0}s after joining (voice server {_voiceAddress}); "
                             + "their link to that voice server probably fails. A new lobby gets another voice server.");
                }
                if (done != null) foreach (int a in done) Waiting.Remove(a);
            }
            catch (Exception e) { Log.Debug("voice watch tick failed: " + e.GetBaseException().Message); }
        }

        private static bool InVoiceRoom(LoadBalancingClient c, int punActor)
        {
            foreach (var p in c.CurrentRoom.Players.Values)
            {
                if (p == null || p.IsInactive || p.CustomProperties == null) continue;
                if (p.CustomProperties.TryGetValue(PunActorKey, out var v) && v is int n && n == punActor) return true;
            }
            return false;
        }

        /// <summary>Per voice-server subnet: players who entered the host's rooms, and how many never reached the voice room.</summary>
        private static class VoiceHistory
        {
            private const int MinMisses = 3;
            private const float MinRate = 0.1f;
            private const int KeepDays = 30;
            private const int SaveEvery = 10;

            private sealed class Stat { internal int Enters, Misses; internal string Last; }

            private static Dictionary<string, Stat> _stats;
            private static int _unsaved;

            private static bool On => Cfg.JoinRecordFile != null && Cfg.JoinRecordFile.Value;
            private static string FilePath => Path.Combine(BepInEx.Paths.BepInExRootPath, "JustLateJoin", "voice-servers.txt");

            internal static bool Bad(string address, out int misses, out int enters)
            {
                misses = enters = 0;
                string key = JoinDiagnostics.ServerHistory.Key(address);
                if (key == null || !On) return false;
                Load();
                if (!_stats.TryGetValue(key, out var s)) return false;
                misses = s.Misses;
                enters = s.Enters;
                return s.Misses >= MinMisses && s.Misses >= MinRate * s.Enters;
            }

            internal static void EnterRoom(string address)
            {
                if (Bad(address, out int misses, out int enters))
                    Log.Warn($"this lobby's voice chat is on Photon server {JoinDiagnostics.ServerHistory.Key(address)}.x, where {misses} of {enters} players "
                             + "never got into the voice chat in your earlier lobbies. Recreating the lobby usually gets another one.");
            }

            internal static void Record(string address, bool missed)
            {
                string key = JoinDiagnostics.ServerHistory.Key(address);
                if (key == null || !On) return;
                Load();
                if (!_stats.TryGetValue(key, out var s)) _stats[key] = s = new Stat();
                s.Enters++;
                s.Last = DateTime.UtcNow.ToString("yyyyMMdd");
                if (missed) s.Misses++;
                if (missed || ++_unsaved >= SaveEvery) { _unsaved = 1; Flush(); }
            }

            private static void Load()
            {
                if (_stats != null) return;
                _stats = new Dictionary<string, Stat>();
                try
                {
                    if (!File.Exists(FilePath)) return;
                    string cutoff = DateTime.UtcNow.AddDays(-KeepDays).ToString("yyyyMMdd");
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        var f = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (f.Length < 4 || f[0].StartsWith("#")) continue;
                        if (!int.TryParse(f[1], out int enters) || !int.TryParse(f[2], out int misses)) continue;
                        if (string.CompareOrdinal(f[3], cutoff) < 0) continue; // routes change: old records expire
                        _stats[f[0]] = new Stat { Enters = enters, Misses = misses, Last = f[3] };
                    }
                }
                catch (Exception e) { Log.Debug("voice server history load failed: " + e.GetBaseException().Message); }
            }

            internal static void Flush()
            {
                if (_stats == null || _unsaved == 0) return;
                _unsaved = 0;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var lines = new List<string> { "# JustLateJoin: per Photon voice-server subnet: players who entered your lobbies, and how many never got into the voice chat. server enters misses lastSeenUtc" };
                    lines.AddRange(_stats.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value.Enters} {kv.Value.Misses} {kv.Value.Last}"));
                    File.WriteAllLines(FilePath, lines);
                }
                catch (Exception e) { Log.Debug("voice server history save failed: " + e.GetBaseException().Message); }
            }
        }
    }

    [LatePatch]
    [HarmonyPatch(typeof(LoadBalancingClient), nameof(LoadBalancingClient.OnOperationResponse))]
    internal static class VoiceServerReroll
    {
        private const byte OpJoinGame = 226, OpCreateGame = 227;
        private const byte KeyAddress = 230;
        private const int MaxRerolls = 3;
        /// <summary>Wait before asking again, so the master's reservation for the (fixed) voice room name has run out.</summary>
        private const float RetryDelaySeconds = 8f;
        /// <summary>A reroll older than this belongs to an earlier lobby.</summary>
        private const float SeriesSeconds = 60f;

        private static readonly FieldInfo StateField = AccessTools.Field(typeof(LoadBalancingClient), "state");
        private static readonly FieldInfo MembershipField = AccessTools.Field(typeof(Photon.Voice.VoiceFollowClient), "voiceMembershipState");
        private static readonly FieldInfo TimerField = AccessTools.Field(typeof(Photon.Voice.VoiceFollowClient), "voiceReconnectTimer");

        private static int _rerolls;
        private static float _lastAt = -100f;
        private static string _room;

        // No [HarmonyWrapSafe] on an acting prefix (docs/DESIGN.md): its own try/catch falls back to the original.
        [HarmonyPrefix]
        private static bool Prefix(LoadBalancingClient __instance, OperationResponse operationResponse, EnterRoomParams ___enterRoomParamsCache, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (operationResponse == null || operationResponse.ReturnCode != 0) return true;
                if (operationResponse.OperationCode != OpJoinGame && operationResponse.OperationCode != OpCreateGame) return true;
                var voice = PunVoiceClient.ExistingInstance;
                if (voice == null || !ReferenceEquals(__instance, voice.Client) || __instance.Server != ServerConnection.MasterServer) return true;

                string address = operationResponse[KeyAddress] as string;
                string expected = VoiceServerWatch.ExpectedRoom();
                var p = ___enterRoomParamsCache; // private in Photon.Realtime: injected by Harmony
                if (p == null || expected == null || p.RoomName != expected || string.IsNullOrEmpty(address)) return true;

                // Only the first one in: with anyone else in the room their voice client may already be in the voice room,
                // whose server is then fixed.
                var room = PhotonNetwork.CurrentRoom;
                if (!PhotonNetwork.IsMasterClient || room == null || room.PlayerCount > 1)
                {
                    _rerolls = 0;
                    return true;
                }

                float now = Time.realtimeSinceStartup;
                if (_room != expected || now - _lastAt > SeriesSeconds) _rerolls = 0;
                _room = expected;

                if (!VoiceServerWatch.Avoided(address, out string why))
                {
                    if (_rerolls > 0) Log.Info($"voice server: got {address} after asking {_rerolls} more time(s)");
                    _rerolls = 0;
                    return true;
                }
                if (_rerolls >= MaxRerolls)
                {
                    Log.Warn($"voice server: Photon offered {address} again after {_rerolls} tries ({why}); joining the voice chat there");
                    _rerolls = 0;
                    return true;
                }
                if (StateField == null || MembershipField == null || TimerField == null)
                {
                    Log.Warn($"voice server: Photon offered {address} ({why}), but this Photon Voice build has no retry fields; joining there");
                    return true;
                }

                // Back to the master's idle state without the StateChanged event (that would rejoin at once), then let
                // VoiceFollowClient's own retry (VoiceFollowingTick → FollowLeader → JoinVoiceRoom) ask again later.
                StateField.SetValue(__instance, ClientState.ConnectedToMasterServer);
                MembershipField.SetValue(voice, Enum.ToObject(MembershipField.FieldType, 1)); // RetryWaiting
                TimerField.SetValue(voice, RetryDelaySeconds);
                _rerolls++;
                _lastAt = now;
                Log.Info($"voice server: Photon offered {address} ({why}); asking again in {RetryDelaySeconds:0}s ({_rerolls}/{MaxRerolls})");
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("voice server check failed: " + e.GetBaseException().Message);
                return true;
            }
        }
    }
}
