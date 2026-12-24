using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using DynamicBackpacks.Core;
using DynamicBackpacks.Game;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicBackpacks.Compat
{
    /// <summary>
    /// Keeps BackpackGunSlot's gun on the bag when the bag changes shape.
    /// <para>
    /// BackpackGunSlot ("Gun on pack") picks two points on the bag's side from the vanilla
    /// vertex positions when it places the gun (<c>Mount._restTop</c>, <c>_restBottom</c>, in pack
    /// mesh space), then moves the gun every frame with the bones only (<c>Mount.Follow</c>). It
    /// cannot see a blend shape, so on an emptied bag the gun stayed where the full bag's side was.
    /// </para>
    /// <para>
    /// After each Follow this adds what the blend shape does at those two points, read from the
    /// renderer's actual weight: the gun moves with the surface and turns with the line between
    /// the points. BackpackGunSlot itself is not changed; everything is looked up by name, and if a
    /// name is missing this logs one warning and stays off. Loose packs are not deformed, so only
    /// worn mounts are touched.
    /// </para>
    /// </summary>
    internal sealed class GunOnPackCompat
    {
        internal const string Guid = "com.20fpsguy.backpackgunslot";

        private static GunOnPackCompat _instance;

        private readonly AccessTools.FieldRef<object, Renderer> _packRenderer;
        private readonly AccessTools.FieldRef<object, GameObject> _pivot;
        private readonly AccessTools.FieldRef<object, Vector3> _restTop, _restBottom;
        private readonly AccessTools.FieldRef<object, object> _bottom;
        private readonly AccessTools.FieldRef<object, bool> _placed, _hidden;
        private readonly Type _wornMount;
        private readonly MethodInfo _describe;
        private readonly FieldInfo _manager, _mounts;
        // By native address; the values hold their object, so an address stays its own while it is a key.
        private readonly Dictionary<IntPtr, (Mesh mesh, Matrix4x4[] poses)> _bindposes = new Dictionary<IntPtr, (Mesh, Matrix4x4[])>();
        private readonly Dictionary<IntPtr, (SkinnedMeshRenderer skin, int bone)> _bagBone = new Dictionary<IntPtr, (SkinnedMeshRenderer, int)>();
        private int _corrected;
        private readonly AccessTools.FieldRef<object, Renderer[]> _renderers;
        private readonly AccessTools.FieldRef<object, bool[]> _offByModel;
        private readonly AccessTools.FieldRef<object, bool> _tooFar;
        private readonly AccessTools.FieldRef<object, EFT.PlayerBody> _body;
        private readonly MethodInfo _follow;
        private readonly List<object> _shownForCamera = new List<object>();
        private readonly float[] _variety = new float[Core.Variety.Count];

        private GunOnPackCompat(Type mount, Type wornMount, Type feature)
        {
            _wornMount = wornMount;
            _packRenderer = AccessTools.FieldRefAccess<object, Renderer>(Field(mount, "_packRenderer"));
            _pivot = AccessTools.FieldRefAccess<object, GameObject>(Field(mount, "_pivot"));
            _restTop = AccessTools.FieldRefAccess<object, Vector3>(Field(mount, "_restTop"));
            _restBottom = AccessTools.FieldRefAccess<object, Vector3>(Field(mount, "_restBottom"));
            _bottom = AccessTools.FieldRefAccess<object, object>(Field(mount, "_bottom"));
            _placed = AccessTools.FieldRefAccess<object, bool>(Field(mount, "_placed"));
            _hidden = AccessTools.FieldRefAccess<object, bool>(Field(mount, "_hidden"));
            _describe = AccessTools.Method(mount, "Describe");
            _renderers = AccessTools.FieldRefAccess<object, Renderer[]>(Field(mount, "_renderers"));
            _offByModel = AccessTools.FieldRefAccess<object, bool[]>(Field(mount, "_offByModel"));
            _tooFar = AccessTools.FieldRefAccess<object, bool>(Field(mount, "_tooFar"));
            _body = AccessTools.FieldRefAccess<object, EFT.PlayerBody>(Field(wornMount, "_body"));
            _follow = AccessTools.Method(mount, "Follow");
            _manager = AccessTools.Field(feature, "Manager");
            _mounts = _manager != null ? AccessTools.Field(_manager.FieldType, "_mounts") : null;
        }

        private static FieldInfo Field(Type type, string name) =>
            AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

        /// <summary>Sets up when BackpackGunSlot is loaded. Returns the undo for the teardown, or null.</summary>
        internal static Action TryEnable()
        {
            if (!IL2CPPChainloader.Instance.Plugins.ContainsKey(Guid)) return null;
            try
            {
                var mount = AccessTools.TypeByName("BackpackGunSlot.GunOnPack.Mount");
                var worn = AccessTools.TypeByName("BackpackGunSlot.GunOnPack.WornMount");
                var feature = AccessTools.TypeByName("BackpackGunSlot.GunOnPack.Feature");
                var follow = mount != null ? AccessTools.Method(mount, "Follow") : null;
                if (mount == null || worn == null || feature == null || follow == null)
                    throw new MissingMemberException("BackpackGunSlot.GunOnPack Mount/WornMount/Feature/Follow");

                _instance = new GunOnPackCompat(mount, worn, feature);
                var patch = new FollowPatch(follow);
                patch.Enable();
                Plugin.Tracker.Reporting += _instance.Report;
                Plugin.Log.LogInfo("BackpackGunSlot found: guns on packs follow the bag's shape");
                return () =>
                {
                    patch.Disable();
                    if (Plugin.Tracker != null) Plugin.Tracker.Reporting -= _instance.Report;
                    _instance = null;
                };
            }
            catch (Exception e)
            {
                _instance = null;
                Plugin.Log.LogWarning($"BackpackGunSlot found but its gun-on-pack code is not the one this version knows " +
                                      $"({e.Message}); guns on emptied packs may hang off the bag.");
                return null;
            }
        }

        /// <summary>BackpackGunSlot's own (managed) Mount.Follow, found by name at start-up.</summary>
        private sealed class FollowPatch : PackPatch
        {
            private readonly MethodBase _target;
            internal FollowPatch(MethodBase target) => _target = target;
            protected override MethodBase GetTargetMethod() => _target;

            [PatchPrefix]
            private static void Prefix(object __instance, out Vector3 __state) => FollowPrefix(__instance, out __state);

            [PatchPostfix]
            private static void Postfix(object __instance, Vector3 __state) => FollowPostfix(__instance, __state);
        }

        // Follow returns early (hidden, unseen) without moving the gun; then nothing must be added
        // again on top of last frame's correction. The prefix remembers where the gun was.
        private static void FollowPrefix(object __instance, out Vector3 __state)
        {
            __state = new Vector3 { x = float.NaN };
            var self = _instance;
            if (self == null || !self._wornMount.IsInstanceOfType(__instance)) return;
            var pivot = self._pivot(__instance);
            if (pivot != null) __state = pivot.transform.position;
        }

        private static void FollowPostfix(object __instance, Vector3 __state)
        {
            var self = _instance;
            if (self == null || float.IsNaN(__state.x)) return;
            try { self.Correct(__instance, __state); }
            catch (Exception e)
            {
                // Never break the gun: log once and stop correcting.
                Plugin.Log.LogError($"Gun-on-pack shape correction failed, turning it off: {e}");
                _instance = null;
            }
        }

        private void Correct(object mount, Vector3 before)
        {
            if (!_placed(mount) || _hidden(mount)) return;
            var pivot = _pivot(mount);
            if (pivot == null || !pivot.activeSelf) return;
            var t = pivot.transform;
            if (UMath.Eq(t.position, before)) return;   // Follow did not move it this frame

            var skin = _packRenderer(mount)?.TryCast<SkinnedMeshRenderer>();
            if (skin == null) return;
            var mesh = skin.sharedMesh;
            var meshes = Plugin.Tracker?.Meshes;
            if (meshes == null || !meshes.TryGetShape(mesh, out var shape)) return;
            int index = meshes.ShapeIndexOf(mesh);
            if (index < 0) return;
            float emptiness = skin.GetBlendShapeWeight(index) / 100f;
            if (emptiness <= 0.001f) return;
            if (!BagToWorld(skin, mesh, out var toWorld)) return;

            var indices = meshes.VariationIndicesOf(mesh);
            for (int i = 0; i < _variety.Length; i++)
                _variety[i] = i < indices.Length ? skin.GetBlendShapeWeight(indices[i]) / 100f : 0f;

            var top = _restTop(mount);
            var dTop = UMath.MultiplyVector(toWorld, ToUnity(Deformer.DeltaAt(shape, emptiness, _variety, FromUnity(top))));
            var rotation = t.rotation;
            if (_bottom(mount) != null)
            {
                // Turn with the line between the two tie points, as Follow aims the gun along it.
                var bottom = _restBottom(mount);
                var dBottom = UMath.MultiplyVector(toWorld, ToUnity(Deformer.DeltaAt(shape, emptiness, _variety, FromUnity(bottom))));
                var along = UMath.MultiplyVector(toWorld, UMath.Sub(top, bottom));
                var moved = UMath.Sub(UMath.Add(along, dTop), dBottom);
                if (UMath.SqrMagnitude(along) > 1e-8f && UMath.SqrMagnitude(moved) > 1e-8f)
                    rotation = Quaternion.FromToRotation(along, moved) * rotation;
            }
            t.SetPositionAndRotation(UMath.Add(t.position, dTop), rotation);
            _corrected++;
        }

        /// <summary>Pack mesh space to world, through the Backpack bone (the bone that carries the bag).</summary>
        private bool BagToWorld(SkinnedMeshRenderer skin, Mesh mesh, out Matrix4x4 toWorld)
        {
            toWorld = default;
            var bones = skin.bones;
            if (!_bagBone.TryGetValue(skin.Pointer, out var found) || found.bone < 0 || found.bone >= bones.Length || bones[found.bone] == null ||
                !bones[found.bone].name.EndsWith("HumanBackpack", StringComparison.Ordinal))
            {
                int bone = -1;
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] != null && bones[i].name.EndsWith("HumanBackpack", StringComparison.Ordinal)) { bone = i; break; }
                if (_bagBone.Count > 256) _bagBone.Clear();
                _bagBone[skin.Pointer] = found = (skin, bone);
            }
            if (found.bone < 0) return false;
            if (!_bindposes.TryGetValue(mesh.Pointer, out var held))
            {
                if (_bindposes.Count > 64) _bindposes.Clear();
                _bindposes[mesh.Pointer] = held = (mesh, mesh.bindposes);
            }
            if (found.bone >= held.poses.Length) return false;
            toWorld = bones[found.bone].localToWorldMatrix * held.poses[found.bone];
            return true;
        }

        /// <summary>
        /// Debug pack camera, just before it draws: BackpackGunSlot hides your own gun in first
        /// person (and stops moving it). Show the gun of each mount on <paramref name="body"/> that is
        /// hidden only for that reason, posed for this frame by BackpackGunSlot's own Follow (with
        /// the shape correction), so the pack camera sees it on the bag.
        /// </summary>
        internal static void ShowForCamera(EFT.PlayerBody body)
        {
            var self = _instance;
            if (self == null || body == null) return;
            try { self.Show(body); }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Showing the pack gun to the pack camera: {e}");
                self.Unshow();
            }
        }

        /// <summary>Right after the pack camera drew: hidden again, exactly as BackpackGunSlot had it.</summary>
        internal static void HideAfterCamera() => _instance?.Unshow();

        private void Show(EFT.PlayerBody body)
        {
            _shownForCamera.Clear();
            var manager = _manager?.GetValue(null);
            if (manager == null || !(_mounts?.GetValue(manager) is IList mounts)) return;
            foreach (var mount in mounts)
            {
                if (mount == null || !_wornMount.IsInstanceOfType(mount) || _body(mount)?.Pointer != body.Pointer) continue;
                if (!_placed(mount) || !_hidden(mount) || _tooFar(mount) || _pivot(mount) == null) continue;
                _hidden(mount) = false;
                _shownForCamera.Add(mount);
                _follow.Invoke(mount, null);
                var renderers = _renderers(mount);
                var off = _offByModel(mount);
                for (int i = 0; i < renderers.Length; i++)
                    if (renderers[i] != null) renderers[i].forceRenderingOff = i < off.Length && off[i];
            }
        }

        private void Unshow()
        {
            foreach (var mount in _shownForCamera)
            {
                _hidden(mount) = true;
                foreach (var r in _renderers(mount))
                    if (r != null) r.forceRenderingOff = true;
            }
            _shownForCamera.Clear();
        }

        /// <summary>Verbose heartbeat: BackpackGunSlot's own status line for every worn gun.</summary>
        private void Report(Action<string> log)
        {
            log($"  Gun on pack: {_corrected} corrections in 5 s");
            _corrected = 0;
            var manager = _manager?.GetValue(null);
            if (manager == null || _mounts == null || _describe == null) return;
            if (!(_mounts.GetValue(manager) is IList mounts)) return;
            foreach (var mount in mounts)
                if (mount != null && _wornMount.IsInstanceOfType(mount))
                {
                    string line;
                    try { line = (string)_describe.Invoke(mount, null); }
                    catch (Exception e) { line = e.GetBaseException().Message; }
                    if (line != null && line.Contains(" gun ")) log("    " + line);
                }
        }

        private static V3 FromUnity(Vector3 v) => new V3(v.x, v.y, v.z);
        private static Vector3 ToUnity(V3 v) => new Vector3 { x = v.X, y = v.Y, z = v.Z };
    }
}
