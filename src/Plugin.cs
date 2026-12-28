using System;
using System.Reflection;
using ArmorClassIcon;
using ArmorClassIcon.Patches;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

[assembly: AssemblyProduct(ModInfo.Name)]
[assembly: AssemblyTitle(ModInfo.Name)]
[assembly: AssemblyDescription(ModInfo.Description)]
[assembly: AssemblyCopyright(ModInfo.Copyright)]
[assembly: AssemblyVersion(ModInfo.Version)]
[assembly: AssemblyFileVersion(ModInfo.Version)]
[assembly: AssemblyInformationalVersion(ModInfo.Version)]

namespace ArmorClassIcon;

[BepInPlugin(ModInfo.Guid, ModInfo.ClientName, ModInfo.Version)]
[BepInDependency("com.sptushonka.core")]
public class Plugin : BasePlugin
{
    public override void Load()
    {
        Settings.Init(Config);
        
        new ItemViewStatsPatch().Enable();
        new GridItemViewPatch().Enable();
        
        AddComponent<LateUpdateComponent>();
    }
}

public class LateUpdateComponent(IntPtr pointer) : MonoBehaviour(pointer)
{
    private void LateUpdate()
    {
        ItemViewStatsPatch.RefreshIfRequested();
    }
}
