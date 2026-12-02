# Як підготувати проєкт після клонування

У репозиторії **немає** двох сторонніх SDK: їхні ліцензії не дозволяють їх поширювати.
Кожен ставить їх собі сам. Без них проєкт відкриється з помилками компіляції, і це очікувано.

| Що | Версія | Куди | Навіщо |
|---|---|---|---|
| PICO OpenXR Plugin | 1.4.1 (тег `release_1.4.0`) | `VRMP/VRMP/Packages/com.unity.xr.openxr.picoxr/` | Підтримка PICO 4 у тому самому APK |
| Photon Fusion 2 | 2.0.12 Stable | `VRMP/VRMP/Assets/Photon/` | Мультиплеєр (аватари) |

Обидві теки внесено в `.gitignore`, тому випадково їх не закомітиш.

Решта пакетів (OpenXR, AR Foundation, Meta OpenXR, XRI, URP) підтягуються з реєстру Unity
самі, за `Packages/manifest.json`.

---

## 0. Unity

Потрібен **Unity 6000.0.67f1** з модулем **Android Build Support** (OpenJDK, Android SDK & NDK).
Інша версія запропонує апгрейд проєкту, тож краще не погоджуватись.

Встанови також **Blender**: частина моделей у сцені лежить як `.blend` (`Assets/GAME/Models/*.blend`),
і Unity імпортує їх лише через встановлений Blender. Без нього ці об'єкти будуть порожні.

Якщо збірка падає з `JDK not found` (модулі встановлено в інший редактор), скористайся меню
`VRMP ▸ Android Toolchain ▸ Fix build (auto-detect JDK, SDK, NDK)`. Воно знаходить робочі
JDK 17, SDK і NDK r27 серед установлених редакторів і прописує їх у налаштування цієї машини.

## 1. PICO OpenXR Plugin (вбудований пакет + патч)

1. Завантаж SDK з <https://github.com/Pico-Developer/PICO-Unity-OpenXR-SDK>, тег **`release_1.4.0`**.
2. Скопіюй теку з `package.json` у `VRMP/VRMP/Packages/com.unity.xr.openxr.picoxr/`.
   Пакет має бути саме **вбудований** (лежати в `Packages/`), а не підключений через git-URL:
   копія в `Library/PackageCache/` перезаписується при кожному resolve, і патч зникне.
3. Застосуй патч до `Runtime/PICOFeature.cs`. Він описаний у [`PICO_PATCHES.md`](PICO_PATCHES.md).
   Коротко, у правилі валідації «Only the PICO Touch Interaction Profile…»:
   - `error = true` → `error = false`;
   - у `checkPredicate` повертати `true`, якщо увімкнено **будь-який** PICO-сумісний профіль;
     прибрати умову `&& !otherInteractionFeatureEnabled`;
   - у `fixIt` лише вмикати `PICO4ControllerProfile`, **не вимикаючи** решту профілів.

   Без патча збірка падає з `BuildFailedException("OpenXR Build Failed.")`, а кнопка Fix
   вимикає профілі Meta й мовчки ламає Quest.

### Якщо не хочеш патчити пакет

Є обхідний шлях: меню `VRMP ▸ Cross-vendor XR ▸ Allow Quest + PICO in one build`.
Воно вмикає `XRProjectValidation.BuildValidationIgnoreBuildErrors` в EditorPrefs. Це
налаштування окремої машини, не проєкту, тож кожен, хто збирає, вмикає його один раз.
Повернути назад можна через `Restore strict validation`.
**Ніколи не натискай Fix** на правилі PICO у вікні XR Project Validation.

## 2. Photon Fusion 2

1. Зареєструйся на <https://dashboard.photonengine.com> і створи застосунок типу **Fusion**.
   Скопіюй **App ID**.
2. Завантаж **Fusion 2 SDK** (`.unitypackage`, 2.0.12 або новіший 2.0.x) та імпортуй:
   `Assets ▸ Import Package ▸ Custom Package` → усе.
3. `Fusion ▸ Realtime Settings` → встав свій App ID.

Від Fusion залежать лише `Scripts/Net/SessionConnector.cs` і `Scripts/Net/NetworkedAvatar.cs`.
Деталі: [`README_Multiplayer.md`](../VRMP/VRMP/Assets/GAME/Scripts/Net/README_Multiplayer.md).

## 3. Налаштування OpenXR (вже в проєкті, перевір)

`Project Settings ▸ XR Plug-in Management ▸ OpenXR` (Android):

- увімкнено профілі **обох** вендорів: Oculus Touch / Meta Quest Touch Pro **і** PICO 4;
- **PICO Support** і **Meta Quest Support** увімкнено;
- **Meta Quest: Planes — вимкнено**. Інакше в маніфест потрапляє `USE_SCENE`, і застосунок
  прив'язується до кімнати Space Setup (~10×10 м). Гра площини не читає.
- **Meta Quest: Boundary Visibility — увімкнено, Suppress Visibility.**

Повторно застосувати ці два пункти можна через `VRMP ▸ Cross-vendor XR ▸ Ignore Meta walls`
(працює і в batchmode).

Passthrough налаштовано в сцені через AR Foundation (AR Camera Manager). Якщо він чорний,
перевір камеру: **Background Type = Solid Color з alpha 0**.

## 4. Збірка

- GUI: `File ▸ Build Settings` → Android → Build. Сцена в списку одна: `Assets/GAME/1_Game.unity`.
- CLI (коли Editor закрито):

  ```bash
  "C:/Program Files/Unity/Hub/Editor/6000.0.67f1/Editor/Unity.exe" -batchmode -quit \
    -projectPath "<repo>/VRMP/VRMP" \
    -executeMethod VRMP.Build.EditorTools.ApkBuilder.BuildAndroid \
    -buildOut "<repo>/VRMP/testbuilds/HomeFortress.apk" -logFile build.log
  ```

- Встановлення: `adb install -r <apk>`. Той самий APK працює на Quest і PICO.

APK у git не комітяться: готові збірки краще викладати через GitHub Releases.
