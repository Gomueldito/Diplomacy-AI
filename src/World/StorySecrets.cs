using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DiplomacyAI.Core;
using DiplomacyAI.Dialogue;
using DiplomacyAI.Llm;
using DiplomacyAI.Prompt;
using DiplomacyAI.Settings;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;

namespace DiplomacyAI.World
{
    /// <summary>A secret born from this campaign's own story: who knows it, who it's about, and how much trust it takes to get it out of them.</summary>
    public class StorySecret
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("text")] public string Text;              // English, for prompts
        [JsonProperty("text_local")] public string TextLocal;   // player's language, for the editor
        [JsonProperty("about")] public List<string> About = new List<string>();        // hero ids
        [JsonProperty("known_by")] public List<string> KnownBy = new List<string>();   // hero ids
        [JsonProperty("access")] public string Access = "high"; // low | medium | high
        [JsonProperty("day")] public double Day;
        [JsonProperty("source")] public string Source = "origin"; // origin | event
        [JsonProperty("kingdom")] public string KingdomId;
    }

    /// <summary>
    /// Story secrets. Instead of rolling dice over prewritten secrets, the AI makes them up from the actual people of each
    /// kingdom (houses, marriages, grudges, who hates whom) and from what happens in the campaign. Each secret is about
    /// specific people, and only a few know it. They only share it with someone they trust.
    /// </summary>
    internal static class StorySecrets
    {
        private static readonly Random Rng = new Random();

        private static readonly Tpl TOrigin = new Tpl("world_data/secrets_from_story.txt",
@"You are the keeper of the hidden history of Calradia, the medieval world of Mount & Blade II: Bannerlord. Below are the real people of one realm as they stand today. Invent {count} SECRETS that could well be true of these very people: things hidden that would matter if they came out.

Rules:
- Every secret is about one or two of the NAMED people below and grows out of the data: a marriage with a wide gap in age, a house in debt, two leaders who hate each other, a rich clan under a poor crown, a child who does not resemble the father, an heir passed over, a lord far from home, a rival's sudden rise.
- Kinds of secret: a debt or a bribe, an affair or a child of doubtful blood, a betrayal planned or already sold, a crime covered up, cowardice or failure dressed as glory, a forged claim, a pact with an enemy, a sickness hidden, a vow broken.
- Never contradict the data and never state what only the world itself can decide: nobody is secretly dead, secretly a ruler, secretly of another realm, secretly at war.
- ""known_by"": the few named people who know it (the one it is about almost always knows; add a spouse, a rival who found out, a kinsman). 1 to 4 names, all from the list below.
- ""access"": how hard it is to get it out of someone who knows: low (gossip they enjoy sharing), medium (told to those they trust), high (dangerous: only to someone they would trust with their life).
- ""text"": one or two sentences in English, concrete (names, a sum, a place, a year). ""text_local"": the same in {language}.
- Spread them over different houses; at most one about the ruler.

## The realm: {kingdom}
{data}

Answer ONLY with JSON: { ""secrets"": [ { ""text"": ""..."", ""text_local"": ""..."", ""about"": [""name""], ""known_by"": [""name""], ""access"": ""low|medium|high"" } ] }");

        public static void Touch() { var _ = TOrigin.Key; }

        private static List<StorySecret> All => WorldSim.State.Secrets;

        private static string Traits(Hero h)
        {
            var t = new List<string>();
            void A(TraitObject tr, string plus, string minus) { int v = h.GetTraitLevel(tr); if (v > 0) t.Add(plus); else if (v < 0) t.Add(minus); }
            A(DefaultTraits.Honor, "honourable", "devious"); A(DefaultTraits.Mercy, "merciful", "cruel"); A(DefaultTraits.Valor, "brave", "cautious");
            A(DefaultTraits.Generosity, "generous", "greedy"); A(DefaultTraits.Calculating, "calculating", "impulsive");
            return t.Count == 0 ? "" : " (" + string.Join(", ", t) + ")";
        }

        private static string Describe(Kingdom k)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Ruler: {k.Leader.Name}, {(int)k.Leader.Age}{Traits(k.Leader)}. At war with: {string.Join(", ", WorldSim.Kingdoms.Where(o => o != k && k.IsAtWarWith(o)).Select(o => o.Name.ToString()).DefaultIfEmpty("nobody"))}.");
            foreach (var c in k.Clans.Where(c => c != null && !c.IsEliminated && c.Leader != null && c != Clan.PlayerClan).OrderByDescending(c => c.Tier).Take(9))
            {
                var l = c.Leader;
                string wealth = c.Gold < 15000 ? "short of coin" : c.Gold > 250000 ? "very rich" : "comfortable";
                int rel = l == k.Leader ? 0 : l.GetRelation(k.Leader);
                sb.Append($"- House {c.Name} (rank {c.Tier}, {wealth}, {c.Fiefs.Count} holding(s)){(c == k.RulingClan ? " — the ruling house" : rel <= -20 ? " — on bad terms with the crown" : rel >= 30 ? " — close to the crown" : "")}: ");
                var people = c.Heroes.Where(h => h.IsAlive && !h.IsChild).OrderByDescending(h => h == l).ThenByDescending(h => h.Age).Take(6)
                    .Select(h => $"{h.Name} ({(h.IsFemale ? "woman" : "man")}, {(int)h.Age}{(h == l ? ", head of the house" : "")}{(h.Spouse != null ? $", married to {h.Spouse.Name}" : ", unmarried")}{(h.IsPrisoner ? ", held prisoner" : "")}){Traits(h)}");
                sb.AppendLine(string.Join("; ", people) + ".");
            }
            var leaders = k.Clans.Where(c => c != null && !c.IsEliminated && c.Leader != null && c != Clan.PlayerClan).Select(c => c.Leader).ToList();
            var ties = new List<string>();
            for (int i = 0; i < leaders.Count; i++)
                for (int j = i + 1; j < leaders.Count; j++)
                {
                    int r = leaders[i].GetRelation(leaders[j]);
                    if (r <= -25) ties.Add($"{leaders[i].Name} and {leaders[j].Name} hate each other");
                    else if (r >= 40) ties.Add($"{leaders[i].Name} and {leaders[j].Name} are close friends");
                }
            if (ties.Count > 0) sb.AppendLine("Between the heads of houses: " + string.Join("; ", ties.Take(8)) + ".");
            return sb.ToString().TrimEnd();
        }

        private static Hero FindHero(string name, Kingdom prefer)
        {
            string n = WorldSim.Norm(name);
            if (n.Length < 2) return null;
            var pool = Hero.AllAliveHeroes.Where(h => h != null && h != Hero.MainHero && WorldSim.Norm(h.Name.ToString()) == n).ToList();
            if (pool.Count == 0) pool = Hero.AllAliveHeroes.Where(h => h != null && h != Hero.MainHero && WorldSim.Norm(h.Name.ToString()).StartsWith(n)).ToList();
            return pool.FirstOrDefault(h => prefer != null && h.MapFaction == prefer) ?? pool.FirstOrDefault();
        }

        /// <summary>Stores a secret returned by the AI, either an origin secret or one born from an event.</summary>
        public static StorySecret Add(JObject x, Kingdom k, string source)
        {
            try
            {
                var cfg = S.Get;
                string text = WorldSim.Clean((string)x["text"], 400);
                if (text.Length < 15) return null;
                var s = new StorySecret
                {
                    Id = WorldSim.NewId("sec"), Text = text, TextLocal = WorldSim.Clean((string)x["text_local"], 400), Day = CampaignTime.Now.ToDays, Source = source, KingdomId = k?.StringId,
                    Access = new[] { "low", "medium", "high" }.Contains(((string)x["access"] ?? "").Trim().ToLowerInvariant()) ? ((string)x["access"]).Trim().ToLowerInvariant() : "high",
                };
                foreach (var n in (x["about"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>()) { var h = FindHero(n, k); if (h != null && !s.About.Contains(h.StringId)) s.About.Add(h.StringId); }
                foreach (var n in (x["known_by"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>()) { var h = FindHero(n, k); if (h != null && !s.KnownBy.Contains(h.StringId)) s.KnownBy.Add(h.StringId); }
                // The people it's about know it, and sometimes their spouse does too
                foreach (var id in s.About.ToList())
                {
                    if (!s.KnownBy.Contains(id)) s.KnownBy.Add(id);
                    var sp = Hero.Find(id)?.Spouse;
                    if (sp != null && sp != Hero.MainHero && !s.KnownBy.Contains(sp.StringId) && Rng.Next(100) < 40) s.KnownBy.Add(sp.StringId);
                }
                if (s.KnownBy.Count == 0) return null;      // a secret nobody knows is useless
                All.Add(s);
                while (All.Count > cfg.StorySecretsMax) All.RemoveAt(0);
                Log.Info($"[secrets] new ({source}, {s.Access}): {text} — known by: {string.Join(", ", s.KnownBy.Select(id => Hero.Find(id)?.Name?.ToString() ?? id))}");
                return s;
            }
            catch (Exception ex) { Log.Error("Save secret", ex); return null; }
        }

        /// <summary>A secret born of something that happened (a child's true father, say), with its people given directly.</summary>
        public static StorySecret AddEvent(string text, string textLocal, IEnumerable<Hero> about, IEnumerable<Hero> knownBy, string access = "high")
        {
            try
            {
                text = WorldSim.Clean(text, 400);
                if (text.Length < 15) return null;
                var s = new StorySecret { Id = WorldSim.NewId("sec"), Text = text, TextLocal = WorldSim.Clean(textLocal ?? "", 400), Day = CampaignTime.Now.ToDays, Source = "event", Access = access ?? "high" };
                foreach (var h in about ?? Enumerable.Empty<Hero>()) if (h != null && !s.About.Contains(h.StringId)) s.About.Add(h.StringId);
                foreach (var h in knownBy ?? Enumerable.Empty<Hero>()) if (h != null && h != Hero.MainHero && !s.KnownBy.Contains(h.StringId)) s.KnownBy.Add(h.StringId);
                if (s.KnownBy.Count == 0) return null;
                All.Add(s);
                while (All.Count > S.Get.StorySecretsMax) All.RemoveAt(0);
                Log.Info($"[secrets] new (event): {text}");
                return s;
            }
            catch (Exception ex) { Log.Error("Save event secret", ex); return null; }
        }

        /// <summary>These people learn the secret too; it stays a secret. -1 if it is no longer kept, else how many learned it.</summary>
        public static int Tell(string id, IEnumerable<Hero> who)
        {
            var s = All.FirstOrDefault(x => x.Id == id);
            if (s == null) return -1;
            int n = 0;
            foreach (var h in who ?? Enumerable.Empty<Hero>()) if (h != null && h != Hero.MainHero && !s.KnownBy.Contains(h.StringId)) { s.KnownBy.Add(h.StringId); n++; }
            return n;
        }

        /// <summary>The secret is forgotten by everyone.</summary>
        public static bool Remove(string id) => All.RemoveAll(x => x.Id == id) > 0;

        /// <summary>The secret has come out: everyone it names may now speak of it, and these people know it too.</summary>
        public static void Reveal(string id, IEnumerable<Hero> nowKnownBy)
        {
            try
            {
                var s = All.FirstOrDefault(x => x.Id == id);
                if (s == null) return;
                foreach (var h in nowKnownBy ?? Enumerable.Empty<Hero>()) if (h != null && h != Hero.MainHero && !s.KnownBy.Contains(h.StringId)) s.KnownBy.Add(h.StringId);
                s.Access = "low";
            }
            catch { }
        }

        /// <summary>One kingdom per in-game day until all are done, so the cost is spread out and there's no stall at the start.</summary>
        public static void OnDailyTick()
        {
            try
            {
                var cfg = S.Get;
                if (!cfg.StorySecrets || Campaign.Current == null || !WorldSim.CanCall) return;
                var k = WorldSim.Kingdoms.FirstOrDefault(x => !WorldSim.State.SecretKingdoms.Contains(x.StringId) && !WorldSim.IsReserved("secrets:" + x.StringId) && x.Clans.Count(c => !c.IsEliminated) >= 2);
                if (k == null) return;
                // The kingdom is only marked done once its secrets arrive. If the call fails, it's retried another day.
                string prompt = TOrigin.Format("count", cfg.StorySecretsPerKingdom, "language", cfg.Language, "kingdom", k.Name, "data", Describe(k));
                WorldSim.Ask($"secretos de {k.Name}", new List<ChatMessage> { new ChatMessage("user", prompt) }, 300 + cfg.StorySecretsPerKingdom * 220, j =>
                {
                    int n = 0;
                    if (j["secrets"] is JArray arr) foreach (var x in arr.OfType<JObject>().Take(cfg.StorySecretsPerKingdom + 1)) if (Add(x, k, "origin") != null) n++;
                    Log.Info($"[secrets] {k.Name}: {n} secret(s) born among their people");
                    if (n > 0 && !WorldSim.State.SecretKingdoms.Contains(k.StringId)) { WorldSim.State.SecretKingdoms.Add(k.StringId); Memory.SaveFiles.Flush(); }
                }, key: "secrets:" + k.StringId);
            }
            catch (Exception ex) { Log.Error("Secrets by story", ex); }
        }

        /// <summary>Secrets this character knows, for their prompt. Their own secrets are flagged as such.</summary>
        public static List<string> For(Speaker s)
        {
            var list = new List<string>();
            try
            {
                if (!S.Get.StorySecrets || !s.IsHero) return list;
                string id = s.Hero.StringId;
                foreach (var x in All.Where(x => x.KnownBy.Contains(id)).OrderByDescending(x => x.Day).Take(S.Get.StorySecretsInPrompt))
                    list.Add($"{x.Text} ({(x.About.Contains(id) ? "this is YOUR OWN secret: you guard it and would deny it" : "you know this about others")}; {Dialogue.Bonds.ShareRule(s, x.Access)})");
            }
            catch { }
            return list;
        }
    }
}
