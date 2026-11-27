using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DiplomacyAI.Core;
using DiplomacyAI.Memory;
using DiplomacyAI.Settings;
using DiplomacyAI.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace DiplomacyAI.Dialogue
{
    /// <summary>
    /// What ties the NPC to the player beyond the game's relation: trust (do I believe their word?),
    /// romance, and what authority the player has over them.
    /// </summary>
    internal static class Bonds
    {
        private static readonly Random Rng = new Random();
        private static Hero P => Hero.MainHero;

        // ============================================================ trust

        /// <summary>First time only: starting trust comes from the existing in-game bond.</summary>
        public static void EnsureTrust(Speaker s)
        {
            var mem = s.Memory;
            if (mem.TrustSet) return;
            int t = 0;
            if (s.IsHero)
            {
                var h = s.Hero;
                t = (int)h.GetRelationWithPlayer() / 2;
                if (IsCloseFamily(h)) t += 30;
                else if (h.Clan != null && h.Clan == Clan.PlayerClan) t += 20;
                t -= mem.LiesSuspected * S.Get.TrustLostPerLie;
            }
            mem.Trust = Clamp(t, -100, 100);
            mem.TrustSet = true;
        }

        public static string DescribeTrust(int t)
        {
            if (t <= -50) return "you believe nothing they say and expect betrayal";
            if (t <= -15) return "you distrust them and weigh every word";
            if (t < 15) return "you neither trust nor distrust them yet";
            if (t < 40) return "you trust them in small matters";
            if (t < 70) return "you trust them with things that matter";
            return "you would trust them with your life";
        }

        public static int ChangeTrust(Speaker s, int delta)
        {
            EnsureTrust(s);
            int before = s.Memory.Trust;
            s.Memory.Trust = Clamp(before + delta, -100, 100);
            return s.Memory.Trust - before;
        }

        // ============================================================ romance

        public static bool IsCloseFamily(Hero h)
        {
            if (h == null) return false;
            try
            {
                return h.Father == P || h.Mother == P || P.Father == h || P.Mother == h || h.Siblings.Contains(P)
                       || (h.Father != null && (h.Father.Father == P || h.Father.Mother == P))
                       || (h.Mother != null && (h.Mother.Father == P || h.Mother.Mother == P))
                       || (P.Father != null && (P.Father.Father == h || P.Father.Mother == h))
                       || (P.Mother != null && (P.Mother.Father == h || P.Mother.Mother == h));
            }
            catch { return true; }
        }

        public static bool RomancePossible(Speaker s)
        {
            var cfg = S.Get;
            if (!cfg.EnableRomance || !s.IsHero) return false;
            var h = s.Hero;
            if (h.Age < 18 || P.Age < 18) return false;
            if (RomanceForced(h)) return true;
            if (IsCloseFamily(h)) return false;
            if (h.IsFemale == P.IsFemale && !cfg.RomanceSameSex) return false;
            return true;
        }

        /// <summary>The player has marked this character as open to romance with them, kin or not.</summary>
        public static bool RomanceForced(Hero h) => h != null && World.WorldSim.State?.RomanceForced?.Contains(h.StringId) == true;

        /// <summary>Kinship or sex keeps romance out, unless the player has forced it for this character.</summary>
        public static bool RomanceBarred(Hero h)
        {
            if (h == null) return true;
            if (RomanceForced(h) && S.Get.EnableRomance && h.Age >= 18 && P.Age >= 18) return false;
            return IsCloseFamily(h) || (h.IsFemale == P.IsFemale && !S.Get.RomanceSameSex);
        }

        /// <summary>The «force romance» line shows for an adult whom kinship or sex would keep out.</summary>
        public static bool CanForceRomance(Hero h) =>
            h != null && h != P && h.IsAlive && S.Get.EnableRomance && h.Age >= 18 && P.Age >= 18 && !RomanceForced(h)
            && (IsCloseFamily(h) || (h.IsFemale == P.IsFemale && !S.Get.RomanceSameSex));

        public static void SetRomanceForced(Hero h, bool on)
        {
            try
            {
                var list = World.WorldSim.State?.RomanceForced;
                if (h == null || list == null) return;
                if (on) { if (!list.Contains(h.StringId)) list.Add(h.StringId); }
                else list.Remove(h.StringId);
                Log.Info($"[romance] {h.Name}: romance {(on ? "forced on" : "no longer forced")} by the player");
                SaveFiles.Dirty();
            }
            catch (Exception ex) { Log.Error("Forcing romance", ex); }
        }

        /// <summary>A spouse already loves the player even if Diplomacy AI hadn't recorded it yet.</summary>
        public static void EnsureRomance(Speaker s)
        {
            if (!s.IsHero) return;
            var mem = s.Memory;
            if (mem.Romance == 0 && mem.LastRomanceDay < 0 && s.Hero.Spouse == P)
            {
                mem.Romance = Clamp(55 + (int)s.Hero.GetRelationWithPlayer() / 3, 40, 90);
                mem.LastRomanceDay = CampaignTime.Now.ToDays;
            }
        }

        public static string DescribeRomance(int r)
        {
            if (r <= 0) return "none — you feel nothing romantic for them";
            if (r < 20) return "a spark — you notice them, nothing more";
            if (r < 50) return "courtship — you enjoy their attention and flirt back, but you are not won yet";
            if (r < 80) return "in love — you want to be with them";
            return "devoted — they are the love of your life";
        }

        public static int ChangeRomance(Speaker s, int delta)
        {
            var mem = s.Memory;
            int before = mem.Romance;
            mem.Romance = Clamp(before + delta, 0, 100);
            return mem.Romance - before;
        }

        /// <summary>Talking or writing counts as contact and stops romance from cooling.</summary>
        public static void Touch(HeroMemory mem)
        {
            if (mem != null) mem.LastRomanceDay = CampaignTime.Now.ToDays;
        }

        /// <summary>Romance cools without contact.</summary>
        public static void OnDailyTick()
        {
            try
            {
                var cfg = S.Get;
                if (!cfg.EnableRomance) return;
                double now = CampaignTime.Now.ToDays;
                foreach (var mem in MemoryStore.AllHeroes)
                {
                    if (mem.Romance <= 0) continue;
                    double last = Math.Max(mem.LastRomanceDay, mem.LastConversationDay);
                    if (last < 0) { mem.LastRomanceDay = now; continue; }
                    if (now - last < cfg.RomanceDecayAfterDays) continue;
                    var h = Hero.Find(mem.HeroId);
                    if (h == null || h.IsDead) { mem.Romance = 0; continue; }
                    if (h.PartyBelongedTo != null && h.PartyBelongedTo.IsMainParty) continue;   // travels with the player, doesn't cool
                    int floor = h.Spouse == P ? 40 : 0;
                    if (mem.Romance > floor) mem.Romance = Math.Max(floor, mem.Romance - Math.Max(1, cfg.RomanceFadeAmount));
                }
            }
            catch (Exception ex) { Log.Error("Romance: daily tick", ex); }
        }

        /// <summary>A night together. Spouses can get pregnant. Returns the text to show.</summary>
        public static string Intimacy(Speaker s)
        {
            var mem = s.Memory;
            var h = s.Hero;
            mem.LastIntimacyDay = CampaignTime.Now.ToDays;
            Touch(mem);
            try { ChangeRomance(s, S.Get.IntimacyRomanceGain); } catch { }
            try
            {
                if (h.Spouse == P && h.IsFemale != P.IsFemale)
                {
                    var mother = h.IsFemale ? h : P;
                    // Cycle day matters: near zero during the period, double on fertile days
                    if (!mother.IsPregnant && mother.Age < 46 && Rng.Next(1000) < Math.Min(1000f, S.Get.PregnancyChancePercent * 10 * World.Mood.FertilityFactor(mother)))
                    {
                        MakePregnantAction.Apply(mother);
                        Log.Info($"Pregnancy: {mother.Name}");
                    }
                }
                // Not married to each other: the child, if there is one, is born out of wedlock
                else if (h.Spouse != P && h.IsFemale != P.IsFemale) World.Baseborn.TryWithPlayer(h);
            }
            catch (Exception ex) { Log.Error("Intimacy: pregnancy", ex); }
            return L.F("DAI_8c0a210d", $"Pasas un rato a solas con {s.Name}.");
        }

        // ============================================================ tension and threat

        /// <summary>Current tension, minus what has cooled off over the days.</summary>
        public static int Tension(HeroMemory mem)
        {
            if (mem.Tension <= 0) return 0;
            double now = CampaignTime.Now.ToDays;
            if (mem.TensionDay < 0) mem.TensionDay = now;
            int cooled = (int)((now - mem.TensionDay) * S.Get.TensionDecayPerDay);
            if (cooled > 0)
            {
                mem.Tension = Math.Max(0, mem.Tension - cooled);
                mem.TensionDay = now;
            }
            return mem.Tension;
        }

        public static int ChangeTension(Speaker s, int delta)
        {
            var mem = s.Memory;
            int before = Tension(mem);
            mem.Tension = Clamp(before + delta, 0, 100);
            mem.TensionDay = CampaignTime.Now.ToDays;
            return mem.Tension - before;
        }

        public static string DescribeTension(int t)
        {
            if (t < 15) return "calm";
            if (t < 40) return "uneasy — words are getting sharp";
            if (t < 60) return "heated — one more provocation and this turns ugly";
            if (t < 85) return "at breaking point — you are ready to act, not just talk";
            return "explosive — violence is a breath away";
        }

        /// <summary>Who intimidates whom: each side's strength, and whether the NPC is the player's prisoner or the other way round.</summary>
        public static string DescribeThreat(Speaker s)
        {
            try
            {
                if (!s.IsHero)
                {
                    int men = TaleWorlds.CampaignSystem.Party.MobileParty.MainParty?.MemberRoster.TotalManCount ?? 1;
                    return men > 20 ? "They are an armed leader with soldiers at their back and you are a commoner: if they threaten you, you are afraid, though guards and neighbours are near."
                                    : "They are armed and you are a commoner: a threat from them frightens you, though guards and neighbours are near.";
                }
                var h = s.Hero;
                if (h.IsPrisoner) return "You are a prisoner: you are at the mercy of your captors and cannot back any threat with force.";
                var mine = OrderSystem.PartyLedBy(h);
                var theirs = TaleWorlds.CampaignSystem.Party.MobileParty.MainParty;
                if (mine != null && theirs != null && mine.CurrentSettlement == null)
                {
                    int a = Math.Max(1, mine.MemberRoster.TotalHealthyCount), b = Math.Max(1, theirs.MemberRoster.TotalHealthyCount);
                    if (theirs.Army != null && theirs.Army.LeaderParty == theirs) b = Math.Max(b, theirs.Army.TotalHealthyMembers);
                    if (mine.Army != null) a = Math.Max(a, mine.Army.TotalHealthyMembers);
                    double ratio = (double)b / a;
                    string who = ratio >= 3 ? "they could crush you easily — their threats are real and you know it"
                               : ratio >= 1.5 ? "they are clearly stronger — a fight would probably go badly for you"
                               : ratio > 0.67 ? "you are roughly evenly matched — a fight could go either way"
                               : ratio > 0.34 ? "you are clearly stronger — their threats sound hollow"
                               : "you could crush them easily — threats from them are almost laughable";
                    return $"Here in the field you have {a} fighting men and they have {b}: {who}.";
                }
                var st = s.Settlement;
                if (st != null && st.OwnerClan == h.Clan && h.Clan != Clan.PlayerClan)
                    return "You are in your own hall, surrounded by your guards: a threat from them here is bold or foolish.";
                if (st != null && st.OwnerClan == Clan.PlayerClan && h.Clan != Clan.PlayerClan)
                    return "You are inside their walls, among their guards: you cannot back a threat with force here.";
                return "";
            }
            catch { return ""; }
        }

        // ============================================================ authority

        /// <summary>For the prompt: how much power the player has to give this NPC orders.</summary>
        public static string DescribeAuthority(Hero npc)
        {
            try
            {
                if (npc.Clan != null && npc.Clan == Clan.PlayerClan)
                    return "They are the head of your clan: when they give your party an order, you carry it out unless it is madness.";
                if (npc.MapFaction is Kingdom k && k == P.MapFaction)
                {
                    if (k.Leader == P)
                        return npc.Clan != null && npc.Clan.IsUnderMercenaryService
                            ? "They are the ruler who pays your mercenary contract: you follow reasonable military orders while the contract lasts."
                            : "They are your sovereign: you owe them military service and normally obey their orders in war, though you may argue if an order is foolish or against your honour.";
                    if (k.Leader == npc) return "They are your vassal: you command them, they do not command you. You do what they ask only if it suits you.";
                    return "They are a fellow vassal of your realm with no authority over you: helping them is a favour that depends on how much you like and trust them, and on what you gain.";
                }
                if (npc.Spouse == P) return "They are your spouse: no formal authority, but you usually stand by each other.";
                return "They have no authority over you. You do what they ask only for a good reason: friendship, trust, payment, a shared enemy or your own gain.";
            }
            catch { return ""; }
        }

        /// <summary>
        /// A secret's access level as a trust number, and whether this character may tell it to the player right now.
        /// low = sensitive matters, medium = secrets, high = well above that.
        /// </summary>
        public static string ShareRule(Speaker s, string access)
        {
            var cfg = S.Get;
            if (!cfg.EnableTrust) return $"trust needed to share it: {access}";
            EnsureTrust(s);
            int need = access == "low" ? Math.Min(cfg.TrustForSensitive, cfg.TrustForSecrets)
                     : access == "medium" ? cfg.TrustForSecrets
                     : Math.Min(100, cfg.TrustForSecrets + 25);
            return $"trust needed to share it: {need}; you may tell them now: {(s.Memory.Trust >= need ? "yes, if it comes up naturally" : "NO")}";
        }

        // ============================================================ prompt text

        public static void AppendTo(StringBuilder sys, Speaker s)
        {
            var cfg = S.Get;
            var mem = s.Memory;
            if (cfg.EnableTrust)
            {
                EnsureTrust(s);
                sys.AppendLine($"How far you trust their word (trust {mem.Trust} on a -100..100 scale, separate from liking them): {DescribeTrust(mem.Trust)}. " +
                               (mem.Trust >= cfg.TrustForSecrets
                                   ? "You trust them enough to confide sensitive things if it comes up naturally."
                                   : mem.Trust >= Math.Min(cfg.TrustForSensitive, cfg.TrustForSecrets)
                                   ? $"You trust them enough to speak of sensitive matters (plans, troop movements, intrigues, what you think of your betters) when it comes up, but NOT enough to give away real secrets (trust {cfg.TrustForSecrets}+ needed for those)."
                                   : $"That is NOT enough to confide in them: keep secrets, plans, troop movements, intrigues and anything that could hurt you or yours to yourself (you would need trust {cfg.TrustForSecrets}+). Deflect, stay vague or lie."));
            }
            if (RomancePossible(s))
            {
                EnsureRomance(s);
                var h = s.Hero;
                var line = $"Romantic feelings for them (romance {mem.Romance} on a 0..100 scale): {DescribeRomance(mem.Romance)}.";
                if (h.Spouse != null && h.Spouse != P && h.Spouse.IsAlive)
                    line += $" You are married to {h.Spouse.Name}: giving in would be adultery — a grave scandal that your honour, fear or loyalty may forbid.";
                else if (h.Spouse != P && mem.Romance < cfg.RomanceForMarriage)
                    line += $" You would not accept a marriage proposal yet (romance {cfg.RomanceForMarriage}+ needed): love has to be earned over time, not in one conversation.";
                if (mem.LastIntimacyDay >= 0)
                {
                    int ago = (int)Math.Floor(CampaignTime.Now.ToDays - mem.LastIntimacyDay);
                    line += " Last intimacy with them: " + (ago <= 0 ? "today." : ago == 1 ? "yesterday." : $"{ago} days ago.");
                }
                int initiative = (int)Math.Round((h.IsFemale ? cfg.FemaleRomanceInitiative : cfg.MaleRomanceInitiative) * 100f);
                line += $" Chance that you take the romantic initiative yourself: {Math.Max(0, Math.Min(100, initiative))}%.";
                sys.AppendLine(line);
            }
            if (s.IsHero && OrderSystem.PartyLedBy(s.Hero) != null)
            {
                var auth = DescribeAuthority(s.Hero);
                if (auth.Length > 0) sys.AppendLine("Their authority over you: " + auth);
            }
            if (cfg.EnableTension)
            {
                int t = Tension(mem);
                sys.AppendLine($"Tension between you two right now ({t} on a 0..100 scale): {DescribeTension(t)}." +
                               (t >= cfg.TensionForViolence ? " You are past the point of patience: act on it if they push again (end the talk, throw them out, or one of the violent actions below if listed)." : ""));
                var threat = DescribeThreat(s);
                if (threat.Length > 0) sys.AppendLine("Balance of force: " + threat + " Let it shape how you react to threats and how boldly you threaten: brave characters defy stronger foes, cautious ones give way.");
            }
        }

        private static int Clamp(int v, int min, int max) => Math.Max(min, Math.Min(max, v));

        // ============================================================ between characters (not with the player)

        public static string OtherWord(int t) =>
            t <= -60 ? "cannot stand them" : t <= -25 ? "distrusts and resents them" : t < -8 ? "is cool towards them" : t <= 8 ? "has no strong feeling about them"
            : t < 25 ? "thinks well of them" : t < 60 ? "trusts and likes them" : "would do almost anything for them";

        /// <summary>Something happened between two named characters. Changes what one thinks of the other, and they remember it.</summary>
        public static void TouchOther(Speaker from, Speaker to, int delta, string note)
        {
            try
            {
                var cfg = S.Get;
                if (!cfg.EnableNpcBonds || from == null || to == null || !from.IsHero || !to.IsHero || from.Hero == to.Hero) return;
                var mem = from.Memory;
                if (!mem.Others.TryGetValue(to.Hero.StringId, out var b)) mem.Others[to.Hero.StringId] = b = new OtherBond { Trust = Clamp(from.Hero.GetRelation(to.Hero), -60, 60) };
                b.Name = to.Name;
                b.Trust = Clamp(b.Trust + delta, -100, 100);
                b.Day = CampaignTime.Now.ToDays;
                if (!string.IsNullOrWhiteSpace(note))
                {
                    b.Notes.Add(note.Length > 220 ? note.Substring(0, 220) : note);
                    while (b.Notes.Count > cfg.NpcBondNotes) b.Notes.RemoveAt(0);
                }
                // Also nudges the game's relation a little. SetHeroRelation keeps it personal, because
                // ApplyRelationChangeBetweenHeroes moves the clan leaders' relation instead when they're nobles
                if (cfg.NpcBondsAffectRelation && Math.Abs(delta) >= 4)
                {
                    int now = CharacterRelationManager.GetHeroRelation(from.Hero, to.Hero);
                    CharacterRelationManager.SetHeroRelation(from.Hero, to.Hero, Clamp(now + (delta > 0 ? 1 : -1), -100, 100));
                }
                while (mem.Others.Count > cfg.NpcBondMaxPeople)
                    mem.Others.Remove(mem.Others.OrderBy(kv => kv.Value.Day).First().Key);
            }
            catch (Exception ex) { Log.Error("Bond between characters", ex); }
        }

        /// <summary>The bond as a sees it, for a and b's own conversations.</summary>
        public static string Between(Speaker a, Speaker b)
        {
            try
            {
                if (!S.Get.EnableNpcBonds || !a.IsHero || !b.IsHero) return "";
                var parts = new List<string>();
                if (a.Memory.Others.TryGetValue(b.Hero.StringId, out var ab)) parts.Add($"{a.Name} {OtherWord(ab.Trust)}" + (ab.Notes.Count > 0 ? $" (last between them: {ab.Notes[ab.Notes.Count - 1]})" : ""));
                if (b.Memory.Others.TryGetValue(a.Hero.StringId, out var ba)) parts.Add($"{b.Name} {OtherWord(ba.Trust)}");
                return parts.Count == 0 ? "" : " From their own dealings: " + string.Join("; ", parts) + ".";
            }
            catch { return ""; }
        }

        /// <summary>For talks with the player: who this NPC dealt with lately and how it went.</summary>
        public static void AppendOthers(System.Text.StringBuilder sys, Speaker s)
        {
            try
            {
                if (!S.Get.EnableNpcBonds || !s.IsHero || s.Memory.Others.Count == 0) return;
                double now = CampaignTime.Now.ToDays;
                var list = s.Memory.Others.Values.Where(b => b.Day >= 0 && !string.IsNullOrEmpty(b.Name)).OrderByDescending(b => b.Day).Take(4).ToList();
                if (list.Count == 0) return;
                sys.AppendLine("Your own dealings with other people lately (they happened; you may bring them up or act on them):");
                foreach (var b in list)
                {
                    int d = (int)(now - b.Day);
                    sys.AppendLine($"- {b.Name}: you {OtherWord(b.Trust).Replace("cannot", "cannot").Replace("distrusts and resents", "distrust and resent").Replace("is cool", "are cool").Replace("has no", "have no").Replace("thinks", "think").Replace("trusts and likes", "trust and like")}"
                                   + (b.Notes.Count > 0 ? $". {(d <= 0 ? "Today" : d == 1 ? "Yesterday" : d + " days ago")}: {b.Notes[b.Notes.Count - 1]}" : "."));
                }
            }
            catch { }
        }
    }
}
