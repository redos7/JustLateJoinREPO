using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Core
{
    /// <summary>
    /// Host -> modded joiner data that no vanilla RPC carries (e.g. which rooms are explored).
    /// One raw Photon event below 200 with a magic tag. Vanilla clients have no handler for the code and ignore it;
    /// a modded client only accepts it from the master.
    /// </summary>
    internal static class ModChannel
    {
        internal const byte EventCode = 197;
        private const string Magic = "JLJ1";

        internal enum Kind : byte
        {
            ExploredRooms = 1,
            /// <summary>W3 (C) / [15][26]: the host's ValuablePropSwitch states (Host/Steps/Map/PropSwitchStep, Client/PropSwitchSync).</summary>
            PropSwitches = 2,
            /// <summary>[43]: dead players whose voice must use the dead mixer (Host/Steps/Players/PlayerStateStep, Client/VoiceJoinerFixes).</summary>
            DeadVoices = 3,
            /// <summary>Gimmick states with no vanilla RPC (Host/Steps/Objects/GimmickSync, Client/GimmickJoinerFixes).</summary>
            Gimmicks = 4,
            /// <summary>[7]: vehicles in their final wrecked stage (Host/Steps/Objects/ValuableItemSyncPatches, Client/ValuableJoinerFixes).</summary>
            WreckedVehicles = 5,
        }

        private static readonly Dictionary<Kind, Action<object>> Handlers = new Dictionary<Kind, Action<object>>();
        private static bool _subscribed;

        internal static void Register(Kind kind, Action<object> handler)
        {
            Handlers[kind] = handler;
            if (Plugin.LatePassDone) Subscribe(); // registered after the late pass (e.g. from a NetworkConnect.Start postfix)
        }

        /// <summary>Called from the late pass, once Photon is safe to touch.</summary>
        internal static void Subscribe()
        {
            if (_subscribed) return; // the host listens too (modded-joiner hello)
            PhotonNetwork.NetworkingClient.EventReceived += OnEvent;
            _subscribed = true;
        }

        internal static bool Send(Kind kind, object payload, Player target) =>
            Net.RawEvent(EventCode, new object[] { Magic, (byte)kind, payload }, target);

        /// <summary>Host: actors of this room that sent the hello. Outlives the JoinEntry (removed at Joined); cleared with the room.</summary>
        internal static readonly HashSet<int> ModdedActors = new HashSet<int>();

        /// <summary>Client -> master kind: "I run the mod" (Client/ModdedHello). Not in <see cref="Kind"/>: it never goes host -> client.</summary>
        internal const byte ClientModdedKind = 64;

        private static void OnEvent(EventData ev)
        {
            if (ev == null || ev.Code != EventCode) return;
            try
            {
                if (PhotonNetwork.IsMasterClient)
                {
                    if (ev.CustomData is object[] hello && hello.Length == 3 && hello[0] is string t && t == Magic && hello[1] is byte hk && hk == ClientModdedKind)
                    {
                        ModdedActors.Add(ev.Sender);
                        var e = JoinTracker.Get(ev.Sender);
                        if (e != null && !e.Modded)
                        {
                            e.Modded = true;
                            Log.Info($"{e.Name} runs JustLateJoin (client fixes on their side)");
                        }
                    }
                    return;
                }
                var master = PhotonNetwork.MasterClient;
                if (master == null || ev.Sender != master.ActorNumber || PhotonNetwork.IsMasterClient) return;
                if (!(ev.CustomData is object[] data) || data.Length != 3 || !(data[0] is string tag) || tag != Magic || !(data[1] is byte k)) return;
                if (Handlers.TryGetValue((Kind)k, out var handler)) handler(data[2]);
            }
            catch (Exception e)
            {
                Log.Warn("mod channel message failed: " + e.GetBaseException().Message);
            }
        }
    }
}
