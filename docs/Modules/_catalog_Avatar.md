---
tags: [module, generated]
module: Avatar
files: 4
lines: 987
---

# Каталог `Avatar`

> [!info] Автогенеровано
> 4 файлів, 987 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Avatar/AvatarBoneFollow.cs` | 322 | AvatarBoneFollow, Space, Binding | Drives avatar bones directly from tracked transforms. No IK. WHY DIRECT INSTEAD OF IK Three-point IK has to invent everything it is not told: where the elbow goes, where the |
| `Avatar/Editor/AvatarBoneFollowEditor.cs` | 40 | AvatarBoneFollowEditor | Adds an "Auto-bind now" button to AvatarBoneFollow. Auto-bind runs on Start, which is fine at runtime but leaves the inspector showing an empty list until you press Play — so there is no way to confir… |
| `Avatar/Editor/HandPosePreview.cs` | 197 | HandPosePreview | Editor window for dialling in HandPoseAnimator's curl axes without a headset. WHY THIS EXISTS The thumb axis cannot be derived from the model file — it depends on how the rig's |
| `Avatar/HandPoseAnimator.cs` | 428 | HandPoseAnimator, Finger | Curls the fingers of one hand from that controller's trigger and grip values. WHY NOT AN ANIMATOR CONTROLLER The pose here is a pure function of two analog axes — there is no state to sit in and |
