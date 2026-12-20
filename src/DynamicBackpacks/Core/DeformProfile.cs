namespace DynamicBackpacks.Core
{
    /// <summary>
    /// How one kind of pack collapses when empty. Lengths are fractions of the bag's own measured
    /// size unless the name says metres, so one profile fits packs of different sizes.
    /// </summary>
    public sealed class DeformProfile
    {
        /// <summary>Profile name, shown in the debug overlay.</summary>
        public string Name = "generic";

        /// <summary>Depth left at the outer face when empty, as a fraction of the full depth.</summary>
        public float MinDepth = 0.45f;

        /// <summary>
        /// How much more depth the base keeps than the top, as a fraction of the full depth. Things
        /// settle at the bottom and the base panel holds its shape; the upper body caves in.
        /// </summary>
        public float BaseKeep = 0.18f;

        /// <summary>
        /// The layer next to the back panel that keeps its shape (padding, frame sheet), as a
        /// fraction of the depth. The compression eases in over it instead of starting at the panel.
        /// </summary>
        public float Padding = 0.12f;

        /// <summary>How far the outer, upper part slumps down when empty, as a fraction of the bag height.</summary>
        public float Sag = 0.07f;

        /// <summary>How much the outer part of the bag pulls in at the sides when empty, as a fraction of its width.</summary>
        public float Narrow = 0.06f;

        /// <summary>Depth of the horizontal folds an empty bag gets, in metres.</summary>
        public float FoldDepth = 0.010f;

        /// <summary>Distance between folds, in metres.</summary>
        public float FoldSpacing = 0.085f;

        /// <summary>
        /// Separate mesh parts smaller than this (bounding box diagonal, metres) are hardware:
        /// buckles, zipper pulls, clips. They move as rigid bodies and are never squashed.
        /// </summary>
        public float RigidPartSize = 0.07f;

        /// <summary>
        /// How much bags differ from each other with their contents (side slack, settling, lumps),
        /// 0 (every bag the same) to 1.
        /// </summary>
        public float Variety = 1f;

        /// <summary>Overall strength, 0 (vanilla) to 1.</summary>
        public float Intensity = 1f;

        public DeformProfile Clone() => (DeformProfile)MemberwiseClone();

        /// <summary>A short line for logs and the overlay.</summary>
        public string Describe() =>
            $"{Name}: depth {MinDepth:0.00}, base +{BaseKeep:0.00}, padding {Padding:0.00}, sag {Sag:0.00}, narrow {Narrow:0.00}, folds {FoldDepth * 100f:0.0} cm, variety {Variety:0.00}, intensity {Intensity:0.00}";
    }
}
