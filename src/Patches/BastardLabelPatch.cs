using System;
using System.Linq;
using DiplomacyAI.Core;
using DiplomacyAI.World;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace DiplomacyAI.Patches
{
    /// <summary>In the encyclopedia and the family lists, a child born out of wedlock reads as such until made legitimate.</summary>
    [HarmonyPatch(typeof(TaleWorlds.CampaignSystem.Conversation.ConversationHelper), nameof(TaleWorlds.CampaignSystem.Conversation.ConversationHelper.GetHeroRelationToHeroTextShort))]
    internal static class BastardLabelPatch
    {
        private static void Postfix(Hero queriedHero, Hero baseHero, bool uppercaseFirst, ref string __result)
        {
            try
            {
                if (queriedHero == null || baseHero == null || !DiplomacyAI.Settings.S.Get.BastardEncyclopediaTags) return;
                // a concubine seen from the one they live with (and the other way round)
                if (Concubines.Enabled && (Concubines.PartnerOf(queriedHero) == baseHero || Concubines.PartnerOf(baseHero) == queriedHero))
                {
                    string c = Concubines.PartnerOf(baseHero) == queriedHero ?L.T("DAI_e7b1c840", "amante") : queriedHero.IsFemale ? L.T("DAI_e7b1c841", "concubina") : L.T("DAI_e7b1c842", "concubino");
                    __result = uppercaseFirst && c.Length > 0 ? char.ToUpper(c[0]) + c.Substring(1) : c;
                    return;
                }
                // kinship the game has no word for (grandparents, cousins, half-siblings, stepfamily)
                bool plain = string.IsNullOrEmpty(__result);
                bool half = !plain && queriedHero.Siblings.Contains(baseHero) && !(queriedHero.Father != null && queriedHero.Mother != null && queriedHero.Father == baseHero.Father && queriedHero.Mother == baseHero.Mother);
                if (plain || half)
                {
                    string ext = FamilyTree.Label(queriedHero, baseHero);
                    if (!string.IsNullOrEmpty(ext)) { __result = uppercaseFirst ? ext : char.ToLower(ext[0]) + ext.Substring(1); return; }
                }
                if (!Baseborn.Enabled) return;
                if (queriedHero.Father != baseHero && queriedHero.Mother != baseHero) return;
                if (!Baseborn.IsBaseborn(queriedHero)) return;
                string label = queriedHero.IsFemale ? L.T("DAI_e7b1c821", "hija bastarda") : L.T("DAI_e7b1c822", "hijo bastardo");
                __result = uppercaseFirst && label.Length > 0 ? char.ToUpper(label[0]) + label.Substring(1) : label;
            }
            catch { }
        }
    }
}
