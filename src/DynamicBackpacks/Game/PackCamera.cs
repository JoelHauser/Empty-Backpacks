using System;
using EFT;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DynamicBackpacks.Game
{
    /// <summary>Where the debug camera looks at your pack from.</summary>
    public enum PackView { BehindLeft, BehindRight, Side, Behind }

    /// <summary>
    /// Debug: a picture-in-picture view of your own pack, so it can be watched while filling it from
    /// the inventory in first person. Its own camera renders into a texture only while switched on;
    /// your pack's renderers are shown to this camera alone even if the game hides them in first
    /// person, and put back right after it draws.
    /// </summary>
    internal sealed class PackCamera : IDisposable
    {
        private const int Size = 512;

        private GameObject _host;
        private Camera _camera;
        private RenderTexture _texture;
        private Renderer[] _shown = new Renderer[0];
        private bool[] _wasOff = new bool[0];
        private ShadowCastingMode[] _wasMode = new ShadowCastingMode[0];
        private Renderer _target;
        private Transform _body;
        private PlayerBody _shownFor;
        private float _refreshShown;
        private readonly System.Collections.Generic.HashSet<Texture2D> _pinned = new System.Collections.Generic.HashSet<Texture2D>();

        internal bool Showing => _camera != null && _camera.enabled && _target != null;
        internal Texture Texture => _texture;

        /// <summary>Every LateUpdate: follow your pack, or switch off.</summary>
        internal void Update(bool on, PackView view, WornPack yours)
        {
            var renderer = yours?.Skin != null ? yours.Skin.SkinnedMeshRenderer : null;
            if (!on || renderer == null)
            {
                if (_camera != null) _camera.enabled = false;
                _target = null;
                Unpin();
                return;
            }
            if (_camera == null) Create();
            _target = renderer;
            _body = yours.Body != null ? yours.Body.transform : renderer.transform;
            // The body's renderers change with gear: refresh the list now and then, not every frame.
            if (yours.Body != _shownFor || Time.unscaledTime >= _refreshShown)
            {
                _shownFor = yours.Body;
                _refreshShown = Time.unscaledTime + 1f;
                _shown = yours.Body != null ? yours.Body.GetComponentsInChildren<Renderer>(false) : new[] { (Renderer)renderer };
                Pin(_shown);
            }

            var main = CameraManager.Exist ? CameraManager.Instance.Camera : Camera.main;
            int mask = main != null ? main.cullingMask : ~0;
            foreach (var r in _shown) if (r != null) mask |= 1 << r.gameObject.layer;
            _camera.cullingMask = mask;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            var centre = renderer.bounds.center;
            Vector3 forward = Flat(_body.forward), right = Flat(_body.right);
            Vector3 from;
            switch (view)
            {
                case PackView.BehindRight: from = -forward * 1.3f + right * 0.85f; break;
                case PackView.Side: from = -right * 1.5f - forward * 0.15f; break;
                case PackView.Behind: from = -forward * 1.6f; break;
                default: from = -forward * 1.3f - right * 0.85f; break;
            }
            _camera.transform.position = centre + from + Vector3.up * 0.25f;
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
            var ids = new System.Collections.Generic.List<int>();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    ids.Clear();
                    m.GetTexturePropertyNameIDs(ids);
                    foreach (int id in ids)
                        if (m.GetTexture(id) is Texture2D t && t.streamingMipmaps && _pinned.Add(t))
                            t.requestedMipmapLevel = 0;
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
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        private void Create()
        {
            _texture = new RenderTexture(Size, Size, 24) { name = "DynamicBackpacks pack camera" };
            _host = new GameObject("DynamicBackpacks pack camera");
            Object.DontDestroyOnLoad(_host);
            _camera = _host.AddComponent<Camera>();
            _camera.targetTexture = _texture;
            _camera.fieldOfView = 32f;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 20f;
            _camera.depth = -50f;
            _camera.backgroundColor = new Color(0.11f, 0.12f, 0.13f);
            _camera.allowHDR = false;
            _camera.allowMSAA = false;
            Camera.onPreCull += BeforeDraw;
            Camera.onPostRender += AfterDraw;
        }

        // The game may hide your own body's renderers in first person (or draw them as shadows only):
        // show them to this camera, then put every flag back exactly as it was.
        private void BeforeDraw(Camera cam)
        {
            if (cam != _camera || _shown == null) return;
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
                r.forceRenderingOff = false;
                if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) r.shadowCastingMode = ShadowCastingMode.On;
            }
        }

        private void AfterDraw(Camera cam)
        {
            if (cam != _camera || _shown == null || _wasOff.Length != _shown.Length) return;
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
            Camera.onPreCull -= BeforeDraw;
            Camera.onPostRender -= AfterDraw;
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
