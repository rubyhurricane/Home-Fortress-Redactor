---
tags: [module, generated]
module: Net
files: 3
lines: 253
---

# Каталог `Net`

> [!info] Автогенеровано
> 3 файлів, 253 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Net/NetworkedAvatar.cs` | 89 | NetworkedAvatar | A minimal networked MR avatar: head + two hands. The local player (input authority) reads poses from its XR rig (set via XRRigReference) and writes them into [Networked] properties. Remote clients rea… |
| `Net/SessionConnector.cs` | 119 | SessionConnector | Starts a Photon Fusion 2 session in Shared Mode and joins a room by name. REQUIRES Photon Fusion 2 to be imported into the project before this compiles. Download the Fusion 2 SDK (.unitypackage) from … |
| `Net/XRRigReference.cs` | 45 | XRRigReference | A scene-level pointer to the local player's XR rig transforms (head + hands). The networked avatar reads from this to know where the local player is looking/reaching. Does NOT depend on Photon Fusion … |
