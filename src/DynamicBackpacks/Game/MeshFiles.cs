using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DynamicBackpacks.Core;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Readable copies of pack meshes. EFT 1.3.5 ships every pack mesh without a CPU copy, and neither way
    /// of reading one back from the graphics card exists on this build (AsyncGPUReadback is stripped, a
    /// mesh's GraphicsBuffer is an access violation). So the numbers come from the bundle file the game
    /// loaded the mesh from (<see cref="BundleReader"/>), on a worker thread, and are put into a new mesh
    /// with plain property setters the game itself has compiled in.
    /// </summary>
    internal static class MeshFiles
    {
        private sealed class Loaded
        {
            internal Task<Contents> Task;
            internal float LastUsed;
        }

        internal sealed class Contents
        {
            internal List<MeshData> Meshes;
            internal readonly List<string> Skipped = new List<string>();
            internal string Failure;
        }

        // One bundle holds all of a pack's meshes, so it is read once and kept for the minute they are asked for in.
        private static readonly Dictionary<string, Loaded> Files = new Dictionary<string, Loaded>(StringComparer.OrdinalIgnoreCase);
        private const float KeepSeconds = 60f;

        /// <summary>The bundle files a pack's meshes can be in: its own, then (mods only) the ones that bundle depends on.</summary>
        internal static List<string> FilesFor(CompoundItem pack)
        {
            var files = new List<string>();
            string key = pack?.Template?.Prefab?.path;
            if (string.IsNullOrEmpty(key)) return files;
            // SPT's list of mod bundles; a mod's bundle replaces the game's own under the same name.
            if (SPTushonka.Custom.Utils.BundleManager.Bundles.TryGetValue(key, out var mod))
            {
                Add(files, SPTushonka.Custom.Utils.BundleManager.GetBundleFilePath(mod));
                if (mod.Dependencies != null)
                    foreach (var other in mod.Dependencies)
                        Add(files, SPTushonka.Custom.Utils.BundleManager.Bundles.TryGetValue(other, out var m)
                            ? SPTushonka.Custom.Utils.BundleManager.GetBundleFilePath(m) : Vanilla(other));
            }
            else Add(files, Vanilla(key));
            return files;
        }

        private static string Vanilla(string key) =>
            Path.Combine(BepInEx.Paths.GameRootPath, "EscapeFromTarkov_Data", "StreamingAssets", "Windows", key);

        private static void Add(List<string> files, string path)
        {
            if (File.Exists(path) && !files.Contains(path)) files.Add(path);
        }

        internal static Task<Contents> Open(string path)
        {
            if (!Files.TryGetValue(path, out var file))
                Files[path] = file = new Loaded { Task = Task.Run(() => Read(path)) };
            file.LastUsed = Time.unscaledTime;
            return file.Task;
        }

        /// <summary>On a worker thread: managed code only.</summary>
        private static Contents Read(string path)
        {
            var contents = new Contents();
            try { contents.Meshes = BundleReader.ReadMeshes(path, contents.Skipped.Add); }
            catch (Exception e) { contents.Failure = e.Message; }
            return contents;
        }

        /// <summary>Now and then: lets go of files nobody asked for lately.</summary>
        internal static void Sweep(float now)
        {
            List<string> old = null;
            foreach (var pair in Files)
                if (pair.Value.Task.IsCompleted && now - pair.Value.LastUsed > KeepSeconds) (old ?? (old = new List<string>())).Add(pair.Key);
            if (old != null)
                foreach (var path in old) Files.Remove(path);
        }

        internal static void Clear() => Files.Clear();

        /// <summary>A new mesh from file data. Main thread. The vertex order is the original's.</summary>
        internal static Mesh Build(MeshData data)
        {
            var input = data.Input;
            int n = input.VertexCount;
            var mesh = MeshPins.Keep(new Mesh());
            try
            {
                mesh.name = input.Name + " (readable)";
                if (n > 65535) mesh.indexFormat = IndexFormat.UInt32;
                mesh.vertices = DeformedMeshes.ToUnity(input.Positions);
                if (data.HasNormals) mesh.normals = DeformedMeshes.ToUnity(input.Normals);
                if (data.TangentW != null)
                {
                    var tangents = new Il2CppStructArray<Vector4>(n);
                    var to = tangents.AsSpan();
                    for (int i = 0; i < n; i++)
                    {
                        to[i].x = input.Tangents[i].X;
                        to[i].y = input.Tangents[i].Y;
                        to[i].z = input.Tangents[i].Z;
                        to[i].w = data.TangentW[i];
                    }
                    mesh.tangents = tangents;
                }
                if (data.Colors != null)
                {
                    var colors = new Il2CppStructArray<Color32>(n);
                    var to = colors.AsSpan();
                    for (int i = 0; i < n; i++)
                    {
                        to[i].r = data.Colors[i * 4];
                        to[i].g = data.Colors[i * 4 + 1];
                        to[i].b = data.Colors[i * 4 + 2];
                        to[i].a = data.Colors[i * 4 + 3];
                    }
                    mesh.colors32 = colors;
                }
                if (input.Uv != null) mesh.uv = Uvs(input.Uv);
                if (data.Uv2 != null) mesh.uv2 = Uvs(data.Uv2);
                if (data.HasBones)
                {
                    var weights = new Il2CppStructArray<BoneWeight>(n);
                    var to = weights.AsSpan();
                    for (int i = 0; i < n; i++)
                    {
                        ref var w = ref to[i];
                        w.m_BoneIndex0 = input.BoneIndices[i * 4]; w.m_Weight0 = input.BoneWeights[i * 4];
                        w.m_BoneIndex1 = input.BoneIndices[i * 4 + 1]; w.m_Weight1 = input.BoneWeights[i * 4 + 1];
                        w.m_BoneIndex2 = input.BoneIndices[i * 4 + 2]; w.m_Weight2 = input.BoneWeights[i * 4 + 2];
                        w.m_BoneIndex3 = input.BoneIndices[i * 4 + 3]; w.m_Weight3 = input.BoneWeights[i * 4 + 3];
                    }
                    mesh.boneWeights = weights;
                    var poses = new Il2CppStructArray<Matrix4x4>(input.Bindposes.Length / 16);
                    var pose = poses.AsSpan();
                    for (int b = 0; b < pose.Length; b++)
                    {
                        ref var m = ref pose[b];
                        var from = input.Bindposes;
                        int o = b * 16;     // row by row
                        m.m00 = from[o]; m.m01 = from[o + 1]; m.m02 = from[o + 2]; m.m03 = from[o + 3];
                        m.m10 = from[o + 4]; m.m11 = from[o + 5]; m.m12 = from[o + 6]; m.m13 = from[o + 7];
                        m.m20 = from[o + 8]; m.m21 = from[o + 9]; m.m22 = from[o + 10]; m.m23 = from[o + 11];
                        m.m30 = from[o + 12]; m.m31 = from[o + 13]; m.m32 = from[o + 14]; m.m33 = from[o + 15];
                    }
                    mesh.bindposes = poses;
                }
                if (data.SubMeshes.Length != 1) mesh.subMeshCount = data.SubMeshes.Length;
                for (int s = 0; s < data.SubMeshes.Length; s++) mesh.SetTriangles(new Il2CppStructArray<int>(data.SubMeshes[s]), s);
                mesh.bounds = new Bounds
                {
                    m_Center = new Vector3 { x = data.Center.X, y = data.Center.Y, z = data.Center.Z },
                    m_Extents = new Vector3 { x = data.Extents.X, y = data.Extents.Y, z = data.Extents.Z },
                };
                if (mesh.vertexCount != n || mesh.subMeshCount != data.SubMeshes.Length) throw new InvalidOperationException("the game did not accept the mesh data");
                return mesh;
            }
            catch (Exception)
            {
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
        }

        private static Il2CppStructArray<Vector2> Uvs(float[] uv)
        {
            var r = new Il2CppStructArray<Vector2>(uv.Length / 2);
            var to = r.AsSpan();
            for (int i = 0; i < to.Length; i++)
            {
                to[i].x = uv[i * 2];
                to[i].y = uv[i * 2 + 1];
            }
            return r;
        }
    }

    /// <summary>Finds one mesh in its pack's bundle: matched by name, vertex count and bounds.</summary>
    internal sealed class MeshRead
    {
        private readonly List<string> _files;
        private readonly string _name;
        private readonly int _vertices;
        private readonly Vector3 _center, _extents;
        private int _at;
        private MeshData _found;
        private string _why;

        internal MeshRead(Mesh source, CompoundItem pack)
        {
            _name = source.name;
            _vertices = source.vertexCount;
            var bounds = source.bounds;
            _center = bounds.m_Center;
            _extents = bounds.m_Extents;
            _files = MeshFiles.FilesFor(pack);
            if (_files.Count == 0) _why = "it has no readable copy and its bundle file was not found";
        }

        /// <summary>Every frame: true when finished, found or not.</summary>
        internal bool Step()
        {
            while (_found == null && _at < _files.Count)
            {
                var task = MeshFiles.Open(_files[_at]);
                if (!task.IsCompleted) return false;
                var contents = task.Result;
                string file = Path.GetFileName(_files[_at]);
                if (contents.Failure != null) _why = $"could not read {file}: {contents.Failure}";
                else
                {
                    _found = contents.Meshes.Find(Matches);
                    string skipped = contents.Skipped.Find(s => s.StartsWith(_name + ":", StringComparison.Ordinal));
                    if (skipped != null) _why = $"could not read it from {file}: {skipped}";
                    else if (_found == null && _why == null) _why = $"it is not in {file}";
                }
                _at++;
            }
            return true;
        }

        private bool Matches(MeshData m) =>
            m.Input.VertexCount == _vertices && m.Input.Name == _name && Near(m.Center, _center) && Near(m.Extents, _extents);

        private static bool Near(V3 a, Vector3 b) =>
            Math.Abs(a.X - b.x) < 0.002f && Math.Abs(a.Y - b.y) < 0.002f && Math.Abs(a.Z - b.z) < 0.002f;

        /// <summary>The readable copy (pinned), or null with the reason.</summary>
        internal Mesh Build(out string why)
        {
            why = null;
            if (_found == null)
            {
                why = _why ?? "not read yet";
                return null;
            }
            try { return MeshFiles.Build(_found); }
            catch (Exception e)
            {
                why = "could not rebuild it from its bundle: " + e.Message;
                return null;
            }
        }
    }
}
