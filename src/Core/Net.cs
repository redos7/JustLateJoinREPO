using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Core
{
    /// <summary>Safe wrappers for everything the host sends to a joiner.</summary>
    internal static class Net
    {
        /// <summary>This machine is the host of a multiplayer room.</summary>
        internal static bool IsHost => Plugin.LatePassDone && PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient && SemiFunc.IsMultiplayer();

        /// <summary>The player is still an active member of the current room.</summary>
        internal static bool InRoom(Player p)
        {
            var room = PhotonNetwork.CurrentRoom;
            if (p == null || room == null || p.IsInactive) return false;
            return room.Players.TryGetValue(p.ActorNumber, out var cur) && cur == p;
        }

        internal static Player PlayerByActor(int actor)
        {
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return null;
            return room.Players.TryGetValue(actor, out var p) && !p.IsInactive ? p : null;
        }

        /// <summary>
        /// Targeted RPC from the host to one player. Never broadcasts: PUN's RPC(name, (Player)null, ...)
        /// would go to everyone, so a target that has left is refused here.
        /// Returns false (and logs) instead of throwing.
        /// </summary>
        internal static bool Rpc(PhotonView pv, string method, Player target, params object[] args)
        {
            if (!IsHost || pv == null || pv.ViewID == 0 || !InRoom(target) || target.IsLocal) return false;
            try
            {
                pv.RPC(method, target, args ?? Array.Empty<object>());
                Log.Debug($"-> {target.ActorNumber} {pv.name}.{method}({ArgsString(args)})");
                return true;
            }
            catch (Exception e)
            {
                Log.Warn($"send {method} on {pv.name} to {target.ActorNumber} failed: {e.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Targeted RPC on the PhotonView of a component.</summary>
        internal static bool Rpc(Component c, string method, Player target, params object[] args)
        {
            if (c == null) return false;
            var pv = c is PhotonView v ? v : c.GetComponent<PhotonView>();
            return Rpc(pv, method, target, args);
        }

        /// <summary>
        /// Sends an RPC that the receiver only accepts from the view's owner (SemiFunc.OwnerOnlyRPC compares
        /// sender with view owner). The host tells only the joiner that it owns the view, sends, then
        /// tells the joiner the real owner again. All three messages are reliable and in order.
        /// Only use for idempotent RPCs; every lend fires OnOwnershipTransfered on the joiner.
        /// [44] Refuses (returns false, nothing retried) to lend a PlayerAvatar view whose owner's voice link the host
        /// has not run yet (see <see cref="LendSafe"/>). Callers lending an avatar view must wait with
        /// PlayerLinks.AwaitLendable before spending an e.Once key, or the send is lost. Only P6's
        /// LoadingLevelAnimationCompletedRPC (matched by method name) is exempt.
        /// </summary>
        internal static bool RpcAsOwner(PhotonView pv, string method, Player target, params object[] args)
        {
            if (!IsHost || pv == null || pv.ViewID == 0 || !InRoom(target)) return false;
            var owner = pv.Owner;
            int hostActor = PhotonNetwork.LocalPlayer.ActorNumber;
            if (owner == null || owner.ActorNumber == hostActor) return Rpc(pv, method, target, args);
            if (owner.ActorNumber == target.ActorNumber) return false; // the joiner's own view: it sends that itself
            // [44] P6 is exempt: its callers spend their Once key first, and the joiner cannot leave loading without it.
            if (method != LoadingReleaseRpc && !LendSafe(pv))
            {
                Log.Info($"not lending {pv.name} to {target.ActorNumber} for {method}: the host has not seen its owner's voice link yet");
                return false;
            }
            try
            {
                PhotonNetwork.OwnershipUpdate(new[] { pv.ViewID, hostActor }, target.ActorNumber);
                pv.RPC(method, target, args ?? Array.Empty<object>());
                PhotonNetwork.OwnershipUpdate(new[] { pv.ViewID, owner.ActorNumber }, target.ActorNumber);
                Log.Debug($"-> {target.ActorNumber} {pv.name}.{method} (as owner {owner.ActorNumber})");
                return true;
            }
            catch (Exception e)
            {
                Log.Warn($"owner-send {method} on {pv.name} failed: {e.GetBaseException().Message}");
                // Best effort to restore the real owner on the joiner.
                try { PhotonNetwork.OwnershipUpdate(new[] { pv.ViewID, owner.ActorNumber }, target.ActorNumber); } catch { }
                return false;
            }
        }

        private const string LoadingReleaseRpc = "LoadingLevelAnimationCompletedRPC";

        /// <summary>
        /// [44] An avatar view may be lent to a joiner only once the host has run its owner's voice link. That link
        /// (PlayerAvatar.UpdateMyPlayerVoiceChat, sent once, AllBuffered) is OwnerOnlyRPC on the joiner, and the joiner's
        /// VoiceChatFetch drops a pending link while the avatar view's owner differs from the link's sender (voiceChatOwnerActorNumber, acs/PlayerAvatar.cs:626-684, retried every frame from Update): landing inside
        /// a lend, it is lost for the level and the joiner never hears that player. Once the host has run it, the server
        /// has already relayed it to the joiner, so every later lend lands after it. Views without a PlayerAvatar are safe.
        /// </summary>
        internal static bool LendSafe(PhotonView pv)
        {
            if (pv == null) return false;
            var owner = pv.Owner;
            if (owner == null || owner.IsLocal) return true;
            var a = pv.GetComponent<PlayerAvatar>();
            if (a == null) return true;
            if (JoinTracker.IsPending(owner)) return false;
            return a.voiceChatFetched || a.voiceChatPhotonViewID > 0;
        }

        // ---- vanilla-joiner policy exceptions (docs/DESIGN.md, "Vanilla joiners") --------------------------------

        /// <summary>
        /// Deliberate buffered broadcast (policy exception, S1): pv.RPC(method, OthersBuffered, args). The caller guarantees
        /// the handler is idempotent for players already in the room (they get it live too) and that the view exists on a
        /// joiner when the cache replays. PUN stamps key 9 = pv.PersistAcrossSceneReset and AddToRoomCache
        /// (pun/PhotonNetwork.cs:3454-3462), so the per-level wipe (LevelCacheWipe, filter {9:false}) removes it with the level.
        /// Does not run on the host. Returns false (and logs) instead of throwing.
        /// </summary>
        internal static bool RpcBufferedOthers(PhotonView pv, string method, params object[] args)
        {
            if (!IsHost || pv == null || pv.ViewID == 0 || string.IsNullOrEmpty(method)) return false;
            try
            {
                pv.RPC(method, RpcTarget.OthersBuffered, args ?? Array.Empty<object>());
                Log.Debug($"-> others (buffered) {pv.name}.{method}({ArgsString(args)})");
                return true;
            }
            catch (Exception e)
            {
                Log.Warn($"buffered send {method} on {pv.name} failed: {e.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>
        /// Removes every room-cache copy of <paramref name="method"/> on <paramref name="viewId"/> that the host itself sent
        /// (filter {0:viewId, 5|3:method} + sender, pun/PhotonNetwork.cs:3338-3362), whatever their arguments. Only affects
        /// future joiners. Use before re-appending a newer RpcBufferedOthers copy.
        /// </summary>
        internal static bool RemoveHostBuffered(int viewId, string method)
        {
            if (!IsHost || viewId == 0 || string.IsNullOrEmpty(method)) return false;
            try
            {
                bool ok = PhotonNetwork.RemoveBufferedRPCs(viewId, method, new[] { PhotonNetwork.LocalPlayer.ActorNumber });
                Log.Debug($"removed the host's buffered {method} on view {viewId}: {ok}");
                return ok;
            }
            catch (Exception e)
            {
                Log.Warn($"removing buffered {method} on view {viewId} failed: {e.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>
        /// S4: replaces one host <c>pv.RPC(method, RpcTarget.All, args)</c> by a targeted send to every remote player that
        /// <paramref name="withhold"/> does not hold back, then the local half through pv.RPC(method, LocalPlayer, args)
        /// (ExecuteRpc with sender = master, the same as All's local half: pun/PhotonNetwork.cs:3414-3419, 3429-3433).
        /// Receivers get the same reliable channel order as with All. The caller replays the state to withheld players later.
        /// Only views in interest group 0 (a targeted send carries no InterestGroup).
        /// Returns false before anything was sent (not host, bad view, non-zero group, target list failed): the caller must
        /// then run the original send. Once the first message is out it returns true and never falls back (no duplicates);
        /// a failed single send is only logged.
        /// </summary>
        internal static bool TargetedFanout(PhotonView pv, string method, Func<Player, bool> withhold, params object[] args)
        {
            if (!IsHost || pv == null || pv.ViewID == 0 || pv.Group != 0 || string.IsNullOrEmpty(method)) return false;
            List<Player> targets;
            try
            {
                var room = PhotonNetwork.CurrentRoom;
                if (room == null) return false;
                targets = new List<Player>(room.PlayerCount);
                foreach (var p in room.Players.Values)
                {
                    if (p == null || p.IsLocal || p.IsInactive) continue;
                    if (withhold != null && withhold(p)) continue;
                    targets.Add(p);
                }
            }
            catch (Exception e)
            {
                Log.Warn($"fan-out {method} on {(pv != null ? pv.name : "?")}: target list failed, using the original send: {e.GetBaseException().Message}");
                return false;
            }

            args = args ?? Array.Empty<object>();
            int sent = 0;
            foreach (var p in targets)
            {
                try { pv.RPC(method, p, args); sent++; }
                catch (Exception e) { Log.Warn($"fan-out {method} on {pv.name} to {p.ActorNumber} failed: {e.GetBaseException().Message}"); }
            }
            try { pv.RPC(method, PhotonNetwork.LocalPlayer, args); }
            catch (Exception e) { Log.Warn($"fan-out {method} on {pv.name}: local half failed: {e.GetBaseException().Message}"); }
            Log.Debug($"-> fan-out {pv.name}.{method}({ArgsString(args)}) to {sent} of {targets.Count} players + host");
            return true;
        }

        /// <summary>Raw reliable event to one player (codes the PUN RaiseEvent wrapper refuses, e.g. 200+ replays).</summary>
        internal static bool RawEvent(byte code, object content, Player target, EventCaching caching = EventCaching.DoNotCache)
        {
            if (!IsHost || !InRoom(target)) return false;
            try
            {
                var opts = new RaiseEventOptions { TargetActors = new[] { target.ActorNumber }, CachingOption = caching };
                return PhotonNetwork.NetworkingClient.OpRaiseEvent(code, content, opts, SendOptions.SendReliable);
            }
            catch (Exception e)
            {
                Log.Warn($"raw event {code} to {target.ActorNumber} failed: {e.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Kick using the game's own kick event (123). PhotonNetwork.CloseConnection is disabled in REPO.</summary>
        internal static void Kick(Player p, string why)
        {
            if (!IsHost || !InRoom(p) || p.IsLocal) return;
            Log.Warn($"kicking {p.NickName} ({p.ActorNumber}): {why}");
            JoinDiagnostics.NoteKick(p, why);
            try { NetworkManager.instance?.KickPlayer(p); }
            catch (Exception e) { Log.Warn("kick failed: " + e.Message); }
        }

        private static string ArgsString(object[] args)
        {
            if (args == null || args.Length == 0) return "";
            return string.Join(", ", Array.ConvertAll(args, a => a == null ? "null" : a.ToString()));
        }
    }
}
