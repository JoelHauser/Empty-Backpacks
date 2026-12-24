using System;
using EFT;
using EFT.CameraControl;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DynamicBackpacks.Game
{
    /// <summary>Where the debug camera looks at your pack from.</summary>
    public enum PackView { BehindLeft, BehindRight, Side, Behind }

    /// <summary>Pack camera resolution: Normal 512, High 1024, Ultra 2048 (both smoothed down when drawn).</summary>
    public enum PackCameraQuality { Normal, High, Ultra }

    /// <summary>What the pack camera draws.</summary>
    public enum PackCameraShows { PackAndBody, PackOnly }

    /// <summary>
    /// Debug: a picture-in-picture view of your own pack, so it can be watched while filling it from
    /// the inventory in first person. Its own camera renders into a texture only while switched on;
    /// your pack's renderers are shown to this camera alone even if the game hides them in first
    /// person, and put back right after it draws.
    /// </summary>
    internal sealed class PackCamera : IDisposable
    {
        private PackCameraQuality _quality;
        private Light _light;
        private bool _lightOn;

        private GameObject _host;
        private Camera _camera;
        private RenderTexture _texture;
        private Camera.CameraCallback _preCull, _postRender;      // IL2CPP: the exact delegates combined in
        private Renderer[] _shown = new Renderer[0];
        private bool[] _wasOff = new bool[0];
        private ShadowCastingMode[] _wasMode = new ShadowCastingMode[0];
        private Renderer _target;
        private Transform _body;
        private PlayerBody _shownFor;
        private float _refreshShown;
        private readonly System.Collections.Generic.HashSet<Texture2D> _pinned = new System.Collections.Generic.HashSet<Texture2D>();
        /// <summary>Per renderer in <see cref="_shown"/>: drawn by this camera, or hidden from it.</summary>
        private bool[] _draw = new bool[0];
        private PackCameraShows _shows;

        internal bool Showing => _camera != null && _camera.enabled && _target != null;
        internal Texture Texture => _texture;

        /// <summary>Every LateUpdate: follow your pack, or switch off.</summary>
        internal void Update(bool on, PackView view, PackCameraShows shows, PackCameraQuality quality, bool light, WornPack yours)
        {
            _lightOn = light;
            if (_camera != null && quality != _quality) Resize(quality);
            _quality = quality;
            if (shows != _shows) _refreshShown = 0f;
            _shows = shows;
            var renderer = yours?.Skin != null ? yours.Skin.SkinnedMeshRenderer : null;
            if (!on || renderer == null)
            {
                if (_camera != null) _camera.enabled = false;
                _target = null;
                Unpin();
                return;
            }
            if (_camera == null) Create(quality);
            _target = renderer;
            _body = yours.Body != null ? yours.Body.transform : renderer.transform;
            // The body's renderers change with gear: refresh the list now and then, not every frame.
            if (yours.Body != _shownFor || Time.unscaledTime >= _refreshShown)
            {
                _shownFor = yours.Body;
                _refreshShown = Time.unscaledTime + 1f;
                _shown = yours.Body != null ? (Renderer[])yours.Body.GetComponentsInChildren<Renderer>(true) : new Renderer[] { renderer };
                _draw = Drawn(yours, _shown, shows);
                Pin(_shown);
            }

            var main = CameraManager.Exist ? CameraManager.Instance.Camera : Camera.main;
            // Same rendering path as the game's camera, so materials look as they do in game.
            if (main != null) _camera.renderingPath = main.actualRenderingPath;
            int mask = main != null ? main.cullingMask : ~0;
            foreach (var r in _shown) if (r != null) mask |= 1 << r.gameObject.layer;
            _camera.cullingMask = mask;
            if (_light != null) _light.cullingMask = mask;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            var centre = UMath.Center(renderer.bounds);
            Vector3 forward = Flat(_body.forward), right = Flat(_body.right);
            Vector3 from;
            switch (view)
            {
                case PackView.BehindRight: from = UMath.Add(UMath.Mul(UMath.Neg(forward), 1.3f), UMath.Mul(right, 0.85f)); break;
                case PackView.Side: from = UMath.Sub(UMath.Mul(UMath.Neg(right), 1.5f), UMath.Mul(forward, 0.15f)); break;
                case PackView.Behind: from = UMath.Mul(UMath.Neg(forward), 1.6f); break;
                default: from = UMath.Sub(UMath.Mul(UMath.Neg(forward), 1.3f), UMath.Mul(right, 0.85f)); break;
            }
            _camera.transform.position = UMath.Add(UMath.Add(centre, from), UMath.Mul(UMath.Vector3Up, 0.25f));
            _camera.transform.LookAt(centre);
            _camera.enabled = true;
        }

        /// <summary>
        /// In first person the game never draws your own sleeves and torso, so texture streaming
        /// keeps only their smallest mip, which averages to grey. While the camera is on, ask for
        /// full resolution; <see cref="Unpin"/> hands the choice back to the streamer.
        /// </summary>
        private void Pin(Renderer[] renderers)
        {
            foreach (var r in renderers)
            {
                if (r == null) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    foreach (int id in m.GetTexturePropertyNameIDs())
                    {
                        var t = m.GetTexture(id)?.TryCast<Texture2D>();
                        if (t != null && t.streamingMipmaps && _pinned.Add(t)) t.requestedMipmapLevel = 0;
                    }
                }
            }
        }

        private void Unpin()
        {
            foreach (var t in _pinned)
                if (t != null) t.ClearRequestedMipmapLevel();
            _pinned.Clear();
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return UMath.SqrMagnitude(v) > 1e-6f ? UMath.Normalized(v) : UMath.Vector3Forward;
        }

        private static int SizeOf(PackCameraQuality q) => q == PackCameraQuality.Ultra ? 2048 : q == PackCameraQuality.High ? 1024 : 512;

        /// <summary>
        /// Rendered larger than it is drawn and shrunk through mipmaps (trilinear): smooth edges
        /// that work with the game's deferred rendering, where hardware anti-aliasing does not.
        /// </summary>
        private RenderTexture MakeTexture(PackCameraQuality q)
        {
            int size = SizeOf(q);
            var t = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32);
            t.name = "DynamicBackpacks pack camera";
            t.useMipMap = q != PackCameraQuality.Normal;
            t.autoGenerateMips = q != PackCameraQuality.Normal;
            t.filterMode = q != PackCameraQuality.Normal ? FilterMode.Trilinear : FilterMode.Bilinear;
            t.anisoLevel = 4;
            t.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            t.Create();
            return t;
        }

        private void Resize(PackCameraQuality q)
        {
            var old = _texture;
            _texture = MakeTexture(q);
            _camera.targetTexture = _texture;
            if (old != null)
            {
                old.Release();
                Object.Destroy(old);
            }
        }

        private void Create(PackCameraQuality quality)
        {
            _texture = MakeTexture(quality);
            _host = new GameObject("DynamicBackpacks pack camera");
            Object.DontDestroyOnLoad(_host);
            _camera = _host.AddComponent<Camera>();
            _camera.targetTexture = _texture;
            // A soft fill light riding on the camera, switched on only while this camera draws.
            var lightHost = new GameObject("DynamicBackpacks pack camera light");
            lightHost.transform.SetParent(_host.transform, false);
            lightHost.transform.localPosition = new Vector3(0.4f, 0.5f, 0f);
            _light = lightHost.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.range = 4f;
            _light.intensity = 0.8f;
            _light.color = new Color(1f, 0.97f, 0.92f);
            _light.shadows = LightShadows.None;
            _light.enabled = false;
            _camera.fieldOfView = 32f;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 20f;
            _camera.depth = -50f;
            _camera.backgroundColor = new Color(0.11f, 0.12f, 0.13f);
            _camera.allowHDR = false;
            _camera.allowMSAA = false;
            _preCull = (Camera.CameraCallback)(Action<Camera>)SafeBeforeDraw;
            _postRender = (Camera.CameraCallback)(Action<Camera>)SafeAfterDraw;
            Camera.onPreCull = Il2CppSystem.Delegate.Combine(Camera.onPreCull, _preCull)?.Cast<Camera.CameraCallback>();
            Camera.onPostRender = Il2CppSystem.Delegate.Combine(Camera.onPostRender, _postRender)?.Cast<Camera.CameraCallback>();
        }

        /// <summary>
        /// What this camera draws. In first person the game splits your body (PlayerBody.
        /// UpdatePlayerRenders): the first-person "Hands" model is on, and the third-person body is
        /// shadows only. Drawing the first-person arms from outside showed them grey, so they are
        /// always hidden here and the third-person body is drawn as third person would. "Pack only"
        /// hides everything but the pack's own renderers.
        /// </summary>
        private static bool[] Drawn(WornPack yours, Renderer[] all, PackCameraShows shows)
        {
            var hands = new System.Collections.Generic.HashSet<Renderer>();
            if (yours.Body != null && yours.Body.BodySkins.TryGetValue(EBodyModelPart.Hands, out var handSkin) && handSkin != null)
            {
                if (handSkin._lods != null)
                    foreach (var lod in handSkin._lods)
                        if (lod != null && lod.SkinnedMeshRenderer != null) hands.Add(lod.SkinnedMeshRenderer);
            }
            var pack = new System.Collections.Generic.HashSet<Renderer>();
            if (yours.Body != null && yours.Body.SlotViews.TryGetByKey(EquipmentSlot.Backpack, out var view) && view?.Renderers != null)
                foreach (var r in view.Renderers) if (r != null) pack.Add(r);
            var draw = new bool[all.Length];
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (r == null || hands.Contains(r)) continue;
                draw[i] = shows == PackCameraShows.PackAndBody ? r.gameObject.activeInHierarchy : pack.Contains(r);
            }
            return draw;
        }

        // Native code calls these two: nothing may escape them on IL2CPP.
        private void SafeBeforeDraw(Camera cam)
        {
            try { BeforeDraw(cam); }
            catch (Exception e) { Plugin.Log.LogError($"Pack camera, before drawing: {e.Message}"); }
        }

        private void SafeAfterDraw(Camera cam)
        {
            try { AfterDraw(cam); }
            catch (Exception e) { Plugin.Log.LogError($"Pack camera, after drawing: {e.Message}"); }
        }

        // Show this camera what it should draw and hide the rest, then put every flag back exactly
        // as it was, so the game's own view never changes.
        private void BeforeDraw(Camera cam)
        {
            if (cam != _camera || _shown == null) return;
            if (_light != null) _light.enabled = _lightOn;
            Compat.GunOnPackCompat.ShowForCamera(_shownFor);
            if (_wasOff.Length != _shown.Length)
            {
                _wasOff = new bool[_shown.Length];
                _wasMode = new ShadowCastingMode[_shown.Length];
            }
            for (int i = 0; i < _shown.Length; i++)
            {
                var r = _shown[i];
                if (r == null) continue;
                _wasOff[i] = r.forceRenderingOff;
                _wasMode[i] = r.shadowCastingMode;
                bool draw = i < _draw.Length && _draw[i];
                r.forceRenderingOff = !draw;
                if (draw && r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) r.shadowCastingMode = ShadowCastingMode.On;
            }
        }

        private void AfterDraw(Camera cam)
        {
            if (cam != _camera) return;
            if (_light != null) _light.enabled = false;
            Compat.GunOnPackCompat.HideAfterCamera();
            if (_shown == null || _wasOff.Length != _shown.Length) return;
            for (int i = 0; i < _shown.Length; i++)
            {
                var r = _shown[i];
                if (r == null) continue;
                r.forceRenderingOff = _wasOff[i];
                r.shadowCastingMode = _wasMode[i];
            }
        }

        public void Dispose()
        {
            Unpin();
            if (_preCull != null) Camera.onPreCull = Il2CppSystem.Delegate.Remove(Camera.onPreCull, _preCull)?.Cast<Camera.CameraCallback>();
            if (_postRender != null) Camera.onPostRender = Il2CppSystem.Delegate.Remove(Camera.onPostRender, _postRender)?.Cast<Camera.CameraCallback>();
            _preCull = _postRender = null;
            if (_host != null) Object.Destroy(_host);
            if (_texture != null)
            {
                _texture.Release();
                Object.Destroy(_texture);
            }
            _camera = null;
            _texture = null;
        }
    }
}
