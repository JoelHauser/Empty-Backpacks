using SPTushonka.Reflection.Patching;

namespace DynamicBackpacks.Game
{
    /// <summary>
    /// Base of every patch here. SPT 5.0 disables mods that patch with [HarmonyPatch], PatchAll or
    /// harmony.Patch (analyzer rule SPT0014), so all of them are ModulePatch, under the plugin's id.
    /// </summary>
    public abstract class PackPatch : ModulePatch
    {
        protected PackPatch() : base(Plugin.PluginGuid) { }
    }
}
