---
tags: [module]
module: Net, Avatar
---

# Net + Avatar

Каталоги: [[Modules/_catalog_Net]] · [[Modules/_catalog_Avatar]]. Первинне: `Scripts/Net/README_Multiplayer.md`.

## Net
Photon Fusion 2, **Shared Mode**, лише аватари: `SessionConnector` (старт `NetworkRunner`, спавн аватара), `NetworkedAvatar` (голова + 2 руки через `[Networked]`), `XRRigReference` (**не залежить від Fusion**; статичний `Instance` з головою/руками — його читає вся гра).
Пересування — лише room-scale.

## Avatar
`HandPoseAnimator` (427 р.), `AvatarBoneFollow`, редактор-превʼю. Кістки Bamiko: усі осі вздовж локального Y (пам'ять «Bamiko rig orientation»). IK-значення налаштовують на пристрої (`AvatarTuner`).

## Проблеми
- **Кімната не синхронізується** — головне обмеження мультиплеєра.
- `XRRigReference` лежить у `Net`, хоча це платформний шар — F2.
- `HandPoseAnimator` двічі викликає `FindObjectsByType` (в т.ч. `Transform` з `Include inactive`) — перевірити, чи не в гарячому шляху.
- Залежність від Fusion лише в 3 файлах — гарна межа; можна відрізати `.asmdef`.
