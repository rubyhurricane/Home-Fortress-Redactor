// RoomThumbnail.cs
// The picture on a save card: the room from above at an angle, like the dollhouse view,
// rendered by a throwaway camera into a small texture and encoded as JPEG.
//
// WHY NOT THE PLAYER'S VIEW. This is mixed reality: the player's camera clears to
// transparent and the headset composites passthrough behind it, so a grab of that view
// is a few wall edges floating on black. A camera of our own frames the whole room the
// same way every time, so cards are comparable at a glance.
//
// WHAT IS IN THE SHOT. Only the room layers — FromHendsRay (blocks, walls, ceilings) and
// Floor. Menus, hands and avatars sit on Default/UI and stay out; the start menu itself
// floats right inside the room when this runs. Ceilings are switched off for the one
// render, or the shot from above would show a lid.
//
// FRAMED ON THE BLOCKS, not on the floor: the ground slab is 60 x 60 m, and fitting that
// would shrink the room to a speck. No blocks yet — a 6 m square round the player.
//
// CONTRAST IS STRETCHED. The room's materials are made to sit dim over passthrough, so
// rendered on their own they come out as dark purple on navy — on a card at arm's
// length, a room you cannot make out. Every pixel's difference from the navy background
// is amplified until the brightest tones reach white: the background stays exactly the
// card's navy, the room lifts off it. Gain is capped so an empty floor does not turn
// into noise.
//
// SYNCHRONOUS READBACK. ReadPixels stalls the GPU for a frame. That is fine here because
// a thumbnail is taken only at natural pauses — the menu opening, a new room, the SAVE
// button — and it keeps the bytes in hand on return, with no texture to keep alive
// across frames while a callback is pending.

using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Build.Save
{
    public static class RoomThumbnail
    {
        public const int Width = 320;
        public const int Height = 200;

        private const int JpegQuality = 75;
        private const float Pitch = 50f;
        private const float YawFromRoom = 45f;
        private const float Margin = 1.12f;
        private const float EmptyRoomSize = 6f;

        // Palette navy, as the card behind the picture.
        private static readonly Color Background = new Color32(0x21, 0x1E, 0x49, 0xFF);

        /// <summary>JPEG bytes of the room as it stands, or null if it cannot be rendered.</summary>
        public static byte[] Capture()
        {
            Bounds bounds = Frame();

            var go = new GameObject("RoomThumbnailCamera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.cullingMask = LayerMask.GetMask("FromHendsRay", "Floor");
            cam.orthographic = true;
            cam.allowHDR = false;
            cam.allowMSAA = false;

            Aim(cam, bounds);

            var rt = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32,
                                                RenderTextureReadWrite.sRGB);
            cam.targetTexture = rt;

            var hidden = HideCeilings();
            var previous = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                var request = new RenderPipeline.StandardRequest { destination = rt };
                if (RenderPipeline.SupportsRenderRequest(cam, request))
                    RenderPipeline.SubmitRenderRequest(cam, request);
                else
                    cam.Render();

                RenderTexture.active = rt;
                tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                var pixels = tex.GetPixels32();
                StretchFromBackground(pixels, Background);
                tex.SetPixels32(pixels);
                tex.Apply(false);
                return tex.EncodeToJPG(JpegQuality);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[VRMP] Room thumbnail failed: {e.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                foreach (var r in hidden) if (r != null) r.enabled = true;
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                Discard(tex);
                Discard(go);
            }
        }

        // The blocks' combined bounds, or a square round the player when there are none.
        private static Bounds Frame()
        {
            bool any = false;
            var bounds = new Bounds();

            foreach (var tag in Object.FindObjectsByType<PlacedBlockTag>(FindObjectsSortMode.None))
                foreach (var r in tag.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled) continue;
                    if (any) bounds.Encapsulate(r.bounds);
                    else { bounds = r.bounds; any = true; }
                }

            if (any) return bounds;

            Vector3 centre = Vector3.zero;
            var head = VRMP.Net.XRRigReference.Instance != null ? VRMP.Net.XRRigReference.Instance.Head : null;
            if (head != null) centre = new Vector3(head.position.x, head.position.y - 1.5f, head.position.z);
            return new Bounds(centre, new Vector3(EmptyRoomSize, 0.5f, EmptyRoomSize));
        }

        // Look down at the box from a corner, turned with the room so its walls run
        // diagonally across the picture, and size the orthographic view to fit it.
        private static void Aim(Camera cam, Bounds b)
        {
            var pivot = WorldPivot.Root;
            float yaw = (pivot != null ? pivot.eulerAngles.y : 0f) + YawFromRoom;
            var rot = Quaternion.Euler(Pitch, yaw, 0f);
            var inv = Quaternion.Inverse(rot);

            float halfW = 0f, halfH = 0f;
            Vector3 e = b.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -e.x : e.x,
                                         (i & 2) == 0 ? -e.y : e.y,
                                         (i & 4) == 0 ? -e.z : e.z);
                Vector3 c = inv * corner;
                halfW = Mathf.Max(halfW, Mathf.Abs(c.x));
                halfH = Mathf.Max(halfH, Mathf.Abs(c.y));
            }

            float aspect = (float)Width / Height;
            float radius = e.magnitude;

            cam.transform.rotation = rot;
            cam.transform.position = b.center - rot * Vector3.forward * (radius + 5f);
            cam.orthographicSize = Mathf.Max(halfH, halfW / aspect, 0.5f) * Margin;
            cam.aspect = aspect;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = radius * 2f + 10f;
        }

        /// <summary>
        /// Push every pixel away from <paramref name="background"/> by one gain, chosen so
        /// the 99.5th percentile of brightness lands on white (at most MaxGain).
        /// </summary>
        public static void StretchFromBackground(Color32[] pixels, Color32 background, float maxGain = 3f)
        {
            if (pixels == null || pixels.Length == 0) return;

            var histogram = new int[256];
            foreach (var c in pixels) histogram[Luma(c)]++;

            int hi = 0, sum = 0;
            for (; hi < 255; hi++)
            {
                sum += histogram[hi];
                if (sum >= pixels.Length * 0.995f) break;
            }

            int bg = Luma(background);
            if (hi <= bg + 2) return;

            float gain = Mathf.Min((255f - bg) / (hi - bg), maxGain);
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                pixels[i] = new Color32(Push(c.r, background.r, gain), Push(c.g, background.g, gain),
                                        Push(c.b, background.b, gain), c.a);
            }
        }

        private static int Luma(Color32 c) => (c.r * 54 + c.g * 183 + c.b * 19) >> 8;

        private static byte Push(byte v, byte from, float gain) =>
            (byte)Mathf.Clamp(Mathf.RoundToInt(from + (v - from) * gain), 0, 255);

        private static System.Collections.Generic.List<Renderer> HideCeilings()
        {
            var hidden = new System.Collections.Generic.List<Renderer>();
            foreach (var s in Object.FindObjectsByType<VRMP.Ceiling.CeilingSurface>(FindObjectsSortMode.None))
                foreach (var r in s.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            return hidden;
        }

        private static void Discard(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }
    }
}
