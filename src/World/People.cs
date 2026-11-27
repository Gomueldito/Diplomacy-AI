using System;
using System.Linq;
using DiplomacyAI.Core;
using DiplomacyAI.Dialogue;
using DiplomacyAI.Memory;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace DiplomacyAI.World
{
    /// <summary>
    /// Turns an extra (a scene resident or one of your soldiers) into a named hero who stays in the world as a local
    /// wanderer or joins you as a companion. They keep their face, age and memory of you.
    /// </summary>
    internal static class People
    {
        /// <summary>companion = joins the player's clan and party.</summary>
        /// <summary>
        /// After a commoner is made a lord, the game still reads the old occupation from their CharacterObject when
        /// it creates their children. Sets that hidden copy to match. Harmless if the game already agrees.
        /// </summary>
        public static void SyncOccupation(Hero h)
        {
            try
            {
                var co = h?.CharacterObject;
                if (co == null || h.Occupation != Occupation.Lord || co.GetDefaultOccupation() == Occupation.Lord) return;
                var f = HarmonyLib.AccessTools.Field(typeof(CharacterObject), "_occupation");
                if (f != null) f.SetValue(co, Occupation.Lord);
            }
            catch (Exception ex) { Log.Warn("Could not match the occupation of " + h?.Name + ": " + ex.Message); }
        }

        /// <summary>
        /// Every living lord whose hidden occupation lags behind, matched at once (on loading and
        /// each day). How many were matched.
        /// </summary>
        public static int SyncAll()
        {
            int n = 0;
            try
            {
                foreach (var h in Hero.AllAliveHeroes)
                {
                    var co = h?.CharacterObject;
                    if (co == null || h.Occupation != Occupation.Lord || co.GetDefaultOccupation() == Occupation.Lord) continue;
                    SyncOccupation(h); n++;
                }
                if (n > 0) Log.Info($"[occupations] matched the hidden occupation of {n} lord(s)");
            }
            catch (Exception ex) { Log.Warn("Matching occupations: " + ex.Message); }
            return n;
        }

        /// <summary>
        /// A child born a lord to a parent whose hidden occupation was not, would be named as a commoner by the game: named
        /// as a lord is ("Name", or "Name of the {clan}" in a band, a nomad house, a sect or mercenaries) and matched.
        /// </summary>
        public static void OnHeroCreated(Hero h, bool bornNaturally)
        {
            try
            {
                var co = h?.CharacterObject;
                if (!bornNaturally || co == null || h.Occupation != Occupation.Lord || co.GetDefaultOccupation() == Occupation.Lord) return;
                var first = h.FirstName;
                if (first != null)
                {
                    var clan = h.Clan;
                    TextObject full = first;
                    if (clan != null && (clan.IsMafia || clan.IsNomad || clan.IsUnderMercenaryService || clan.IsSect))
                    {
                        full = new TextObject("{=4z1t75be}{FIRSTNAME} of the {CLAN_NAME}");
                        full.SetTextVariable("CLAN_NAME", clan.InformalName);
                        full.SetTextVariable("FIRSTNAME", first);
                    }
                    h.SetName(full, first);
                }
                SyncOccupation(h);
            }
            catch (Exception ex) { Log.Warn("Naming a newborn lord: " + ex.Message); }
        }

        public static Hero Promote(Speaker s, Agent agent, bool companion, out string error)
        {
            error = null;
            try
            {
                if (s == null || s.IsHero || s.Character == null) { error = L.T("DAI_854c39ee", "ya es un personaje con nombre"); return null; }
                if (companion && Clan.PlayerClan.Companions.Count >= Clan.PlayerClan.CompanionLimit) { error = L.T("DAI_f636277a", "no te queda sitio para más compañeros"); return null; }
                var st = Settlement.CurrentSettlement ?? s.ResidentSettlement
                         ?? Settlement.All.Where(x => x.IsTown).OrderBy(x => x.GetPosition2D.Distance(MobileParty.MainParty.GetPosition2D)).FirstOrDefault();
                if (st == null) { error = "no hay asentamiento de referencia"; return null; }

                bool female = s.IsFemale;
                var culture = s.Culture ?? st.Culture;
                // Template: a wanderer of the same culture and sex, which gives sensible starting skills and gear
                var templates = CharacterObject.All.Where(c => c.IsTemplate && c.Occupation == Occupation.Wanderer && c.IsFemale == female).ToList();
                var template = templates.Where(c => c.Culture == culture).OrderBy(_ => Guid.NewGuid()).FirstOrDefault() ?? templates.OrderBy(_ => Guid.NewGuid()).FirstOrDefault();
                if (template == null) { error = L.T("DAI_b2d8f675", "el juego no tiene un molde de errante para crear al personaje"); return null; }

                int age = (int)Math.Max(18f, Math.Min(70f, s.Age));
                var hero = HeroCreator.CreateSpecialHero(template, st, null, null, age);
                string name = s.Name;
                var full = new TextObject("{=!}" + name);
                hero.SetName(full, full);
                try { if (agent != null) hero.StaticBodyProperties = agent.BodyPropertiesValue.StaticProperties; } catch (Exception ex) { Log.Warn("Could not copy the face: " + ex.Message); }
                hero.SetNewOccupation(Occupation.Wanderer);
                hero.ChangeState(Hero.CharacterStates.Active);

                try
                {
                    var old = s.Memory;
                    var nm = MemoryStore.Get(hero.StringId, name);
                    JsonConvert.PopulateObject(JsonConvert.SerializeObject(old), nm);
                    nm.HeroId = hero.StringId; nm.HeroName = name;
                    if (nm.Profile != null) nm.Profile.GivenName = "";
                    nm.ConversationCount = Math.Max(1, nm.ConversationCount);
                    nm.Turns.Add(new ChatTurn { Role = "player", Day = CampaignTime.Now.ToDays,
                        Text = companion ? "[What happened: you left your old life and entered their service as a sworn companion. You ride with them now.]"
                                         : "[What happened: they made it plain they will seek you out again. You are now someone they know by name.]" });
                }
                catch (Exception ex) { Log.Error("Transfer memory to the new character", ex); }

                if (companion)
                {
                    AddCompanionAction.Apply(Clan.PlayerClan, hero);
                    AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, true);
                    // If they were one of your soldiers, take one off the roster (it's the same man)
                    try { if (MobileParty.MainParty.MemberRoster.GetTroopCount(s.Character) > 0) MobileParty.MainParty.MemberRoster.AddToCounts(s.Character, -1); } catch { }
                }
                else EnterSettlementAction.ApplyForCharacterOnly(hero, st);
                SceneTravel.NotePromoted(agent, hero);
                ResidentFaces.Forget(s.Key);

                SaveFiles.Flush();
                Log.Info($"[people] {name} becomes a named character ({hero.StringId}){(companion ? ", your companion" : $", wanderer from {st.Name}")}");
                return hero;
            }
            catch (Exception ex) { Log.Error("Turn an extra into a character", ex); error = ex.Message; return null; }
        }

        /// <summary>Creates a relative of the player from the editor, with real in-game kinship.</summary>
        public static Hero CreateFamily(string relation, string name, bool female, int age, string cultureId, out string error)
        {
            error = null;
            try
            {
                var p = Hero.MainHero;
                name = (name ?? "").Trim();
                relation = (relation ?? "").Trim().ToLowerInvariant();
                if (name.Length < 2) { error = L.T("DAI_9271ee6c", "Ponle nombre."); return null; }
                if (relation == "spouse" && p.Spouse != null) { error = L.T("DAI_2603bf41", "Ya estás casado."); return null; }
                if (relation == "child") { age = Math.Max(0, Math.Min((int)p.Age - 16, age)); if (p.Age < 17) { error = L.T("DAI_e43ca0c4", "Eres demasiado joven para tener hijos."); return null; } }
                else if (relation == "parent") { age = Math.Max((int)p.Age + 16, age); if ((female ? p.Mother : p.Father) != null) { error = female ? L.T("DAI_de5d5b50", "Ya tienes madre.") : L.T("DAI_42716849", "Ya tienes padre."); return null; } }
                else age = Math.Max(18, Math.Min(80, age));
                if (relation == "sibling" && p.Father == null && p.Mother == null) { error = L.T("DAI_fb600910", "Para tener hermanos primero hace falta un padre o una madre: crea antes un progenitor."); return null; }

                var culture = TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObject<CultureObject>(cultureId ?? "") ?? p.Culture;
                var templates = CharacterObject.All.Where(c => c.IsTemplate && c.Occupation == Occupation.Wanderer && c.IsFemale == female).ToList();
                var template = templates.Where(c => c.Culture == culture).OrderBy(_ => Guid.NewGuid()).FirstOrDefault() ?? templates.OrderBy(_ => Guid.NewGuid()).FirstOrDefault();
                if (template == null) { error = L.T("DAI_89a46e62", "El juego no tiene un molde para ese sexo."); return null; }
                var st = Settlement.CurrentSettlement ?? p.HomeSettlement ?? Settlement.All.Where(x => x.IsTown).OrderBy(x => x.GetPosition2D.Distance(MobileParty.MainParty.GetPosition2D)).First();
                var hero = HeroCreator.CreateSpecialHero(template, st, Clan.PlayerClan, null, Math.Max(1, age));
                var full = new TextObject("{=!}" + name);
                hero.SetName(full, full);
                hero.SetNewOccupation(Occupation.Lord); SyncOccupation(hero);
                if (hero.Clan != Clan.PlayerClan) hero.Clan = Clan.PlayerClan;

                switch (relation)
                {
                    case "child":
                        if (p.IsFemale) { hero.Mother = p; if (p.Spouse != null) hero.Father = p.Spouse; } else { hero.Father = p; if (p.Spouse != null) hero.Mother = p.Spouse; }
                        break;
                    case "sibling": hero.Father = p.Father; hero.Mother = p.Mother; break;
                    case "parent": if (female) p.Mother = hero; else p.Father = hero; break;
                    case "spouse": MarriageAction.Apply(p, hero, false); break;
                    default: error = L.T("DAI_96a911e0", "Parentesco no válido."); return null;
                }
                if (hero.IsChild) { hero.ChangeState(Hero.CharacterStates.NotSpawned); try { hero.ChangeState(Hero.CharacterStates.Active); } catch { } }
                else
                {
                    hero.ChangeState(Hero.CharacterStates.Active);
                    AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, true);
                }
                MemoryStore.Get(hero.StringId, name);
                SaveFiles.Flush();
                Log.Info($"[people] relative created from the editor: {name} ({relation}, {hero.StringId})");
                return hero;
            }
            catch (Exception ex) { Log.Error("Create relative", ex); error = null; return null; }   // the editor shows its own text; the detail stays in the log
        }

        public static Hero CreateCompanion(string name, bool female, int age, string cultureId, out string error)
        {
            error = null;
            try
            {
                name = (name ?? "").Trim();
                if (name.Length < 2) { error = L.T("DAI_9271ee6c", "Ponle nombre."); return null; }
                if (Clan.PlayerClan.Companions.Count >= Clan.PlayerClan.CompanionLimit) { error = L.T("DAI_dd6592dc", "No te queda sitio para más compañeros."); return null; }
                var culture = TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObject<CultureObject>(cultureId ?? "") ?? Hero.MainHero.Culture;
                var templates = CharacterObject.All.Where(c => c.IsTemplate && c.Occupation == Occupation.Wanderer && c.IsFemale == female).ToList();
                var template = templates.Where(c => c.Culture == culture).OrderBy(_ => Guid.NewGuid()).FirstOrDefault() ?? templates.OrderBy(_ => Guid.NewGuid()).FirstOrDefault();
                if (template == null) { error = L.T("DAI_a12b008e", "El juego no tiene un molde de errante para ese sexo."); return null; }
                var st = Settlement.CurrentSettlement ?? Settlement.All.Where(x => x.IsTown).OrderBy(x => x.GetPosition2D.Distance(MobileParty.MainParty.GetPosition2D)).First();
                var hero = HeroCreator.CreateSpecialHero(template, st, null, null, Math.Max(18, Math.Min(70, age)));
                var full = new TextObject("{=!}" + name);
                hero.SetName(full, full);
                hero.SetNewOccupation(Occupation.Wanderer);
                hero.ChangeState(Hero.CharacterStates.Active);
                AddCompanionAction.Apply(Clan.PlayerClan, hero);
                AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, true);
                MemoryStore.Get(hero.StringId, name);
                SaveFiles.Flush();
                Log.Info($"[people] companion created from the editor: {name} ({hero.StringId})");
                return hero;
            }
            catch (Exception ex) { Log.Error("Create companion", ex); error = null; return null; }   // the editor shows its own text; the detail stays in the log
        }
    }
}
