// SessionConnector.cs
// Starts a Photon Fusion 2 session in Shared Mode and joins a room by name.
//
// REQUIRES Photon Fusion 2 to be imported into the project before this compiles.
// Download the Fusion 2 SDK (.unitypackage) from https://dashboard.photonengine.com
// and import it via Assets > Import Package > Custom Package.
//
// Put this component on a GameObject in 1_Game.unity (e.g. a "Network" object).
// It will auto-create a NetworkRunner and connect on Start (or call Connect() yourself).

using System.Collections.Generic;
using UnityEngine;
using Fusion;
using Fusion.Sockets;
using System;

namespace VRMP.Net
{
    [RequireComponent(typeof(NetworkRunner))]
    public class SessionConnector : MonoBehaviour, INetworkRunnerCallbacks
    {
        [Header("Session")]
        [Tooltip("Players that join the same room name end up in the same session.")]
        [SerializeField] private string _roomName = "VRMP-Room";

        [Tooltip("Connect automatically when the scene starts.")]
        [SerializeField] private bool _connectOnStart = true;

        [Header("Avatar")]
        [Tooltip("The networked avatar prefab to spawn for the local player (head + hands).")]
        [SerializeField] private NetworkPrefabRef _avatarPrefab;

        private NetworkRunner _runner;

        // Tracks each player's spawned avatar so we can despawn on leave.
        private readonly Dictionary<PlayerRef, NetworkObject> _avatars = new();

        private void Awake()
        {
            _runner = GetComponent<NetworkRunner>();
            _runner.ProvideInput = false; // room-scale: no virtual locomotion input
        }

        private async void Start()
        {
            if (_connectOnStart)
                await Connect();
        }

        public async System.Threading.Tasks.Task Connect()
        {
            _runner.AddCallbacks(this);

            var result = await _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Shared,           // Shared Mode: each client owns its own avatar
                SessionName = _roomName,
                SceneManager = null,                   // single scene already loaded; no Fusion scene mgmt
            });

            if (result.Ok)
                Debug.Log($"[VRMP] Joined session '{_roomName}' as {_runner.LocalPlayer}.");
            else
                Debug.LogError($"[VRMP] Failed to join session: {result.ShutdownReason}");
        }

        // In Shared Mode each client spawns its OWN avatar when it joins.
        public void OnPlayerJoined(NetworkRunner runner, PlayerRef player)
        {
            if (player != runner.LocalPlayer)
                return; // only the local client spawns its own avatar

            if (_avatarPrefab == default)
            {
                Debug.LogWarning("[VRMP] No avatar prefab assigned on SessionConnector.");
                return;
            }

            var spawnPose = transform; // spawn at this object's pose; rig overrides head/hands at runtime
            var avatar = runner.Spawn(
                _avatarPrefab,
                spawnPose.position,
                spawnPose.rotation,
                player); // input authority = this player

            _avatars[player] = avatar;
        }

        public void OnPlayerLeft(NetworkRunner runner, PlayerRef player)
        {
            if (_avatars.TryGetValue(player, out var avatar) && avatar != null)
            {
                if (avatar.HasStateAuthority)
                    runner.Despawn(avatar);
                _avatars.Remove(player);
            }
        }

        // --- Unused INetworkRunnerCallbacks members (required by interface) ---
        public void OnInput(NetworkRunner runner, NetworkInput input) { }
        public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
        public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason) { }
        public void OnConnectedToServer(NetworkRunner runner) { }
        public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) { }
        public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
        public void OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason) { }
        public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
        public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
        public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
        public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
        public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ArraySegment<byte> data) { }
        public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
        public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
        public void OnSceneLoadDone(NetworkRunner runner) { }
        public void OnSceneLoadStart(NetworkRunner runner) { }
    }
}
