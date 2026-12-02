# Multiplayer Avatar Setup (Photon Fusion 2, Shared Mode)

These scripts give each player a networked MR avatar (head + 2 hands) that other
players in the same room can see. Room-scale movement (walking in your real room)
is already handled by the XR rig — no virtual locomotion is networked.

## Files

| Script | Goes on | Depends on Fusion? |
|--------|---------|--------------------|
| `XRRigReference.cs`   | XR Origin (in scene)        | No — compiles now |
| `SessionConnector.cs` | A "Network" object (scene)  | Yes |
| `NetworkedAvatar.cs`  | The avatar prefab           | Yes |

`SessionConnector` and `NetworkedAvatar` will **not compile until Fusion 2 is imported.**
This is expected. `XRRigReference` works immediately.

## Step 1 — Get Photon Fusion 2 (only you can do this)

1. Register at https://dashboard.photonengine.com (free).
2. Create a new app → type **Fusion** → copy its **App ID**.
3. Download the **Fusion 2 SDK** (`.unitypackage`).
4. In Unity: `Assets ▸ Import Package ▸ Custom Package` → import all.
5. Open `Fusion ▸ Realtime Settings` (or `PhotonAppSettings`) → paste the **App ID**.

After import, the two Fusion-dependent scripts above will compile.

## Step 2 — Wire up the scene (`1_Game.unity`)

1. **XR Origin**: add `XRRigReference`. Drag in:
   - Head = Main Camera transform
   - LeftHand = Left Controller transform
   - RightHand = Right Controller transform
2. Create an empty GameObject named **Network**.
   - Add `NetworkRunner` (Fusion) — it's auto-required by `SessionConnector`.
   - Add `SessionConnector`. Set a Room Name. Leave "Connect On Start" on for now.

## Step 3 — Build the avatar prefab

1. Create an empty GameObject **PlayerAvatar**.
2. Add child meshes you want others to see:
   - **Head** (a simple cube/sphere or a headset model)
   - **LeftHand**, **RightHand** (cubes or hand models)
3. On **PlayerAvatar** root add:
   - `NetworkObject` (Fusion)
   - `NetworkedAvatar` → assign Head / LeftHand / RightHand visuals.
4. Drag **PlayerAvatar** into `Project` to make it a prefab. Delete it from the scene.
5. Register the prefab with Fusion (Fusion auto-detects `NetworkObject` prefabs; if it
   asks, add it to the Network Project Config prefab table).
6. On **SessionConnector** → assign the **Avatar Prefab** field to this prefab.

## Step 4 — Test

- **Two headsets**: build & deploy to both, same Room Name → you should see each other's
  head + hands moving.
- **One headset + Editor**: enter Play in the Editor (Quest Link or Meta XR Simulator)
  while the headset build runs. Two avatars, same room.

## Notes / gotchas

- **Shared Mode**: each client spawns and owns its own avatar (`OnPlayerJoined` only
  acts for the local player). No dedicated server needed.
- The owner's own head mesh stays on the Default layer; if you don't want to see your
  own head from the inside, either cull it on the camera's culling mask or disable the
  head renderer when `HasInputAuthority`.
- Hand *animation* (finger poses / grip) is not networked yet — only position/rotation.
  Add networked float properties for trigger/grip later if needed.
- This is **passthrough-safe**: avatars are normal 3D objects composited over the
  passthrough layer, same as any other content.
