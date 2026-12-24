using System;
using System.Collections.Generic;
using UnityEngine;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Keeps meshes alive that only this mod refers to. On IL2CPP, Resources.UnloadUnusedAssets (run
    /// by the game between raids and during them) does not see references held by a plugin, so a
    /// vanilla mesh swapped out for its copy, or a copy no pack shows right now, would be unloaded
    /// under us and restoring the vanilla look would leave an invisible pack. DontUnloadUnusedAsset
    /// stops that; unloading a bundle for good still destroys its meshes as always.
    /// </summary>
    internal static class MeshPins
    {
        private sealed class Pin
        {
            internal Mesh Mesh;
            internal int Users;
            internal bool Ours;     // the flag was not set before us, so it is ours to take off
        }

        private static readonly Dictionary<IntPtr, Pin> Pins = new Dictionary<IntPtr, Pin>();

        /// <summary>A mesh this mod made: kept until it is destroyed.</summary>
        internal static Mesh Keep(Mesh ours)
        {
            ours.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            return ours;
        }

        /// <summary>A vanilla mesh some model needs back later. Pair with <see cref="Remove"/>.</summary>
        internal static void Add(Mesh mesh)
        {
            if (mesh == null) return;
            if (!Pins.TryGetValue(mesh.Pointer, out var pin))
            {
                Pins[mesh.Pointer] = pin = new Pin { Mesh = mesh };
                var flags = mesh.hideFlags;
                pin.Ours = (flags & HideFlags.DontUnloadUnusedAsset) == 0;
                if (pin.Ours) mesh.hideFlags = flags | HideFlags.DontUnloadUnusedAsset;
            }
            pin.Users++;
        }

        /// <summary>Works on a mesh that has been destroyed since, too.</summary>
        internal static void Remove(Mesh mesh)
        {
            if (mesh is null || !Pins.TryGetValue(mesh.Pointer, out var pin) || --pin.Users > 0) return;
            Pins.Remove(mesh.Pointer);
            if (pin.Ours && pin.Mesh != null) pin.Mesh.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
        }
    }
}
