using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicBackpacks.Core;

// Usage: Harness <pmsh dir> <out dir>
// For each exported mesh: builds the empty shape, checks it, writes <mesh>.pdef for tools/render.py.
// Exit code = number of failed checks.
internal static class Program
{
    private static int _failures;

    private static int Main(string[] args)
    {
        if (args[0] == "--dropped") return Dropped(args[1], args[2], args[3]);
        if (args[0] == "--bundles") return Bundles(args[1], args[2]);
        string outDir = args[args.Length - 1];
        var inDirs = args.Take(args.Length - 1).ToArray();
        Directory.CreateDirectory(outDir);
        SelfTests();
        foreach (var path in inDirs.SelectMany(d => Directory.GetFiles(d, "*.pmsh")).OrderBy(p => p))
        {
            var mesh = Read(path);
            var profile = new DeformProfile();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Deformer.TryBuild(mesh, profile, Deformer.DefaultFrames, out var shape, out var why))
            {
                Console.WriteLine($"SKIP {mesh.Name}: {why}");
                continue;
            }
            sw.Stop();
            Console.WriteLine($"{shape.Summary}  [{sw.ElapsedMilliseconds} ms]");
            Check(mesh, shape);
            if (shape.Variations.Length > 0)
            {
                float most = 0;
                foreach (var fr in shape.Variations) foreach (var d in fr.DeltaPositions) most = Math.Max(most, d.Length);
                Console.WriteLine($"  variety: {shape.Variations.Length} shapes, largest move {most * 100:0.0} cm");
            }
            Write(Path.Combine(outDir, mesh.Name + ".pdef"), shape);
        }
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECKS FAILED");
        return _failures;
    }

    /// <summary>
    /// Dropped models: each LOD0 is lined up with the worn mesh it shares most UVs with, then built
    /// and checked like a worn mesh (minus the harness check: a dropped model has no bones).
    /// </summary>
    private static int Dropped(string wornDir, string dropDir, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var worn = Directory.GetFiles(wornDir, "*.pmsh").Select(Read).Where(m => m.Name.IndexOf("lod1", StringComparison.OrdinalIgnoreCase) < 0).ToList();
        foreach (var path in Directory.GetFiles(dropDir, "*.pmsh").OrderBy(p => p))
        {
            var drop = Read(path);
            if (drop.Name.Contains("SHADOW") || drop.Name.IndexOf("lod1", StringComparison.OrdinalIgnoreCase) >= 0 || drop.Name.EndsWith("lod01")) continue;
            MeshInput best = null; M3 r = M3.Identity; V3 t = V3.Zero; int bestPairs = 0; float err = 0;
            foreach (var w in worn)
                if (Registration.TryByUv(w, drop, out var rr, out var tt, out int pairs, out float e) && pairs > bestPairs)
                { best = w; r = rr; t = tt; bestPairs = pairs; err = e; }
            if (best == null) { Fail($"{drop.Name}: no worn mesh shares its UVs"); continue; }
            if (!Deformer.TryBuild(best, new DeformProfile(), Deformer.DefaultFrames, out var wornShape, out var why)) { Fail($"{best.Name}: {why}"); continue; }
            if (!PackFrame.TryForDropped(wornShape.Frame, r, t, drop.Positions, out var frame, out why)) { Fail($"{drop.Name}: {why}"); continue; }
            if (!Deformer.TryBuildDropped(drop, frame, new DeformProfile(), Deformer.DefaultFrames, out var shape, out why)) { Fail($"{drop.Name}: {why}"); continue; }
            Console.WriteLine($"{drop.Name} <- {best.Name}: {bestPairs} UV pairs, fit {err * 1000:0} mm; {shape.Summary}");
            int flips = Deformer.Flipped(drop, shape.Frames.Last().DeltaPositions);
            if (flips > 0) Fail($"{flips} flips");
            float behind = 0;
            for (int v = 0; v < drop.VertexCount; v++)
                if (frame.ToFrame(drop.Positions[v]).Z < frame.PanelW - 0.005f) behind = Math.Max(behind, shape.Frames.Last().DeltaPositions[v].Length);
            if (behind > 0.002f) Fail($"moved {behind * 1000:0.0} mm on the wearer's side of the back panel");
            Write(Path.Combine(outDir, Path.GetFileNameWithoutExtension(path) + ".pdef"), shape);
        }
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECKS FAILED");
        return _failures;
    }

    /// <summary>Reads every mesh of every bundle under a folder with the plugin's own reader, for tools/check_reader.py to compare.</summary>
    private static int Bundles(string root, string outDir)
    {
        Directory.CreateDirectory(outDir);
        int meshes = 0;
        foreach (var path in Directory.GetFiles(root, "*.bundle", SearchOption.AllDirectories).OrderBy(p => p))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<MeshData> all;
            try { all = BundleReader.ReadMeshes(path, why => Fail(Path.GetFileName(path) + ": " + why)); }
            catch (Exception e) { Fail(Path.GetFileName(path) + ": " + e.Message); continue; }
            Console.WriteLine($"{Path.GetFileName(path)}: {all.Count} meshes, {clock.ElapsedMilliseconds} ms");
            meshes += all.Count;
            using (var w = new BinaryWriter(File.Create(Path.Combine(outDir, Path.GetFileName(path) + ".meshes"))))
            {
                w.Write(all.Count);
                foreach (var m in all)
                {
                    var i = m.Input;
                    var name = Encoding.UTF8.GetBytes(i.Name);
                    w.Write(name.Length); w.Write(name);
                    w.Write(i.VertexCount);
                    void Floats(IEnumerable<float> a) { var l = a?.ToArray() ?? new float[0]; w.Write(l.Length); foreach (var x in l) w.Write(x); }
                    void Ints(IEnumerable<int> a) { var l = a.ToArray(); w.Write(l.Length); foreach (var x in l) w.Write(x); }
                    IEnumerable<float> Flat(V3[] a) => a?.SelectMany(v => new[] { v.X, v.Y, v.Z });
                    Floats(Flat(i.Positions)); Floats(m.HasNormals ? Flat(i.Normals) : null); Floats(Flat(i.Tangents)); Floats(m.TangentW);
                    Floats(m.Colors?.Select(b => b / 255f)); Floats(i.Uv); Floats(m.Uv2);
                    Floats(m.HasBones ? i.BoneWeights : null); Ints(m.HasBones ? i.BoneIndices : new int[0]); Floats(i.Bindposes);
                    Ints(m.SubMeshes.Select(t => t.Length)); Ints(i.Triangles);
                }
            }
        }
        Console.WriteLine($"{meshes} meshes read, {_failures} failures");
        return _failures;
    }

    private static void Fail(string what)
    {
        _failures++;
        Console.WriteLine("  FAIL " + what);
    }

    private static void SelfTests()
    {
        // RigidFit recovers a known rotation.
        var rnd = new Random(1);
        var p = Enumerable.Range(0, 20).Select(_ => new V3((float)rnd.NextDouble(), (float)rnd.NextDouble(), (float)rnd.NextDouble() * 0.2f)).ToArray();
        float a = 0.4f;
        var rot = new M3(new V3((float)Math.Cos(a), (float)Math.Sin(a), 0), new V3(-(float)Math.Sin(a), (float)Math.Cos(a), 0), new V3(0, 0, 1));
        var q = p.Select(x => rot.Mul(x) + new V3(1, 2, 3)).ToArray();
        V3 pc = V3.Zero, qc = V3.Zero;
        foreach (var x in p) pc += x;
        foreach (var x in q) qc += x;
        pc /= p.Length; qc /= q.Length;
        var r = RigidFit.Rotation(p, q, pc, qc);
        float err = 0;
        for (int i = 0; i < p.Length; i++) err = Math.Max(err, (qc + r.Mul(p[i] - pc) - q[i]).Length);
        if (err > 1e-4f) Fail($"RigidFit error {err}");
        else Console.WriteLine($"self-test RigidFit ok (error {err:0.0e0})");

        // Variety weights: deterministic, all zero when empty, bounded, and contents to one side lean.
        var right = new List<Footprint> { new Footprint { X = 0.85f, Y = 0.8f, Cells = 4 }, new Footprint { X = 0.9f, Y = 0.3f, Cells = 2 } };
        var a1 = Variety.Weights(0.5f, right, "5c0e3eb886f7742015526062", 1f);
        var a2 = Variety.Weights(0.5f, right, "5c0e3eb886f7742015526062", 1f);
        var b1 = Variety.Weights(0.5f, right, "674d5e1f9a2c3b0011223344", 1f);
        if (!a1.SequenceEqual(a2)) Fail("variety weights not deterministic");
        if (a1.SequenceEqual(b1)) Fail("variety weights ignore the pack id");
        if (Variety.Weights(0f, right, "x", 1f).Any(w => w != 0f)) Fail("variety on an empty pack");
        if (a1.Any(w => w < 0f || w > 1f)) Fail("variety weight out of 0..1");
        Console.WriteLine($"self-test Variety ok: [{string.Join(", ", a1.Select(w => w.ToString("0.00")))}] vs other pack [{string.Join(", ", b1.Select(w => w.ToString("0.00")))}]");
    }

    private static void Check(MeshInput mesh, EmptyShape shape)
    {
        int n = mesh.VertexCount;
        var flex = shape.Flex;
        var empty = shape.Frames.Last();
        var moved = new V3[n];
        for (int v = 0; v < n; v++) moved[v] = mesh.Positions[v] + empty.DeltaPositions[v];

        // 1. The harness never moves: no bag weight, or (any mode) in front of the back panel.
        float harness = 0;
        for (int v = 0; v < n; v++)
            if (flex[v] < 0.02f || shape.Frame.ToFrame(mesh.Positions[v]).Z < shape.Frame.PanelW - 0.005f)
                harness = Math.Max(harness, empty.DeltaPositions[v].Length);
        if (harness > 0.002f) Fail($"harness moved {harness * 1000:0.0} mm");

        // 2. No triangle turns over.
        int flipped = 0, total = 0;
        for (int t = 0; t + 2 < mesh.Triangles.Length; t += 3)
        {
            int i0 = mesh.Triangles[t], i1 = mesh.Triangles[t + 1], i2 = mesh.Triangles[t + 2];
            var before = V3.Cross(mesh.Positions[i1] - mesh.Positions[i0], mesh.Positions[i2] - mesh.Positions[i0]);
            if (before.Length * 0.5f < 25e-6f) continue;
            total++;
            var after = V3.Cross(moved[i1] - moved[i0], moved[i2] - moved[i0]);
            if (V3.Dot(before, after) <= 0)
            {
                flipped++;
                var fr = shape.Frame;
                Console.WriteLine($"    flip tri {t / 3}: flex {flex[i0]:0.00}/{flex[i1]:0.00}/{flex[i2]:0.00} area {before.Length * 5e5f:0.0} mm2 " +
                    $"w {fr.ToFrame(mesh.Positions[i0]).Z - fr.PanelW:0.000} edges {(mesh.Positions[i1] - mesh.Positions[i0]).Length * 1000:0.0}/{(mesh.Positions[i2] - mesh.Positions[i0]).Length * 1000:0.0} mm");
            }
        }
        if (flipped > 0) Fail($"{flipped} of {total} triangles flipped");

        // 3. Nothing moves outward past the vanilla outer face or behind the back panel.
        var f = shape.Frame;
        float outer = float.MinValue, outerBefore = float.MinValue, behind = 0;
        for (int v = 0; v < n; v++)
        {
            if (flex[v] < 0.5f) continue;
            float wb = f.ToFrame(mesh.Positions[v]).Z, wa = f.ToFrame(moved[v]).Z;
            outerBefore = Math.Max(outerBefore, wb);
            outer = Math.Max(outer, wa);
            if (wb >= f.PanelW && wa < f.PanelW - 0.002f) behind = Math.Max(behind, f.PanelW - wa);
        }
        if (outer > outerBefore + 0.002f) Fail("bag grew outward");
        if (behind > 0) Fail($"bag pushed {behind * 1000:0.0} mm behind its back panel (into the wearer)");

        // 5. Deformer.DeltaAt (what the gun-on-pack fix uses) matches the blend shapes at real bag vertices.
        var weights = new float[shape.Variations.Length];
        for (int i = 0; i < weights.Length; i++) weights[i] = 0.3f + 0.1f * i;
        float worstDelta = 0;
        for (int v = 0; v < n; v += 7)
        {
            if (flex[v] < 0.999f || shape.Rigid[v] || empty.DeltaPositions[v].SqrLength < 1e-8f) continue;
            foreach (float e in new[] { 0.3f, 0.75f, 1f })
            {
                var expected = Deformer.EmptyDelta(shape, e, v);
                for (int i = 0; i < weights.Length; i++) expected += shape.Variations[i].DeltaPositions[v] * weights[i];
                var got = Deformer.DeltaAt(shape, e, weights, mesh.Positions[v]);
                worstDelta = Math.Max(worstDelta, (got - expected).Length);
            }
        }
        // Rigid parts and harness blends differ by design; bag vertices must agree to well under a millimetre.
        if (worstDelta > 0.0005f) Fail($"DeltaAt off the blend shapes by {worstDelta * 1000:0.00} mm");

        // 4. Normals stay unit length; texture stretch report (edge length ratio on moved triangles).
        float worstNormal = 0;
        for (int v = 0; v < n; v++) worstNormal = Math.Max(worstNormal, Math.Abs((mesh.Normals[v] + empty.DeltaNormals[v]).Length - 1));
        if (worstNormal > 0.01f) Fail($"normal off unit length by {worstNormal}");
        var ratios = new List<float>();
        for (int t = 0; t + 2 < mesh.Triangles.Length; t += 3)
            for (int e = 0; e < 3; e++)
            {
                int a = mesh.Triangles[t + e], b = mesh.Triangles[t + (e + 1) % 3];
                float l0 = (mesh.Positions[a] - mesh.Positions[b]).Length;
                if (l0 < 1e-5f || (empty.DeltaPositions[a].SqrLength + empty.DeltaPositions[b].SqrLength) < 1e-12f) continue;
                ratios.Add((moved[a] - moved[b]).Length / l0);
            }
        ratios.Sort();
        string stretch = ratios.Count == 0 ? "-" : $"edge length p1 {ratios[ratios.Count / 100]:0.00}, p50 {ratios[ratios.Count / 2]:0.00}, p99 {ratios[ratios.Count * 99 / 100]:0.00}";
        Console.WriteLine($"  depth {f.Depth * 100:0.0} cm -> {(outer - f.PanelW) * 100:0.0} cm outer, harness still, {flipped} flips, {stretch}");
    }

    private static MeshInput Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "PMSH") throw new InvalidDataException(path);
        int nameLen = r.ReadInt32(), n = r.ReadInt32(), ni = r.ReadInt32(), nb = r.ReadInt32(), nn = r.ReadInt32();
        var m = new MeshInput { Name = Encoding.UTF8.GetString(r.ReadBytes(nameLen)) };
        V3 R3() => new V3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        m.Positions = new V3[n]; for (int i = 0; i < n; i++) m.Positions[i] = R3();
        m.Normals = new V3[n]; for (int i = 0; i < n; i++) m.Normals[i] = R3();
        m.Tangents = new V3[n]; for (int i = 0; i < n; i++) { m.Tangents[i] = R3(); r.ReadSingle(); }
        m.Triangles = new int[ni]; for (int i = 0; i < ni; i++) m.Triangles[i] = r.ReadInt32();
        m.BoneIndices = new int[n * 4]; for (int i = 0; i < n * 4; i++) m.BoneIndices[i] = r.ReadInt32();
        m.BoneWeights = new float[n * 4]; for (int i = 0; i < n * 4; i++) m.BoneWeights[i] = r.ReadSingle();
        m.Bindposes = new float[nb * 16]; for (int i = 0; i < nb * 16; i++) m.Bindposes[i] = r.ReadSingle();
        m.BoneNames = new string[nn]; for (int i = 0; i < nn; i++) m.BoneNames[i] = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
        if (r.BaseStream.Position + 4 <= r.BaseStream.Length && r.ReadInt32() == 1)
        {
            m.Uv = new float[n * 2];
            for (int i = 0; i < n * 2; i++) m.Uv[i] = r.ReadSingle();
        }
        return m;
    }

    private static void Write(string path, EmptyShape shape)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Encoding.ASCII.GetBytes("PDEF"));
        w.Write(shape.Frames.Length);
        w.Write(shape.Vertices);
        foreach (var fr in shape.Frames)
        {
            w.Write(fr.Emptiness);
            foreach (var arr in new[] { fr.DeltaPositions, fr.DeltaNormals })
                foreach (var d in arr) { w.Write(d.X); w.Write(d.Y); w.Write(d.Z); }
        }
        var f = shape.Frame;
        foreach (var v in new[] { f.Origin, f.Right, f.Up, f.Back }) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        w.Write(shape.Variations.Length);
        foreach (var fr in shape.Variations)
            foreach (var d in fr.DeltaPositions) { w.Write(d.X); w.Write(d.Y); w.Write(d.Z); }
    }
}
