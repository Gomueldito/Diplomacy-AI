using System;
using System.Collections.Generic;
using DiplomacyAI.Core;
using HarmonyLib;
using SandBox.View.Map;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade.ViewModelCollection.EscapeMenu;

namespace DiplomacyAI.Patches
{
    /// <summary>Adds "Diplomacy AI" to the map's Escape menu. It opens the web editor.</summary>
    [HarmonyPatch(typeof(MapScreen), "GetEscapeMenuItems")]
    internal static class EscapeMenuPatch
    {
        private static void Postfix(List<EscapeMenuItemVM> __result)
        {
            try
            {
                if (__result == null) return;
                var item = new EscapeMenuItemVM(new TextObject("{=!}Diplomacy AI"),
                    o => Web.EditorServer.OpenInBrowser(),
                    "diplomacyai_editor",
                    () => new Tuple<bool, TextObject>(false, TextObject.GetEmpty()));
                __result.Insert(Math.Min(2, __result.Count), item);
            }
            catch (Exception ex) { Log.Error("Escape menu", ex); }
        }
    }
}
