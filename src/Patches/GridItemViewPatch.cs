using System.Reflection;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace ArmorClassIcon.Patches;

public class GridItemViewPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GridItemView), nameof(GridItemView.UpdateInfo));
    }

    [PatchPostfix]
    public static void Postfix(GridItemView __instance)
    {
        IconUpdater.Apply(__instance, __instance.BottomPanel?.ItemViewStats, __instance.Item, __instance.Examined);
    }
}