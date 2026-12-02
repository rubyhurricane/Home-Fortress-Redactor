---
tags: [module, generated]
module: Game
files: 15
lines: 3341
---

# Каталог `Game`

> [!info] Автогенеровано
> 15 файлів, 3341 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Game/AgentAttack.cs` | 92 | AgentAttack | "Close enough — hit it." Separate from NavAgent on purpose. Movement and combat change for different reasons and get tuned at different times: range and damage are balance numbers the designer wants t… |
| `Game/Air/AirAgent.cs` | 409 | AirAgent | A flying mob: follows the flying grid's field to the nearest nexus and attacks it. The air twin of NavAgent — transform-driven, no Rigidbody, gated on GameRuntime. WHERE IT FLIES, HORIZONTALLY: down t… |
| `Game/Air/AirFlowField.cs` | 205 | AirFlowField, AirFields | Distance-to-nexus for every node of the FLYING grid, built once and read by every drone. The air twin of NavFlowField — read its header for why a shared field beats per-agent A*. |
| `Game/Air/AirMeleeAttack.cs` | 51 | AirMeleeAttack | A drone ramming the nexus. AgentAttack with REACH MEASURED IN 3D — the ground version is deliberately flat (a walker beside a tall nexus is in reach), which would let a drone |
| `Game/Air/AirSpawner.cs` | 189 | AirSpawner | The "air portal": produces FLYING mobs on a timer and owns their lifetime. Goes on [ B ] GAME - Air Portal.prefab. A deliberate copy of Spawner's lifecycle — read its header |
| `Game/Air/DroneVisual.cs` | 72 | DroneVisual | Makes the quadcopter look alive: spins every child named "Rotor*" and tilts the model into its direction of travel, the way a real quadcopter leans to fly. Only the MODEL tilts, never the root: the ro… |
| `Game/Air/Editor/AirDroneSetup.cs` | 304 | AirDroneSetup | Tools ▸ VRMP ▸ Setup Air Drones — builds everything the flying mobs need that cannot be written as text: prefabs and assets are GUID-linked YAML and are never hand-edited here. |
| `Game/GameRegistry.cs` | 122 | GameRegistry | Who is on the board right now: the nexuses and the spawners. ⚠ REGISTRATION, NOT SEARCHING, AND NOT CACHED POSITIONS. A nexus and a spawner are ordinary placed BLOCKS. They carry Draggable and Selecta… |
| `Game/GameRuntimeGate.cs` | 62 | GameRuntime | One answer to "is the game running right now, or is the player editing?" Spawners and agents both need this, and they must agree: a spawner that keeps its timer running while agents despawn would empt… |
| `Game/HealthBar.cs` | 341 | HealthBar | A floating health bar over anything that implements IHealthSource. Put it on the same object as the source (the nexus block, later a mob or a turret) — or anywhere under it — and it finds the source i… |
| `Game/IHealthSource.cs` | 17 | IHealthSource | Anything that has health a HealthBar can show. Read-only on purpose: a bar only LOOKS. Who deals damage and who restores it is the owner's business (Nexus.Damage / ResetHealth), and a display that cou… |
| `Game/NavAgent.cs` | 705 | NavAgent | Walks the custom navmesh to the nearest nexus and attacks it. Goes on [ B ] GAME - Bots.prefab. ⚠ IT DOES NOT RUN ITS OWN SEARCH. It reads a flow field shared by every mob heading to |
| `Game/Nexus.cs` | 229 | Nexus | The thing agents walk to and hit. Goes on [ B ] GAME - Nexus.prefab. It is an ordinary placed block: it can be dragged, deleted and saved like any other, and this component adds only "it is a target w… |
| `Game/NexusField.cs` | 260 | NexusField | The shared flow field towards a nexus, plus the attack slots around it. ONE FIELD PER NEXUS, SHARED BY EVERY MOB HEADING THERE. That is the whole performance story: per-agent A* costs 3-5 ms EACH on a… |
| `Game/Spawner.cs` | 283 | Spawner | Produces mobs on a timer and owns their lifetime. Goes on [ B ] GAME - Portal.prefab. It is an ordinary placed block, so there may be several, they can be dragged mid-wave, |
