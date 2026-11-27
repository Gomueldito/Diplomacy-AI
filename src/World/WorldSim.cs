using System;
using System.Collections.Concurrent;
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
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace DiplomacyAI.World
{
    // ===================================================================== data

    public class EconomicEffect
    {
        [JsonProperty("settlement")] public string SettlementId;
        [JsonProperty("prosperity")] public float ProsperityPerDay;
        [JsonProperty("food")] public float FoodPerDay;
        [JsonProperty("security")] public float SecurityPerDay;
        [JsonProperty("loyalty")] public float LoyaltyPerDay;
        [JsonProperty("until")] public double UntilDay;
        [JsonProperty("reason")] public string Reason = "";
        [JsonProperty("event")] public string EventId;
        // Effect on a whole clan (its name stained or rising): its income goes up or down by this percent
        [JsonProperty("clan")] public string ClanId;
        [JsonProperty("income")] public float IncomePercent;
        // Market prices at that place go up or down by this percent while it lasts (shortage, fear, plenty)
        [JsonProperty("prices")] public float PricePercent;
        /// <summary>Which goods the price change touches: food, goods, weapons, armor, horses. Empty = everything.</summary>
        [JsonProperty("price_of", NullValueHandling = NullValueHandling.Ignore)] public string PriceCategory;
        /// <summary>Several price changes at once, by our group or by the game's item category id (grain, wine, iron...), in percent.</summary>
        [JsonProperty("price_list", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, float> PriceByCategory;
        /// <summary>The place's tax income goes up or down by this percent while it lasts (trade dried up, a fair, a tax revolt).</summary>
        [JsonProperty("tax", DefaultValueHandling = DefaultValueHandling.Ignore)] public float TaxPercent;
        /// <summary>Set when the effect fell on every town of a realm at once (its id), so the news can say "in the towns of X".</summary>
        [JsonProperty("realm", NullValueHandling = NullValueHandling.Ignore)] public string ScopeKingdom;
    }

    public class WorldEvent
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("day")] public double Day;
        [JsonProperty("type")] public string Type = "news";            // political | military | economic | social | mysterious | news
        [JsonProperty("title")] public string Title = "";             // player's language
        [JsonProperty("text")] public string Text = "";               // player's language
        [JsonProperty("summary")] public string SummaryEn = "";       // English, for prompts
        [JsonProperty("imp")] public int Importance = 2;
        [JsonProperty("kingdoms")] public List<string> Kingdoms = new List<string>();
        [JsonProperty("settlements")] public List<string> Settlements = new List<string>();
        /// <summary>Daily chance (0-100) that each kingdom's ruler speaks out about this.</summary>
        [JsonProperty("engagement")] public Dictionary<string, int> Engagement = new Dictionary<string, int>();
        [JsonProperty("source")] public string Source = "world";      // world | statement | player
        /// <summary>Earlier stages of the same story, oldest first: "day|what was told then" in English.</summary>
        [JsonProperty("history", NullValueHandling = NullValueHandling.Ignore)] public List<string> History;
        /// <summary>For a next chapter: what in the world moved the story on, in English.</summary>
        [JsonProperty("why_now", NullValueHandling = NullValueHandling.Ignore)] public string UpdateReason;
        /// <summary>Which chapter of its story this is (1 or 0 = the first).</summary>
        [JsonProperty("chapter", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Chapter;
    }

    /// <summary>A ruler whose turn it is to speak, about an event or because a proposal is waiting for them.</summary>
    public class QueuedStatement
    {
        [JsonProperty("kingdom")] public string KingdomId;
        [JsonProperty("event")] public string EventId;       // null: answers proposals
        [JsonProperty("due")] public double DueHour;          // campaign hour from which they speak
        /// <summary>"wars": nothing called them, their realm is worn by its wars and they decide about them.</summary>
        [JsonProperty("why", NullValueHandling = NullValueHandling.Ignore)] public string Why;
    }

    public class RulerStatement
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("day")] public double Day;
        [JsonProperty("kingdom")] public string KingdomId;
        [JsonProperty("ruler")] public string RulerName;
        [JsonProperty("text")] public string Text = "";
        [JsonProperty("summary")] public string SummaryEn = "";
        [JsonProperty("results")] public List<string> Results = new List<string>();
        /// <summary>Kind of each result, same order (war, peace, alliance...). Missing on older saves.</summary>
        [JsonProperty("kinds", NullValueHandling = NullValueHandling.Ignore)] public List<string> ResultKinds;
        [JsonProperty("imp")] public int Importance = 2;
    }

    /// <summary>A proposal or demand from one kingdom to another, waiting for an answer.</summary>
    public class Proposal
    {
        [JsonProperty("id")] public string Id;
        /// <summary>peace | alliance | trade | tribute | reparations | territory</summary>
        [JsonProperty("type")] public string Type;
        [JsonProperty("from")] public string From;
        [JsonProperty("to")] public string To;
        [JsonProperty("day")] public double Day;
        [JsonProperty("expires")] public double ExpiresDay;
        [JsonProperty("daily")] public int DailyTribute;       // paid by "to" to "from"
        [JsonProperty("days")] public int TributeDays;
        [JsonProperty("amount")] public int Reparations;       // paid by "to" to "from"
        [JsonProperty("settlement")] public string SettlementId;   // given up by "to" to "from"
        [JsonProperty("years")] public int TradeYears;
        // Peace only: what "from" offers to give "to". The fields above stay what "from" demands of "to".
        [JsonProperty("offer_daily", DefaultValueHandling = DefaultValueHandling.Ignore)] public int OfferDailyTribute;      // paid by "from" to "to"
        [JsonProperty("offer_days", DefaultValueHandling = DefaultValueHandling.Ignore)] public int OfferTributeDays;
        [JsonProperty("offer_amount", DefaultValueHandling = DefaultValueHandling.Ignore)] public int OfferReparations;      // paid by "from" to "to"
        [JsonProperty("offer_settlement", DefaultValueHandling = DefaultValueHandling.Ignore)] public string OfferSettlementId;   // given up by "from" to "to"
        /// <summary>
        /// The settlement demanded (or offered) was its giver's last town or castle when the peace was proposed, and
        /// the terms said so. Without this a realm's last one is never handed over.
        /// </summary>
        [JsonProperty("last", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool SettlementLast;
        [JsonProperty("offer_last", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool OfferSettlementLast;
        /// <summary>A peace that took the place of the one its recipient had proposed: they are told theirs is off the table.</summary>
        [JsonProperty("counter", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Counter;
        /// <summary>Already shown to the player (when it's aimed at their kingdom).</summary>
        [JsonProperty("notified")] public bool Notified;
        /// <summary>Its recipient has had a turn to answer it. One that runs out without that was never refused.</summary>
        [JsonProperty("seen", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Seen;
        /// <summary>A peace with terms whose recipient asked for a plain one: they are told the terms stand.</summary>
        [JsonProperty("wanted_plain", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool WantedPlain;
        /// <summary>
        /// Ransom and exchange of captive lords. Ransom: "from" frees this many lords of "to" (0 = all it holds) and "to"
        /// pays Reparations. Exchange: each side frees this many of the other's (0 = all).
        /// </summary>
        [JsonProperty("prisoners", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Prisoners;
        /// <summary>The captives a ransom names, by hero id: they go free first.</summary>
        [JsonProperty("prisoner_ids", NullValueHandling = NullValueHandling.Ignore)] public List<string> PrisonerIds;
    }

    public class Tribute
    {
        [JsonProperty("payer")] public string Payer;
        [JsonProperty("receiver")] public string Receiver;
        [JsonProperty("daily")] public int Daily;
        [JsonProperty("until")] public double UntilDay;
        [JsonProperty("total")] public int TotalPaid;
        /// <summary>Days in a row the payer could not pay the day in full.</summary>
        [JsonProperty("unpaid", DefaultValueHandling = DefaultValueHandling.Ignore)] public int UnpaidDays;
    }

    /// <summary>All world simulation state. Stored in diplomacyai_world.json and in the in-save copy.</summary>
    /// <summary>A kingdom that broke a truce: against whom, when, and until when the others shun it.</summary>
    public class Pariah
    {
        [JsonProperty("victim")] public string VictimId;
        [JsonProperty("day")] public double Day;
        [JsonProperty("until")] public double Until;
    }

    public class WorldState
    {
        [JsonProperty("events")] public List<WorldEvent> Events = new List<WorldEvent>();
        [JsonProperty("statements")] public List<RulerStatement> Statements = new List<RulerStatement>();
        [JsonProperty("proposals")] public List<Proposal> Proposals = new List<Proposal>();
        [JsonProperty("tributes")] public List<Tribute> Tributes = new List<Tribute>();
        [JsonProperty("effects")] public List<EconomicEffect> Effects = new List<EconomicEffect>();
        /// <summary>Lessons the player saved after flagging a mistake of the AI, oldest first, in English.</summary>
        [JsonProperty("lessons")] public List<string> Lessons = new List<string>();
        /// <summary>Schemes under way, and recently ended ones for a while.</summary>
        [JsonProperty("plots")] public List<Plot> Plots = new List<Plot>();
        [JsonProperty("next_plot_day")] public double NextPlotDay;
        /// <summary>Children conceived out of wedlock: the true parents and what became of them.</summary>
        [JsonProperty("bastards")] public List<Bastard> Bastards = new List<Bastard>();
        /// <summary>Those who live with the player as concubines.</summary>
        [JsonProperty("concubines")] public List<Concubine> Concubines = new List<Concubine>();
        /// <summary>Day until which paid hospital prevention lasts (your men get sick much less).</summary>
        [JsonProperty("prevention_until")] public double PreventionUntilDay = -1;
        /// <summary>Secrets born from this campaign's story, and the kingdoms whose origin secrets are already written.</summary>
        [JsonProperty("secrets")] public List<StorySecret> Secrets = new List<StorySecret>();
        [JsonProperty("secret_kingdoms")] public List<string> SecretKingdoms = new List<string>();
        /// <summary>Written in the editor: who the player's character is taken for, and their family. Goes to those who know who the player is.</summary>
        [JsonProperty("player_description")] public string PlayerDescription = "";
        [JsonProperty("player_family")] public string PlayerFamily = "";
        /// <summary>Characters starred in the editor's NPC list.</summary>
        [JsonProperty("editor_favorites")] public List<string> EditorFavorites = new List<string>();
        /// <summary>Arenas you already trained at (settlement id -> campaign hour).</summary>
        [JsonProperty("arena_last")] public Dictionary<string, double> ArenaLastAt = new Dictionary<string, double>();
        /// <summary>Current dungeon sentence: where, and until which day.</summary>
        [JsonProperty("jail_in")] public string JailSettlementId;
        [JsonProperty("jail_until")] public double JailReleaseDay = -1;
        /// <summary>The trial in course (Dialogue/Verdict.cs): judge, days of the term, escape attempts used in this imprisonment, what the case was, and a dungeon menu still to show.</summary>
        [JsonProperty("jail_judge", NullValueHandling = NullValueHandling.Ignore)] public string JailJudgeId;
        [JsonProperty("jail_days", DefaultValueHandling = DefaultValueHandling.Ignore)] public int JailDays;
        [JsonProperty("jail_tries", DefaultValueHandling = DefaultValueHandling.Ignore)] public int JailEscapeTries;
        [JsonProperty("jail_case", NullValueHandling = NullValueHandling.Ignore)] public string JailCase;
        [JsonProperty("jail_standing", NullValueHandling = NullValueHandling.Ignore)] public string JailStanding;
        [JsonProperty("jail_crime", NullValueHandling = NullValueHandling.Ignore)] public string JailCrime;
        [JsonProperty("jail_menu", NullValueHandling = NullValueHandling.Ignore)] public string JailMenu;
        /// <summary>Last day a hostile lord caught the player and spoke first: the wait before the next one is shared by all of them.</summary>
        [JsonProperty("hostile_initiative_day")] public double LastHostileInitiativeDay = -1;
        [JsonProperty("uniques")] public List<string> UniqueIds = new List<string>();
        /// <summary>Townsfolk the player has talked to: their memory and the face they keep (World/ResidentFaces.cs).</summary>
        [JsonProperty("residents")] public List<Memory.HeroMemory> Residents = new List<Memory.HeroMemory>();
        /// <summary>Events that weigh on someone's (or a kingdom's) mood for a few days, and who killed whom.</summary>
        [JsonProperty("mood_events")] public List<MoodEvent> MoodEvents = new List<MoodEvent>();
        [JsonProperty("recent_kills")] public List<KillRecord> RecentKills = new List<KillRecord>();
        /// <summary>Everyone the player has executed or killed with their own hand, and whether the game's own log was already read for the older ones.</summary>
        [JsonProperty("executions")] public List<ExecutionRecord> Executions = new List<ExecutionRecord>();
        [JsonProperty("executions_seeded")] public bool ExecutionsSeeded;
        /// <summary>Day each current pregnancy was conceived (the mother takes a few days to find out).</summary>
        [JsonProperty("conceived")] public Dictionary<string, double> Conceived = new Dictionary<string, double>();
        /// <summary>Last day a chat changed war or peace between two kingdoms ("a|b").</summary>
        [JsonProperty("war_peace_day")] public Dictionary<string, double> WarPeaceDay = new Dictionary<string, double>();
        /// <summary>Recent rulers of each kingdom and recent owners of each town or castle.</summary>
        [JsonProperty("rulers")] public Dictionary<string, List<TenureRecord>> Rulers = new Dictionary<string, List<TenureRecord>>();
        [JsonProperty("owners")] public Dictionary<string, List<TenureRecord>> Owners = new Dictionary<string, List<TenureRecord>>();
        [JsonProperty("next_unique_day")] public double NextUniqueDay = -1;
        [JsonProperty("fatigue")] public Dictionary<string, float> WarFatigue = new Dictionary<string, float>();
        [JsonProperty("taxes")] public Dictionary<string, int> KingdomTaxPercent = new Dictionary<string, int>();
        /// <summary>The voice each character speaks with, "F:name" or "M:name", by their voice key. Given once and kept.</summary>
        [JsonProperty("tts_voices")] public Dictionary<string, string> Voices = new Dictionary<string, string>();
        /// <summary>Which places the realm's rate covers (all, towns, castles, villages). Missing: towns and castles, as before scopes.</summary>
        [JsonProperty("tax_scope")] public Dictionary<string, string> KingdomTaxScope = new Dictionary<string, string>();
        /// <summary>Rates set for one place alone, key "kingdom|settlement". They win over the realm's rate while the realm holds the place.</summary>
        [JsonProperty("tax_places")] public Dictionary<string, int> SettlementTaxPercent = new Dictionary<string, int>();
        /// <summary>A ruler's stance toward another kingdom: "a|b" -> -100..100.</summary>
        [JsonProperty("stance")] public Dictionary<string, int> Stance = new Dictionary<string, int>();
        [JsonProperty("outbreaks")] public List<Outbreak> Outbreaks = new List<Outbreak>();
        /// <summary>Quarantines of a settlement, with or without a disease in it (settlement id -> day it ends; -1 = until lifted).</summary>
        [JsonProperty("quarantines")] public Dictionary<string, double> Quarantines = new Dictionary<string, double>();
        /// <summary>Heroes and parties that are ill right now, and who is immune to what until which day ("hero|disease").</summary>
        [JsonProperty("sick")] public List<Sickness> Sick = new List<Sickness>();
        [JsonProperty("sick_immune")] public Dictionary<string, double> SickImmune = new Dictionary<string, double>();
        /// <summary>Garrisons and militias down with the outbreak of their settlement.</summary>
        [JsonProperty("sick_forces")] public List<ForceSickness> SickForces = new List<ForceSickness>();
        /// <summary>Treatment a clan still owes the physicians (clan id -> gold). Charged with the next daily finances.</summary>
        [JsonProperty("treatment_debt")] public Dictionary<string, int> TreatmentDebt = new Dictionary<string, int>();
        /// <summary>Heroes killed by a disease (hero id -> which and when), for the texts of their death.</summary>
        [JsonProperty("disease_deaths")] public Dictionary<string, DiseaseDeath> DiseaseDeaths = new Dictionary<string, DiseaseDeath>();
        /// <summary>Herbs the player's party took against contagion: until which day, and how much they cut it (0..1).</summary>
        [JsonProperty("herb_guard_until")] public double HerbGuardUntilDay = -1;
        [JsonProperty("herb_guard")] public float HerbGuard;
        [JsonProperty("banished")] public List<Banishment> Banished = new List<Banishment>();
        [JsonProperty("courtships")] public List<Courtship> Courtships = new List<Courtship>();
        [JsonProperty("statement_queue")] public List<QueuedStatement> StatementQueue = new List<QueuedStatement>();
        [JsonProperty("last_outbreak_day")] public double LastOutbreakDay = -1;
        [JsonProperty("laws")] public List<KingdomLaw> Laws = new List<KingdomLaw>();
        [JsonProperty("last_event_day")] public double LastEventGenerationDay = -1;
        [JsonProperty("next_event_day")] public double NextEventGenerationDay = -1;
        [JsonProperty("last_reactive_hour")] public double LastReactiveHour = -1;
        [JsonProperty("last_statement_day")] public Dictionary<string, double> LastStatementDay = new Dictionary<string, double>();
        /// <summary>Last day any AI ruler spoke, for the world-wide gap between statements.</summary>
        [JsonProperty("last_statement_any")] public double LastStatementAnyDay = -1;
        /// <summary>Day each kingdom was first seen. -1 = it was already there when the mod first looked: an old realm, not a new one.</summary>
        [JsonProperty("kingdom_seen")] public Dictionary<string, double> KingdomSeenDay = new Dictionary<string, double>();
        /// <summary>Day each alliance in force began ("a|b"). The game only keeps when it runs out.</summary>
        [JsonProperty("alliance_since")] public Dictionary<string, double> AllianceSince = new Dictionary<string, double>();
        /// <summary>Last day a town or castle changed hands between two kingdoms ("a|b"), to tell a stalemate.</summary>
        [JsonProperty("last_capture")] public Dictionary<string, double> WarLastCapture = new Dictionary<string, double>();
        /// <summary>Day a proposal between two kingdoms was last refused or left unanswered ("type|a|b").</summary>
        [JsonProperty("refused")] public Dictionary<string, double> Refused = new Dictionary<string, double>();
        /// <summary>Day we first saw a war whose start date the game does not have ("a|b").</summary>
        [JsonProperty("war_seen")] public Dictionary<string, double> WarSeenDay = new Dictionary<string, double>();
        /// <summary>Day until which neither may declare war on the other after a peace forced by exhaustion ("a|b").</summary>
        [JsonProperty("forced_truce")] public Dictionary<string, double> ForcedTruceUntil = new Dictionary<string, double>();
        /// <summary>Kingdoms that broke a truce, shunned by the other crowns for a while.</summary>
        [JsonProperty("pariahs")] public Dictionary<string, Pariah> Pariahs = new Dictionary<string, Pariah>();
        /// <summary>Per kingdom id: what its AI ruler is told on his next turn about a peace that could not be signed (English).</summary>
        [JsonProperty("peace_notes")] public Dictionary<string, List<string>> PeaceNotes = new Dictionary<string, List<string>>();
        /// <summary>Men each open war has cost its two sides ("a|b"), in all and day by day for the last few days (World/WarTolls.cs).</summary>
        [JsonProperty("war_tolls")] public Dictionary<string, WarToll> WarTolls = new Dictionary<string, WarToll>();
        /// <summary>Strength of each kingdom on each of the last few days.</summary>
        [JsonProperty("strength_log")] public Dictionary<string, List<DayValue>> StrengthLog = new Dictionary<string, List<DayValue>>();
        /// <summary>Lords held by a kingdom at war with their own (hero id), and the weariness given back when they go free.</summary>
        [JsonProperty("captive_tolls")] public Dictionary<string, CaptiveToll> CaptiveTolls = new Dictionary<string, CaptiveToll>();
        /// <summary>Nobles taken together, watched until they have been held two weeks: only then does the world react (World/NewsTracker.cs).</summary>
        [JsonProperty("captive_watch")] public List<CaptiveWatch> CaptiveWatch = new List<CaptiveWatch>();
        /// <summary>Characters the player asked to stop writing (hero id -> day): no letters from them until the player talks to them or writes first (Letters/LetterSystem.cs).</summary>
        [JsonProperty("letters_muted")] public Dictionary<string, double> LettersMuted = new Dictionary<string, double>();
        /// <summary>Characters told not to come and ask for a word, by hero id, with the day. Lifted when the player talks to them.</summary>
        [JsonProperty("approach_muted")] public Dictionary<string, double> ApproachMuted = new Dictionary<string, double>();
        /// <summary>Characters the player has marked as open to romance with them, kin included (hero ids).</summary>
        [JsonProperty("romance_forced")] public List<string> RomanceForced = new List<string>();
        /// <summary>Characters whose answer to a letter of the player is on its way. That answer still arrives if they were muted meanwhile.</summary>
        [JsonProperty("letters_replying")] public List<string> LettersReplying = new List<string>();
        /// <summary>Those whose messenger could not find the player in captivity: they do not write again until the player is free.</summary>
        [JsonProperty("letters_lost")] public List<string> LettersLost = new List<string>();
        /// <summary>Hospitals and infirmaries by settlement id: level, building progress, place in the lists and herbs (DiseasesStock.cs).</summary>
        [JsonProperty("hospitals")] public Dictionary<string, HospitalRecord> Hospitals = new Dictionary<string, HospitalRecord>();
        /// <summary>Diseases that are over, for the record (the last thousand).</summary>
        [JsonProperty("sick_history")] public List<SicknessRecord> SickHistory = new List<SicknessRecord>();
        /// <summary>The land's chronicle: the great events of this campaign.</summary>
        [JsonProperty("annals")] public List<AnnalEntry> Annals = new List<AnnalEntry>();
    }

    // ===================================================================== engine

    /// <summary>
    /// The living world: AI-generated events with real effects on settlements, war fatigue, tributes and taxes.
    /// Ruler diplomacy lives in Diplomacy.cs.
    /// </summary>
    internal static class WorldSim
    {
        public static WorldState State = new WorldState();

        private static readonly Random Rng = new Random();
        private static readonly ConcurrentQueue<Action> Pending = new ConcurrentQueue<Action>();
        private static volatile bool _busy;
        private static DateTime _lastCall = DateTime.MinValue;

        /// <summary>A world request waiting its turn (in-memory queue, not saved).</summary>
        private class WorldRequest
        {
            public string What, Key, Camp;
            public List<ChatMessage> Messages;
            public int MaxTokens, Session, Attempts;
            public Action<JObject> Apply;
            public Action Failed;
            public bool Important;
        }
        private static readonly List<WorldRequest> Queue = new List<WorldRequest>();
        /// <summary>Keys queued, in flight or waiting to be applied, so the same thing isn't asked for twice.</summary>
        private static readonly HashSet<string> Reserved = new HashSet<string>();
        private const int MaxQueued = 8;
        private static int _reactRetries;

        public static bool Enabled => S.Get.EnableWorldEvents;
        private static string Lang => S.Get.Language;

        public static IEnumerable<Kingdom> Kingdoms => Campaign.Current.Kingdoms.Where(k => k != null && !k.IsEliminated && k.Leader != null);
        public static Kingdom FindKingdom(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return null;
            string n = Norm(idOrName);
            return Kingdoms.FirstOrDefault(k => k.StringId == idOrName) ?? Kingdoms.FirstOrDefault(k => Norm(k.StringId) == n || Norm(k.Name.ToString()) == n)
                   ?? Kingdoms.FirstOrDefault(k => Norm(k.Name.ToString()).Contains(n) || n.Contains(Norm(k.Name.ToString())));
        }
        public static string Norm(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        public static string NewId(string prefix) => prefix + Rng.Next(100000, 999999);
        public static void Say(string msg, Color c) => InformationManager.DisplayMessage(new InformationMessage(msg, c));

        // ============================================================ background AI calls

        /// <summary>Safe to change the world now (on the map, no mission or conversation).</summary>
        public static bool OnMap()
        {
            try
            {
                return Campaign.Current != null && Mission.Current == null && !ChatSession.IsBusy
                       && Campaign.Current.ConversationManager?.IsConversationInProgress != true
                       && GameStateManager.Current?.ActiveState is MapState;
            }
            catch { return false; }
        }

        private static int _session;
        /// <summary>Changes every time a campaign is loaded, created or imported. Anyone calling the AI stores it and checks it when the reply comes back.</summary>
        public static int Session => _session;

        /// <summary>
        /// New or loaded campaign: nothing left half done in the previous one (events to react to, queued replies,
        /// fights, arrests, pending deaths) can leak into this one.
        /// </summary>
        public static void ResetSession()
        {
            _session++;
            for (int i = 0; i < ModelDay.Length; i++) ModelDay[i] = -1;
            lock (Triggers) { Triggers.Clear(); Talks.Clear(); }
            _urgent = false;
            _reactRetries = 0;
            while (Pending.TryDequeue(out _)) { }
            lock (Queue) { Queue.Clear(); Reserved.Clear(); }
            try { Dialogue.Combat.ResetSession(); } catch { }
            try { Annals.ResetSession(); } catch { }
            try { CharacterCapture.ResetSession(); } catch { }
            try { Dialogue.SceneActions.ResetSession(); } catch { }
            try { Dialogue.SceneMatters.ResetSession(); } catch { }
            try { DiplomacyAI.Voice.Speech.ResetSession(); } catch { }
            try { DiplomacyAI.Voice.Listen.ResetSession(); } catch { }
            try { Dialogue.NpcActions.ResetSession(); } catch { }
            try { Scenes.MapTalk.ResetSession(); } catch { }
            try { Scenes.DeckTalk.ResetSession(); } catch { }
            try { PartyRepair.ResetSession(); } catch { }
            try { Dialogue.Doors.ResetSession(); } catch { }
            try { RpInventory.ResetSession(); } catch { }
            try { Letters.LetterSystem.ResetSession(); } catch { }
            try { Dialogue.Verdict.ResetSession(); } catch { }
            try { Dialogue.Initiative.ResetSession(); } catch { }
            try { SceneImages.ResetSession(); } catch { }
            try { DiplomacyAI.Llm.LlmClient.ResetSession(); } catch { }
            try { SceneVideos.ResetSession(); } catch { }
            try { Dialogue.TalkMusic.ResetSession(); } catch { }
            try { NewsStore.ResetSession(); } catch { }
            try { Laws.Invalidate(); } catch { }
            try { Diplomacy.ResetSession(); } catch { }
            try { WarTolls.ResetSession(); } catch { }
            Log.Info("[world] session state cleared (new or loaded game)");
        }

        /// <summary>Nothing in flight and the minimum gap between calls has passed.</summary>
        private static bool Ready => !_busy && (DateTime.UtcNow - _lastCall).TotalSeconds >= S.Get.WorldAiMinSecondsBetweenCalls;

        /// <summary>For optional calls (event batches, secrets, characters): only when nothing is in flight or queued.</summary>
        public static bool CanCall { get { lock (Queue) return Ready && Queue.Count == 0; } }

        public static bool IsReserved(string key) { if (key == null) return false; lock (Queue) return Reserved.Contains(key); }

        /// <summary>
        /// Sends a world request. The result is applied when the player is on the map. If another one is running it waits in
        /// the queue (capped: when full, the oldest non-important one is dropped). With a key, the same thing is never asked twice.
        /// The caller must consume its schedule inside <paramref name="apply"/>, not before. Returns false if already requested.
        /// </summary>
        public static bool Ask(string what, List<ChatMessage> messages, int maxTokens, Action<JObject> apply, string key = null, Action failed = null, bool important = false)
        {
            var r = new WorldRequest
            {
                What = what, Key = key, Messages = messages, MaxTokens = maxTokens, Apply = apply, Failed = failed, Important = important,
                Session = _session, Camp = Campaign.Current?.UniqueGameId,      // the reply only counts for the campaign that asked
            };
            WorldRequest dropped = null;
            lock (Queue)
            {
                if (key != null && !Reserved.Add(key)) { Log.Info($"[world] {what}: already requested"); return false; }
                if (Ready && Queue.Count == 0) { Launch(r); return true; }
                Queue.Add(r);
                Log.Info($"[world] {what}: queued ({Queue.Count})");
                if (Queue.Count > MaxQueued)
                {
                    dropped = Queue.FirstOrDefault(x => !x.Important) ?? Queue[0];
                    Queue.Remove(dropped);
                    if (dropped.Key != null) Reserved.Remove(dropped.Key);
                }
            }
            if (dropped != null)
            {
                Log.Warn($"[world] queue full: dropping «{dropped.What}»");
                try { dropped.Failed?.Invoke(); } catch (Exception ex) { Log.Error("[world] dropping request", ex); }
            }
            return true;
        }

        private static void Launch(WorldRequest r)
        {
            _busy = true;
            _lastCall = DateTime.UtcNow;
            r.Attempts++;
            Log.Info($"[world] request: {r.What}");
            LlmClient.CompleteAsync(r.Messages, wantJson: true, task: "world", maxTokensOverride: r.MaxTokens, preferredProvider: S.Get.ProviderWorld).ContinueWith(t =>
            {
                _busy = false;
                var res = t.IsFaulted ? null : t.Result;
                JObject j = null;
                if (res == null || !res.Ok) Log.Warn($"[world] {r.What}: no response ({res?.Error})");
                else
                {
                    try
                    {
                        int a = res.Text.IndexOf('{'), b = res.Text.LastIndexOf('}');
                        if (a >= 0 && b > a) j = JObject.Parse(res.Text.Substring(a, b - a + 1));
                    }
                    catch (Exception ex) { Log.Warn($"[world] {r.What}: unreadable JSON ({ex.Message})"); }
                }
                Pending.Enqueue(() =>
                {
                    // From another campaign: ResetSession already released its keys and cleared the queue
                    if (r.Session != _session || Campaign.Current == null || Campaign.Current.UniqueGameId != r.Camp) { if (r.Session == _session) Release(r.Key); Log.Info($"[world] {r.What}: response from another game, discarded"); return; }
                    if (j == null)
                    {
                        // Important requests (the player's statement) get one retry. The rest hand back their schedule
                        if (r.Important && r.Attempts < 2) { lock (Queue) Queue.Insert(0, r); Log.Info($"[world] {r.What}: retrying"); return; }
                        Release(r.Key);
                        try { r.Failed?.Invoke(); } catch (Exception ex) { Log.Error($"[world] failure of {r.What}", ex); }
                        return;
                    }
                    Release(r.Key);
                    try { r.Apply(j); }
                    catch (Exception ex) { Log.Error($"[world] applying {r.What}", ex); }
                });
            });
        }

        private static void Release(string key) { if (key != null) lock (Queue) Reserved.Remove(key); }

        private static bool LaunchQueued()
        {
            lock (Queue)
            {
                if (Queue.Count == 0 || !Ready) return false;
                var r = Queue[0];
                Queue.RemoveAt(0);
                if (r.Session != _session) { if (r.Key != null) Reserved.Remove(r.Key); return true; }
                Launch(r);
                return true;
            }
        }

        /// <summary>Call often, from the game thread.</summary>
        public static void Pump()
        {
            if (Campaign.Current == null) { while (Pending.TryDequeue(out _)) { } return; }
            if (!OnMap()) return;
            if (Pending.TryDequeue(out var a)) { a(); Memory.SaveFiles.Flush(heroes: false); return; }
            if (LaunchQueued()) return;
            if (CanCall) TryReact();
        }

        // ============================================================ world state for prompts

        private static readonly Tpl TWornWars = new Tpl("dynamic_events_generator/worn_wars.txt",
            "## Wars that are wearing out BOTH sides (a story worth telling, if nothing bigger is happening: lords tired of the campaign, a peace party at court, unpaid men deserting, quiet envoys; never write the peace as signed)");

        public static float Fatigue(Kingdom k) => k != null && State.WarFatigue.TryGetValue(k.StringId, out var f) ? f : 0f;

        public static string FatigueWord(Kingdom k)
        {
            float f = Fatigue(k);
            return f < 15 ? "fresh" : f < 35 ? "strained" : f < 60 ? "weary" : f < 85 ? "exhausted" : "at breaking point";
        }

        public static int GetStance(string from, string to) => State.Stance.TryGetValue(from + "|" + to, out var v) ? v : 0;
        public static void ChangeStance(string from, string to, int delta)
        {
            var key = from + "|" + to;
            State.Stance[key] = Math.Max(-100, Math.Min(100, GetStance(from, to) + delta));
        }

        public static string StanceWord(int v) => v <= -60 ? "hatred" : v <= -25 ? "hostile" : v < -5 ? "cold" : v <= 5 ? "neutral" : v < 25 ? "cordial" : v < 60 ? "friendly" : "close";

        /// <summary>Hard facts about the kingdoms: the true state of the world right now.</summary>
        public static string DescribeKingdoms(Kingdom focus = null)
        {
            var sb = new StringBuilder();
            foreach (var k in Kingdoms.OrderByDescending(x => x.CurrentTotalStrength))
            {
                var towns = k.Fiefs.Where(f => f.IsTown).Select(f => f.Name.ToString()).ToList();
                int castles = k.Fiefs.Count(f => f.IsCastle);
                // each war with how long it has lasted, and the peaces of the last year: without them a new war reads
                // like an old one and a kingdom founded last season reads like one that has lost everything
                var wars = Kingdoms.Where(o => o != k && k.IsAtWarWith(o)).Select(o => o.StringId + Diplomacy.WarSpan(k, o)).ToList();
                var allies = Kingdoms.Where(o => o != k && Diplomacy.Allied(k, o)).Select(o => o.StringId).ToList();
                var trade = Kingdoms.Where(o => o != k && Diplomacy.HasTrade(k, o)).Select(o => o.StringId).ToList();
                var peaces = Diplomacy.RecentPeaces(k, Math.Max(1, CampaignTime.DaysInYear));
                sb.Append($"- {k.Name} [id: {k.StringId}]{(k == Hero.MainHero.MapFaction ? " (the realm of " + Hero.MainHero.Name + ")" : "")}: ruler {k.Leader.Name}{Diplomacy.CaptiveNote(k)}; {Diplomacy.Age(k)}; ")
                  .Append($"strength {(int)k.CurrentTotalStrength}; towns ({towns.Count}): {(towns.Count > 0 ? string.Join(", ", towns.Take(8)) : "none")}; castles {castles}; ")
                  .Append($"AT WAR with: {(wars.Count > 0 ? string.Join(", ", wars) : "nobody")}; ")
                  .Append(peaces.Count > 0 ? $"peace made lately with: {string.Join(", ", peaces)}; " : "")
                  .Append(allies.Count > 0 ? $"allied with: {string.Join(", ", allies)}; " : "")
                  .Append(trade.Count > 0 ? $"trade agreement with: {string.Join(", ", trade)}; " : "")
                  .Append($"war weariness: {FatigueWord(k)}");
                var tax = TaxFacts(k); if (tax.Length > 0) sb.Append("; " + tax);
                var laws = Diseases.DescribeLaws(k); if (laws.Length > 0) sb.Append("; " + laws);
                var sick = Diseases.DescribeFor(k); if (sick.Length > 0) sb.Append("; " + sick);
                if (focus != null && focus != k) sb.Append($"; your stance towards them: {StanceWord(GetStance(focus.StringId, k.StringId))}");
                sb.AppendLine(".");
            }
            return sb.ToString().TrimEnd();
        }

        public static string DescribeRecentNews(int max)
        {
            double now = CampaignTime.Now.ToDays;
            var items = NewsStore.All.Where(n => n.Importance >= 2 && now - n.Day <= 20 && n.Type != "rumor").OrderByDescending(n => n.Day).Take(max).ToList();
            return items.Count == 0 ? "(nothing of note)" : string.Join("\n", items.Select(n => $"- {(int)(now - n.Day)} day(s) ago: {n.Text}"));
        }

        public static string DescribeActiveEvents(int max)
        {
            double now = CampaignTime.Now.ToDays;
            var ev = State.Events.Where(e => now - e.Day <= S.Get.WorldEventLifespanDays).OrderByDescending(e => e.Day).Take(max).ToList();
            return ev.Count == 0 ? "(none)" : string.Join("\n", ev.Select(e => $"- [{e.Type}, {(int)(now - e.Day)} day(s) ago] {(string.IsNullOrWhiteSpace(e.SummaryEn) ? e.Title : e.SummaryEn)}"));
        }

        // ============================================================ event generator

        private static readonly Tpl TEventGen = new Tpl("dynamic_events_generator/generator.txt",
@"You are the chronicler of Calradia, the medieval world of Mount & Blade II: Bannerlord. From the real state of the world below, write {count} new development(s) that could plausibly be happening right now: political, military, economic, social or mysterious. They become news that people talk about and that rulers may react to.

Rules:
- Ground every event in the data below: a real kingdom, real towns, a real war, a real recent event. Structure: cause (from the data) → what is happening → what it threatens or promises. Continue existing stories when it makes sense.
- NEVER state as done anything only the world itself can do: a war declared, a peace signed, a town changing hands, a ruler or lord dead, a clan expelled, a law or tax enacted. You may write pressure, rumours, accusations, demands, unrest, shortages, omens, plots: the real outcome, if any, will come later from the rulers.
- Do not overreact to the ordinary business of war. Lords taken prisoner, villages raided, sieges, battles won and lost, feuds between nobles: in this world they happen every season and are not outrages. People answer them by working towards something real: a ransom, an exchange of captives, envoys and bargaining, revenge sought in the field, a raid in return. Never the modern kind of demand that the winning side give everything back at once. A side that has just lost its army or its lords is shaken and on the defensive: it mourns, rallies, bargains or begs for time; it does not threaten as if it were winning.
- Between realms that are not at war there are no sieges, siege lines, battles or raids: only threats, demands, patrols, border posts and watchtowers, troops gathering, spies and skirmishes of words. A siege is only written where the data shows a war, or a place under siege.
- Between realms that ARE at war there is no open trade: no deals or pacts, no caravans welcomed or let through, no ports, markets or mines opened to the enemy. War cuts trade: write seized caravans, closed roads, tolls on enemy goods, shortages. Only smugglers or a secret deal cross the lines, and then the text says so.
- Realms that are already allies are not offered, sought or sealed a new alliance: write about the one they have (an ally called on, an alliance strained or honoured).
- Every place, realm, clan and person you name must be one in the data, written as it is there. Never make up a village, a town, a region, a clan, a family or a person: someone without a name in the data is described instead (a miller of Rhotae, a Nord captain, a merchant of the Aserai).
- Do not involve the person named as ""the realm of ..."" personally unless the data does.
- Mind the dates in the data. A kingdom marked NEWLY FOUNDED is young and growing: holding little land is its beginning, so never write it as collapsing, dying or fallen. Each war says how long it has lasted and each recent peace when it was made: a war of a few days is new, one of years is old and wearing, and where a peace was made lately the war before it is over.
- Use readable names in title and text, never ids. Never put a double-quote character inside a text value; use «» if you must quote.
- importance: 1 = one town or village talks about it, 2 = nobles of the realm, 3 = the whole realm, 4 = the whole world (rare).
- kingdom_engagement: for events that call for a response from a crown, the daily chance (0-100) that the ruler of that kingdom speaks out about it. Only kingdoms listed in kingdoms_involved. Leave empty for events nobody needs to answer.
- continues (optional): the stories below are still open. When the state of the world has plainly moved one of them forward (it worsened, it was settled, someone answered it), write its next chapter and set continues to its id, and say in update_reason, in a few English words, what in the data moved it on. Otherwise leave both empty and write something new. At most one continuation per answer.
Open stories:
{open}
- economic_effects (optional, only when the event really touches daily life in a real town, castle or village): small daily changes for a number of days. Limits per day: prosperity ±{max_prosperity}, food ±{max_food}, security ±{max_security}, loyalty ±{max_loyalty}; duration up to {max_days} days. For a town or village you may also set price_changes: how much dearer or cheaper its market is meanwhile (a shortage, a panic, a glut), as a list of { ""of"": what, ""percent"": ±{max_price} } with up to 4 entries. ""of"" is a broad group (food, goods, weapons, armor, horses, all) or one of the game's own goods: {price_categories}. A failed harvest makes grain dear and bread dearer; a siege nearby raises weapons and horses; a glut of wine makes wine cheap. For a town or castle, tax_percent (±{max_clan}) is how much its tax income rises or falls meanwhile (trade dried up, a busy fair, people refusing to pay). A sudden blow that lands at once (a sack, a fire, a flood, a plague arriving, a great fair) goes in the _now fields, each at most {max_now} times the daily limit; most events have none. To touch every town of a realm use kingdom (its id) and leave settlement empty: only for things that truly reach the whole realm, and with small numbers.
- clan_effects (optional): when the event is about the name of ONE specific clan being stained or raised (a scandal, an outrage committed by one of its members, a feat that brings it honour), how its income changes while people remember: income_percent from -{max_clan}% to +{max_clan}%, for up to {max_days} days, with the reason in a few words. Merchants and allies avoid a disgraced house; they court an honoured one.
- secret (optional, for about one event in three): the hidden truth behind this event that only a few people know and that the public version leaves out (who really paid for it, who is lying, what was covered up). ""known_by"": 1 to 3 REAL named nobles from the data who would know. ""access"": low | medium | high (how hard it is to get it out of them).
- clan_rebellion (rare, optional): the name of ONE vassal clan that rises against its own crown right now. Only when the data shows a real break between that clan and its ruler; never the ruling clan and never a clan of ""the realm of ..."". The world will carry it out.
- disease (rare, optional): a sickness breaking out in ONE real town or village, when the season, a siege, hunger or crowding make it plausible. severity 1 (mild) to {max_severity}. You may also give how it behaves, or leave those fields out and they follow from the severity: spread_rate 0.1 to {max_spread} (how catching it is), death_chance 0 to {max_death} (daily risk for the gravely ill; 0 for anything nobody dies of), combat_modifier {min_combat} to 1 and map_speed_modifier {min_speed} to 1 (how much strength it leaves a fighter and a marching party), morale_penalty {max_morale} to 0, skill_penalty {max_skill} to 0.
- claims: every allegiance, war and alliance your text relies on, so the world can check it before it is published: { ""who"": a lord or a clan, ""kingdom"": the id of the kingdom they are SUBJECTS of, or ""none"", ""mercenary"": true when they only serve that kingdom for pay }, { ""war"": [id, id] }, { ""allies"": [id, id] }. An event with a claim that contradicts the data below is thrown away. Take every allegiance from the list of who serves whom: a person's culture says where they were born, never whom they serve; a mercenary clan is neither kin nor subject of the crown that pays it and matters to it only while the contract lasts; minor clans answer to no crown.
- title: 3-8 words in {language}. text: {min_len}-{max_len} characters in {language}, written like a chronicle. summary: the same in ONE English sentence.

Answer ONLY with JSON:
{ ""events"": [ { ""type"": ""political|military|economic|social|mysterious"", ""title"": ""..."", ""text"": ""..."", ""summary"": ""..."", ""importance"": 1-4, ""continues"": """", ""update_reason"": """",
  ""kingdoms_involved"": [""kingdom ids""], ""settlements_involved"": [""settlement names""], ""kingdom_engagement"": { ""kingdom_id"": 0-100 },
  ""claims"": [ { ""who"": ""name"", ""kingdom"": ""id or none"", ""mercenary"": false }, { ""war"": [""id"", ""id""] }, { ""allies"": [""id"", ""id""] } ],
  ""economic_effects"": [ { ""settlement"": ""name"", ""prosperity_per_day"": 0, ""food_per_day"": 0, ""security_per_day"": 0, ""loyalty_per_day"": 0, ""price_changes"": [ { ""of"": ""grain"", ""percent"": 0 } ], ""tax_percent"": 0, ""prosperity_now"": 0, ""food_now"": 0, ""security_now"": 0, ""loyalty_now"": 0, ""kingdom"": """", ""duration_days"": 0, ""reason"": ""..."" } ],
  ""clan_effects"": [ { ""clan"": ""clan name"", ""income_percent"": 0, ""duration_days"": 0, ""reason"": ""..."" } ],
  ""secret"": { ""text"": ""one or two English sentences"", ""text_local"": ""the same in {language}"", ""about"": [""names""], ""known_by"": [""names""], ""access"": ""high"" },
  ""clan_rebellion"": ""clan name or empty"", ""disease"": { ""settlement"": ""name"", ""name"": ""name of the sickness in {language}"", ""name_en"": ""the same in English"", ""severity"": 1, ""duration_days"": 30, ""spread_rate"": 0.3, ""death_chance"": 0, ""combat_modifier"": 0.9, ""map_speed_modifier"": 0.9, ""morale_penalty"": -5, ""skill_penalty"": -6 } } ] }
Leave out economic_effects, clan_effects, secret, clan_rebellion and disease when they do not apply.");

        public static void Touch() { var _ = TEventGen.Key + TReact.Key + TFactsBlock.Key + TEventMix.Key + TCaptivesNow.Key + TReach.Key + TRetryFacts.Key;Diplomacy.Touch(); Laws.Touch(); Facts.Touch(); WarTolls.Touch(); }

        private static readonly Tpl TRetryFacts = new Tpl("dynamic_events_generator/retry_after_facts.txt",
@"## YOUR LAST ANSWER WAS THROWN AWAY
The world checked it, and these events contradicted it, so they were not published:
{rejected}
{published}
Write {count} event(s) again. Take every place, owner, clan, person, harbour and change of hands from the data above exactly as it is written there: what the data does not say has not happened.");

        /// <summary>
        /// The kingdoms a scheduled batch is most likely to be about, so their lists are never the ones cut for length:
        /// the player's realm and the strongest realms at war.
        /// </summary>
        private static HashSet<string> BatchFocus()
        {
            var set = new HashSet<string>();
            try
            {
                if (Hero.MainHero?.MapFaction is Kingdom mine && !mine.IsEliminated) set.Add(mine.StringId);
                foreach (var k in Kingdoms.Where(k => Kingdoms.Any(o => o != k && k.IsAtWarWith(o))).OrderByDescending(k => k.CurrentTotalStrength).Take(4))
                    set.Add(k.StringId);
            }
            catch (Exception ex) { Log.Error("[world] kingdoms of the batch", ex); }
            return set;
        }

        // ---- the mix of kinds the scheduled batch is asked for (settings "Event mix")

        private static readonly Tpl TEventMix = new Tpl("dynamic_events_generator/event_mix.txt",
@"## The kinds of events wanted
Over time the background events should be spread about like this: {mix}.
For THIS batch, write: {batch}. Ground each one in the data like any other event; if the data truly offers nothing for a kind, take the nearest kind that it does.
- military: battles and skirmishes, raids on villages, sieges laid or broken, armies gathering, marching or breaking up, border provocations, cattle and herds seized, deserters, garrisons stretched thin (type military).
- diplomatic: envoys, insults between crowns, pacts courted or strained, marriages of state, quarrels over borders, captives held for ransom or exchange (type political).
- economic: harvests, shortages, prices, caravans, fairs, debts, guilds and tolls (type economic).
- court: courtships and betrothals, scandals, feasts, rivalries for a ruler's favour, heirs, quarrels inside noble families (type social).
- intrigue: smugglers, bandit chiefs, spies, bribes, plots, thefts, cults and omens whispered in taverns (type social or mysterious).");

        private static readonly string[] MixKinds = { "military", "diplomatic", "economic", "court", "intrigue" };

        /// <summary>The shares of the settings, normalised to 100. null when all are 0 (no preference).</summary>
        private static int[] MixShares()
        {
            var cfg = S.Get;
            int[] raw = { cfg.EventMixMilitary, cfg.EventMixDiplomatic, cfg.EventMixEconomic, cfg.EventMixCourt, cfg.EventMixIntrigue };
            for (int i = 0; i < raw.Length; i++) raw[i] = Math.Max(0, Math.Min(100, raw[i]));
            int sum = raw.Sum();
            if (sum <= 0) return null;
            return raw.Select(v => (int)Math.Round(v * 100.0 / sum)).ToArray();
        }

        /// <summary>Above this war weariness on BOTH sides of a war, the batch is forced to be military.</summary>
        private const float ForcedMilitaryFatigue = 75f;

        /// <summary>A war in which both sides are past <see cref="ForcedMilitaryFatigue"/>, as "a and b", or null.</summary>
        private static string WornOutWar()
        {
            var ks = Kingdoms.Where(k => k != null && !k.IsEliminated).ToList();
            for (int i = 0; i < ks.Count; i++)
                for (int j = i + 1; j < ks.Count; j++)
                    if (ks[i].IsAtWarWith(ks[j]) && Fatigue(ks[i]) > ForcedMilitaryFatigue && Fatigue(ks[j]) > ForcedMilitaryFatigue)
                        return $"{ks[i].Name} and {ks[j].Name}";
            return null;
        }

        /// <summary>
        /// The block that tells the chronicler the kind of this batch. The whole batch is ONE kind,
        /// drawn by the shares of the settings (normalised), and it is military whatever the dice say when a war
        /// has worn both its sides past 75 %. Empty with no preference and no worn-out war.
        /// </summary>
        private static string EventMixBlock(int count)
        {
            try
            {
                string worn = WornOutWar();
                var shares = MixShares();
                if (shares == null && worn == null) return "";
                string mix = shares == null ? "no preference" : string.Join(", ", MixKinds.Select((k, i) => $"{k} {shares[i]}%").Where((s, i) => shares[i] > 0));
                string pick;
                if (worn != null) pick = "military";
                else
                {
                    int total = shares.Sum();
                    int roll = Rng.Next(Math.Max(1, total)), i = 0;
                    while (i < shares.Length - 1 && (roll -= shares[i]) >= 0) i++;
                    while (shares[i] == 0 && i > 0) i--;      // rounding left a zero share at the end
                    pick = MixKinds[i];
                }
                string batch = (count == 1 ? $"one {pick} event" : $"{count} {pick} events") + (worn != null ? $" (forced: the war between {worn} has worn out both sides; look at that war)" : "");
                Log.Info($"[world] kind of this batch: {pick}{(worn != null ? " (forced, both sides of a war past 75% weariness: " + worn + ")" : "")}");
                return TEventMix.Format("mix", mix, "batch", batch);
            }
            catch (Exception ex) { Log.Error("[world] event mix", ex); return ""; }
        }

        private static readonly Tpl TCaptivesNow = new Tpl("dynamic_events_generator/captives_now.txt",
            "## Nobles held captive right now (who holds whom; a capture is the ordinary business of war, and a peace sets them all free)");

        // REAL game events that just happened and deserve a world reaction (not saved, they only matter right now).
        // Each one carries its fact sheet: the news line alone does not say whose man anyone is.
        private static readonly List<Trigger> Triggers = new List<Trigger>();
        /// <summary>The triggers among <see cref="Triggers"/> that are the player's conversations (dialogue mode). Guarded by the same lock.</summary>
        private static readonly HashSet<Trigger> Talks = new HashSet<Trigger>();

        /// <summary>
        /// What kind of pass the chronicler makes for a trigger, in the off-schedule modes: a death of
        /// someone of note, a kingdom destroyed, the player's conversations, or an incident (a fight in a settlement,
        /// an arrest). Nothing else (war, peace, sieges, captures) ever sets one off.
        /// </summary>
        private static string ModeOf(Trigger t) =>
            t?.News?.Type == "death" ? "death" : t?.News?.Type == "kingdom" ? "kingdom" : t != null && Talks.Contains(t) ? "dialogue" : "incident";

        private static readonly Tpl TModeDeath = new Tpl("dynamic_events_generator/mode_death.txt",
@"## MODE: A DEATH
A person of standing is dead. The section THIS HAS JUST REALLY HAPPENED, together with the facts, is all that anyone knows about it; do not go beyond it. For once the event may repeat the fact, because the death is the news. Write ONE event: first the death as the public heard it (who, where, what the people who found the body or saw it happen could tell), then the ripples it sends out. Pick the ripples that fit this person: mourning, a contested or a smooth inheritance, a new head of the clan or a new ruler, panic, rumours of foul play, demands for revenge or for a trial, disorder.
- When the record says old age, sickness or childbirth, report it as exactly that. Add no killer, no conspiracy, no wounds and no witnesses that the record lacks; an unknown killer remains unknown.
- Name an heir only if the record names one. With no heir settled, say the realm is waiting to see who takes the throne.
{mandatory}");
        private static readonly Tpl TModeDeathRuler = new Tpl("dynamic_events_generator/mode_death_ruler.txt",
            "- The dead person ruled a kingdom, so an event must be written.");
        private static readonly Tpl TModeDeathOther = new Tpl("dynamic_events_generator/mode_death_other.txt",
            "- If this death would be talked about only where it happened, answer { \"events\": [] }.");
        private static readonly Tpl TModeKingdom = new Tpl("dynamic_events_generator/mode_kingdom_destroyed.txt",
@"## MODE: A REALM DESTROYED
A kingdom has fallen and no longer exists. Here the event may repeat that fact. Write ONE event about the fall and its aftermath: where its nobles went and whom they now serve, how its common people fare, how the neighbouring powers react.");
        private static readonly Tpl TModeDialogue = new Tpl("dynamic_events_generator/mode_dialogue.txt",
@"## MODE: CONVERSATIONS
The section THIS HAS JUST REALLY HAPPENED holds conversations the player just had. In this mode you may write anywhere from 0 to 3 events instead of one. Base an event on a conversation only if two things are true: word of it would plausibly get out, and it would change something beyond the people who spoke (wars, treaties, the politics of a realm, commerce, a royal match, a death, a scandal at court).
- Secrets stay secret: whatever was said in confidence, or only between two people, is never reported. Small matters are not news either: private worries, daily chores, chit-chat, travel plans, the weather, meals, minor rumours, routine patrols, fights with bandits.
- No conversation qualifies? Answer { ""events"": [] }.
- If one conversation gives rise to several events, fill kingdom_engagement only in the most important of them and leave it empty in the rest, so a single talk triggers at most one round of royal statements.");
        private static readonly Tpl TNoDisease = new Tpl("dynamic_events_generator/no_disease_now.txt",
            "- disease: NOT available this time (no new outbreak can start now). Leave the disease field out.");
        private static readonly Tpl TModeBatch = new Tpl("dynamic_events_generator/mode_world_state.txt",
            "If the data truly cannot support an event, return { \"events\": [] }.");

        private static readonly Tpl TReact = new Tpl("dynamic_events_generator/react_to_real_event.txt",
@"## THIS HAS JUST REALLY HAPPENED
{triggers}

## HARD FACTS ABOUT IT
Built by the world itself. They are the only truth about whom these people and places belong to and who is fighting whom:
{facts}

How to read them:
- Culture is where someone was born. It is never an allegiance: a Nord by birth sworn to the Aserai is an Aserai vassal, and a Nord in no kingdom is nobody's man.
- A mercenary clan is hired. It is neither kin nor subject of the kingdom that pays it, and it matters to that kingdom only while it is in its pay. A clan with no kingdom matters to no crown.
- Do not state any allegiance, war, alliance or kinship that is not in these facts or in the kingdom data above. If a fact is missing, leave it out; do not guess it from a name or a culture.
- If the facts do not make this matter to anyone powerful, write it as local talk: importance 1, kingdoms_involved and kingdom_engagement empty.

Write ONE development that follows directly from it: how the people, the nobles, the merchants or the other crowns take it, what it stirs up, what it threatens next. It is a consequence or a reaction, not a retelling of the fact itself (everyone already knows the fact). If it is the ordinary business of war (a capture, a raid, a siege, a battle), the reaction works towards a goal (ransom, exchange, bargaining, revenge in the field), and the side that lost does not talk as if it had won.
kingdoms_involved and kingdom_engagement may only name kingdoms from this list, the ones the facts tie to what happened: {allowed}. Any other kingdom is discarded. Give kingdom_engagement only to the crowns that would truly want to answer.");

        // For a reaction template edited before the facts existed: the facts still go in
        private static readonly Tpl TFactsBlock = new Tpl("dynamic_events_generator/react_facts_fallback.txt",
@"## HARD FACTS ABOUT IT (the only truth about whom these people and places belong to; culture is not allegiance, and a mercenary clan is neither kin nor subject of the kingdom that pays it)
{facts}
kingdoms_involved and kingdom_engagement may only name: {allowed}.");

        /// <summary>Every real game news item comes through here. Big ones trigger a world reaction as soon as possible.</summary>
        public static void OnRealNews(NewsItem n)
        {
            var cfg = S.Get;
            if (!Enabled || !cfg.ReactiveEvents || n == null || Campaign.Current == null) return;
            string t = n.Type ?? "";
            // War or peace (or a siege, a battle, a capture) never sets off an event: the next batch
            // sees them in the state of the world. Off the schedule only the death of someone of note (always a
            // ruler's) and a kingdom destroyed come from here; fights in a settlement and the player's conversations
            // come through OnIncident and OnConversation.
            if (t != "death" && t != "kingdom") return;
            if (n.NoReaction) return;
            if (t == "death" && n.Importance < 4 && n.Importance < cfg.ReactiveMinImportance) return;
            var trigger = Facts.ForNews(n);
            lock (Triggers)
            {
                if (Triggers.Count >= 5) Triggers.RemoveAt(0);
                Triggers.Add(trigger);
            }
        }

        private static bool _urgent;      // a player incident is waiting, so skip the gap between reactions

        /// <summary>
        /// Something the player did or said that gets people talking (a street fight, a death, an arrest, a big rumor they
        /// started). The world turns it into its own event, with local effects if it deserves them.
        /// </summary>
        public static void OnIncident(string whatEn, Settlement where, bool blood)
        {
            try
            {
                var cfg = S.Get;
                if (!Enabled || !cfg.ReactiveEvents || !cfg.IncidentEvents || string.IsNullOrWhiteSpace(whatEn) || Campaign.Current == null) return;
                string t = whatEn.Trim() + (where != null ? $" [This happened at {where.Name} ({where.StringId}), of {where.MapFaction?.Name}." : " [")
                         + " It is NOT yet common knowledge: write the event as the news of it spreading — what people there are saying and fearing — not as a reaction to something everyone knows. "
                         + "Keep it LOCAL (importance 1, or 2 if a noble was hurt, killed or arrested) unless it truly concerns a whole realm."
                         + (blood && where != null && (where.IsTown || where.IsCastle || where.IsVillage) ? $" Blood was shed: give {where.Name} a modest, short-lived effect (security and/or prosperity) with the reason in a few words." : " No economic effect unless it clearly follows.")
                         + " If the one who did it is known by name and it is an outrage (blood, sacrilege, a noble struck down), their clan's name may suffer: a clan_effects entry for that clan."
                         + " Say only what the witnesses could know: if nobody knows who did it, the event must not name them.]";
                var trigger = Facts.ForIncident(t, where);
                lock (Triggers)
                {
                    if (Triggers.Count >= 5) Triggers.RemoveAt(0);
                    Triggers.Add(trigger);
                }
                _urgent = true;
                Log.Info("[world] your event queued: " + (whatEn.Length > 120 ? whatEn.Substring(0, 120) + "…" : whatEn));
            }
            catch (Exception ex) { Log.Error("Player event", ex); }
        }

        /// <summary>
        /// A conversation of the player's with public weight (the character set a rumour going). the
        /// chronicler reads it and writes 0 to 3 public events from it, or none; the rumour itself is never a card of
        /// its own. Several talks waiting at once go in the same pass.
        /// </summary>
        /// <param name="talkEn">Who talked, and what was said that could get about (any language; English is best).</param>
        public static void OnConversation(string talkEn, Settlement where)
        {
            try
            {
                var cfg = S.Get;
                if (!Enabled || !cfg.ReactiveEvents || !cfg.IncidentEvents || string.IsNullOrWhiteSpace(talkEn) || Campaign.Current == null) return;
                string t = talkEn.Trim();
                if (t.Length > 1500) t = t.Substring(0, 1500) + "…";
                string head = t.Substring(0, Math.Min(60, t.Length));
                t += where != null ? $" [This conversation took place at {where.Name} ({where.StringId}), of {where.MapFaction?.Name}.]" : "";
                var trigger = Facts.ForIncident(t, where);
                lock (Triggers)
                {
                    // a newer pass over the same talk replaces the older one still waiting
                    var same = Triggers.FirstOrDefault(x => Talks.Contains(x) && x.Where == where && x.Text != null && x.Text.StartsWith(head));
                    if (same != null) { Triggers.Remove(same); Talks.Remove(same); }
                    if (Triggers.Count >= 5) { Talks.Remove(Triggers[0]); Triggers.RemoveAt(0); }
                    Triggers.Add(trigger);
                    Talks.Add(trigger);
                }
                Log.Info("[world] conversation queued for the chronicler: " + (t.Length > 120 ? t.Substring(0, 120) + "…" : t));
            }
            catch (Exception ex) { Log.Error("Conversation for the chronicler", ex); }
        }

        private static void TryReact()
        {
            var cfg = S.Get;
            if (!Enabled || !cfg.ReactiveEvents) { lock (Triggers) Triggers.Clear(); return; }
            double hour = CampaignTime.Now.ToHours;
            if (State.LastReactiveHour > hour) State.LastReactiveHour = -1;     // loaded an older save
            if (!_urgent && State.LastReactiveHour >= 0 && hour - State.LastReactiveHour < cfg.ReactiveMinHoursBetween) return;
            _urgent = false;
            List<Trigger> take;
            string mode;
            lock (Triggers)
            {
                if (Triggers.Count == 0) return;
                // One mode per pass, each with its own instructions. A death is told on its own; conversations,
                // incidents and fallen realms waiting together go in one pass
                mode = ModeOf(Triggers[0]);
                take = mode == "death" ? new List<Trigger> { Triggers[0] } : Triggers.Where(x => ModeOf(x) == mode).ToList();
                foreach (var x in take) Triggers.Remove(x);
            }
            State.LastReactiveHour = hour;
            GenerateEvents(false, take, mode);
        }

        /// <summary>The reaction failed, so its events go back in the queue (at most twice in a row).</summary>
        private static void RequeueTriggers(List<Trigger> take)
        {
            if (take == null || take.Count == 0) return;
            lock (Triggers)
            {
                if (++_reactRetries > 2) { foreach (var t in take) Talks.Remove(t); return; }
                foreach (var t in take.AsEnumerable().Reverse()) if (!Triggers.Contains(t)) Triggers.Insert(0, t);
                while (Triggers.Count > 5) { Talks.Remove(Triggers[Triggers.Count - 1]); Triggers.RemoveAt(Triggers.Count - 1); }
            }
        }

        /// <param name="retryNote">A second try after events were thrown away for contradicting the world: why they were. Only one per batch.</param>
        /// <param name="retryCount">How many events the second try asks for.</param>
        public static void GenerateEvents(bool forced = false, List<Trigger> reactTo = null, string mode = null, string retryNote = null, int retryCount = 0)
        {
            var cfg = S.Get;
            if (!Enabled || Campaign.Current == null) return;
            if (!forced && !CanCall) return;
            bool reactive = reactTo != null && reactTo.Count > 0;
            if (reactive && mode == null) mode = ModeOf(reactTo[0]);
            if (IsReserved(reactive ? "react" : "events")) return;     // already requested, still waiting for it to arrive or apply
            // one event per scheduled batch and per death, fight or fallen realm; 0 to 3 from conversations
            int count = reactive ? (mode == "dialogue" ? 3 : 1) : Math.Max(1, cfg.WorldEventsPerGeneration);
            if (retryNote != null) count = Math.Max(1, Math.Min(count, retryCount));
            var sys = new StringBuilder();
            sys.AppendLine(TEventGen.Format("count", count, "language", Lang, "min_len", cfg.WorldEventMinLength, "max_len", cfg.WorldEventMaxLength,
                "open", OpenStories(), "max_now", InstantFactor,
                "max_prosperity", cfg.EffectMaxProsperityPerDay, "max_food", cfg.EffectMaxFoodPerDay, "max_security", cfg.EffectMaxSecurityPerDay,
                "max_loyalty", cfg.EffectMaxLoyaltyPerDay, "max_days", cfg.EffectMaxDays, "max_severity", cfg.IllnessSeverityCap, "max_clan", cfg.ClanEffectMaxPercent, "max_price", cfg.EffectMaxPricePercent, "price_categories", GameCategoryList(),
                "max_spread", cfg.IllnessSpreadCap.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "max_death", cfg.IllnessDeathChanceCap.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                "min_combat", cfg.IllnessCombatFloor.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "min_speed", cfg.IllnessMapSpeedFloor.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                "max_morale", cfg.IllnessMoraleLossCap, "max_skill", cfg.IllnessBodySkillLossCap));
            // no new outbreak can start now (limit of outbreaks, or too soon after the last one): the field is not offered
            bool noDisease = false;
            try { noDisease = Diseases.EventOutbreakBlocked(); } catch { }
            if (noDisease) sys.AppendLine(TNoDisease.Text.Trim());
            var lore = WorldLore.Text;
            if (!string.IsNullOrWhiteSpace(lore)) { sys.AppendLine(); sys.AppendLine("## The world"); sys.AppendLine(lore); }
            sys.AppendLine();
            sys.AppendLine(Facts.Today());
            sys.AppendLine("## Kingdoms (technical truth, right now)");
            sys.AppendLine(DescribeKingdoms());
            sys.AppendLine("## Who serves whom (exact, right now; nobody else belongs to these kingdoms)");
            // what happened may be hours old by now: who is at war with whom is read again, not taken from then
            if (reactive) foreach (var tr in reactTo) Facts.Refresh(tr);
            // the kingdoms of what happened are never the ones left out when the lists run over their budget
            // (for the scheduled batch: the player's realm and the strongest realms at war)
            var tied = reactive ? new HashSet<string>(reactTo.SelectMany(tr => tr.Kingdoms)) : BatchFocus();
            sys.AppendLine(Facts.Roster(tied));
            { string dead = Facts.RecentDead(); if (dead.Length > 0) sys.AppendLine(dead); }
            sys.AppendLine(Facts.CalendarAndMap(tied));
            // where each realm's armies can strike, and who holds those places
            try { sys.AppendLine(ReachBlock(tied)); }
            catch (Exception ex) { Log.Error("[world] places within reach", ex); }
            // every town and castle with its holder and harbour, the real changes of hands and the sieges: the only
            // places, owners and falls an event may name (it is checked against them before it is published)
            { string sheet = Facts.FiefSheet(tied); if (sheet.Length > 0) sys.AppendLine(sheet); }
            sys.AppendLine("## What really happened lately");
            sys.AppendLine(DescribeRecentNews(14));
            sys.AppendLine("## Developments already in the air (do not repeat them; you may continue one)");
            sys.AppendLine(DescribeActiveEvents(8));
            var pend = Diplomacy.DescribeAllProposals();
            if (pend.Length > 0) { sys.AppendLine("## Pending proposals between crowns (do not narrate their outcome)"); sys.AppendLine(pend); }
            // who is in chains: the captures themselves are not events of their own, but the chronicler must know them
            var captives = WarTolls.DescribeAllCaptives(10);
            if (captives.Length > 0) { sys.AppendLine(TCaptivesNow.Text.Trim()); sys.AppendLine(captives); }
            if (!reactive) { var mixText = EventMixBlock(count); if (mixText.Length > 0) sys.AppendLine(mixText.Trim()); }
            // Wars that wear out both sides are a story of their own: the scheduled batch is told about them
            if (!reactive)
            {
                try
                {
                    var worn = new List<string>();
                    var ks = Kingdoms.Where(k => k != null && !k.IsEliminated).ToList();
                    for (int i = 0; i < ks.Count; i++)
                        for (int j = i + 1; j < ks.Count; j++)
                            if (ks[i].IsAtWarWith(ks[j]) && Fatigue(ks[i]) >= 35f && Fatigue(ks[j]) >= 35f)
                                worn.Add($"- {ks[i].Name} ({FatigueWord(ks[i])}) and {ks[j].Name} ({FatigueWord(ks[j])})");
                    if (worn.Count > 0) { sys.AppendLine(TWornWars.Text.Trim()); sys.AppendLine(string.Join("\n", worn.Take(6))); }
                }
                catch (Exception ex) { Log.Error("[world] wars that exhaust both sides", ex); }
            }

            // Kingdoms a reaction may involve: those of the people and places in what happened, and whoever is at war or allied with them
            HashSet<string> allowed = null;
            if (reactive)
            {
                var facts = new List<string>();
                foreach (var tr in reactTo) foreach (var f in tr.Facts) if (!facts.Contains(f)) facts.Add(f);
                try { allowed = FactCheck.Connected(reactTo.SelectMany(tr => tr.Kingdoms), Facts.BuildModel()); }
                catch (Exception ex) { Log.Error("[world] kingdoms tied to an event", ex); allowed = new HashSet<string>(reactTo.SelectMany(tr => tr.Kingdoms)); }
                string factText = facts.Count > 0 ? string.Join("\n", facts) : "(nobody of note and no kingdom is tied to it)";
                string allowedText = allowed.Count > 0 ? string.Join(", ", allowed) : "(none: this is local talk)";
                sys.AppendLine();
                bool hasFacts = TReact.Text.Contains("{facts}");
                sys.AppendLine(TReact.Format("triggers", string.Join("\n", reactTo.Select(x => "- " + x.Text + SuccessionNote(x))), "facts", factText, "allowed", allowedText));
                if (!hasFacts) sys.AppendLine(TFactsBlock.Format("facts", factText, "allowed", allowedText));
                sys.AppendLine();
                if (mode == "death")
                    sys.AppendLine(TModeDeath.Format("mandatory", (reactTo.Any(x => x.News?.Importance >= 4) ? TModeDeathRuler : TModeDeathOther).Text.Trim()));
                else if (mode == "kingdom") sys.AppendLine(TModeKingdom.Text.Trim());
                else if (mode == "dialogue") sys.AppendLine(TModeDialogue.Text.Trim());
            }
            else { sys.AppendLine(); sys.AppendLine(TModeBatch.Text.Trim()); }
            if (retryNote != null) { sys.AppendLine(); sys.AppendLine(retryNote.Trim()); }
            Ask(reactive ? L.T("DAI_ce8115b0", "reacción a un suceso real") : "generar eventos",
                new List<ChatMessage> { new ChatMessage("system", sys.ToString()), new ChatMessage("user", reactive ? "Write the development now." : "Write the events now.") },
                count * 800 + 400, j =>
                {
                    if (reactive) { _reactRetries = 0; lock (Triggers) foreach (var t in reactTo) Talks.Remove(t); }
                    else
                    {
                        // The schedule is consumed when the batch arrives: the next one comes exactly the setting's days
                        // later (a batch that fails is tried again the next day)
                        double d = CampaignTime.Now.ToDays;
                        State.LastEventGenerationDay = d;
                        State.NextEventGenerationDay = d + Math.Max(1, S.Get.WorldEventsIntervalDays);
                    }
                    var rejected = new List<string>();
                    var titles = new List<string>();
                    int published = ApplyEvents(j, S.Get.FactCheckEvents ? allowed : null, count, mode, reactTo, rejected, titles);
                    // the death or the fall that set it off is now told by the event's own card
                    if (reactive && published > 0) foreach (var t in reactTo) if (t.News != null) t.News.Told = true;
                    if (reactive) Log.Info($"[world] {mode} pass: {published} event(s) published");
                    // Events thrown away for their facts: the chronicler is asked once more, told why. A second
                    // answer that fails as well is dropped.
                    if (rejected.Count > 0 && retryNote == null && Enabled && Campaign.Current != null)
                    {
                        Log.Info($"[world] {rejected.Count} event(s) thrown away for contradicting the world: asking the chronicler once more");
                        string note = TRetryFacts.Format("rejected", string.Join("\n", rejected.Select(r => "- " + r)),
                            "published", titles.Count > 0 ? "Already published from that answer (do not write them again): " + string.Join("; ", titles.Select(t => "«" + t + "»")) + "." : "",
                            "count", Math.Max(1, Math.Min(count, rejected.Count)));
                        GenerateEvents(true, reactTo, mode, note, rejected.Count);
                    }
                    else if (rejected.Count > 0 && retryNote != null)
                        Log.Warn($"[world] the second answer also contradicted the world: {rejected.Count} event(s) dropped");
                },
                key: reactive ? "react" : "events", failed: reactive && retryNote == null ? (Action)(() => RequeueTriggers(reactTo)) : null);
        }

        private static List<FactClaim> ParseClaims(JToken t)
        {
            var list = new List<FactClaim>();
            if (!(t is JArray arr)) return list;
            foreach (var c in arr.OfType<JObject>().Take(20))
            {
                try
                {
                    if (c["war"] is JArray w && w.Count >= 2) list.Add(new FactClaim { Kind = "war", A = w[0]?.ToString(), B = w[1]?.ToString() });
                    else if (c["allies"] is JArray al && al.Count >= 2) list.Add(new FactClaim { Kind = "allies", A = al[0]?.ToString(), B = al[1]?.ToString() });
                    else if (c["who"] != null && c["who"].Type == JTokenType.String)
                        list.Add(new FactClaim
                        {
                            Who = (string)c["who"], Kingdom = c["kingdom"] == null || c["kingdom"].Type == JTokenType.Null ? "" : c["kingdom"].ToString(),
                            Mercenary = string.Equals(c["mercenary"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase),
                        });
                }
                catch { }
            }
            return list;
        }

        /// <summary>
        /// What the AI wrote, checked against the world before it is published. Returns what is wrong with it, or null.
        /// <paramref name="model"/> is built on first use and reused for the rest of the batch.
        /// </summary>
        public static string Contradiction(ref FactModel model, JToken claims, params string[] texts)
        {
            if (!S.Get.FactCheckEvents) return null;
            try
            {
                model = model ?? Facts.BuildModel();
                string wrong = FactCheck.CheckClaims(ParseClaims(claims), model);
                foreach (var text in texts) wrong = wrong ?? FactCheck.CheckSummary(text, model);
                return wrong;
            }
            catch (Exception ex) { Log.Error("[world] checking facts", ex); return null; }
        }

        /// <param name="allowed">For a reaction to a real event: the only kingdoms it may involve. null for the scheduled batch.</param>
        /// <param name="rejected">Filled with each event thrown away for its facts: its title and why.</param>
        /// <param name="titles">Filled with the titles of the events published.</param>
        /// <returns>How many events were published.</returns>
        /// <summary>A ready-written event (the hermit's prophecy coming true) through the chronicler's own path: names, fact checks, effects, news.</summary>
        public static int ApplyWritten(JObject j) => ApplyEvents(j, null, 1, null, null);

        private static int ApplyEvents(JObject j, HashSet<string> allowed, int max, string mode, List<Trigger> reactTo, List<string> rejected = null, List<string> titles = null)
        {
            if (!(j["events"] is JArray arr)) return 0;
            bool continued = false, engaged = false;
            int published = 0;
            FactModel model = null;
            WorldNames names = null;
            foreach (var x in arr.OfType<JObject>().Take(Math.Max(1, max)))
            {
                var e = new WorldEvent
                {
                    Id = NewId("ev"), Day = CampaignTime.Now.ToDays,
                    Type = Clean((string)x["type"], 20).ToLowerInvariant(), Title = Clean((string)x["title"], 90), Text = Clean((string)x["text"], 1400),
                    SummaryEn = Clean((string)x["summary"], 350), Importance = Math.Max(1, Math.Min(4, (int?)x["importance"] ?? 2)),
                };
                if (e.Title.Length < 3 || e.Text.Length < 20) continue;
                // A place, realm or person written slightly wrong ("Opor's fields" over a text about Omor) is set right
                if (S.Get.FactCheckEvents)
                {
                    try { FixEventNames(e, x, names ?? (names = BuildNames())); }
                    catch (Exception ex) { Log.Error("[world] setting names right", ex); }
                }
                // A stated allegiance, war or alliance that the game denies: the event is not published
                string wrong = Contradiction(ref model, x["claims"], e.SummaryEn, e.Text);
                // Someone dead written as acting, ruling or being plotted against
                if (wrong == null && S.Get.FactCheckEvents)
                {
                    try { wrong = FactCheck.CheckDead(ParseClaims(x["claims"]), e.SummaryEn, model ?? (model = Facts.BuildModel())); }
                    catch (Exception ex) { Log.Error("[world] checking dead", ex); }
                }
                // A realm set to recover a place it already holds, or a raid half the map away from the raiders' lands
                if (wrong == null && S.Get.FactCheckEvents)
                {
                    try { wrong = OwnershipContradiction(e, x, names ?? (names = BuildNames()), model ?? (model = Facts.BuildModel())) ?? OutOfReach(e, x); }
                    catch (Exception ex) { Log.Error("[world] checking owners and reach", ex); }
                }
                // A fall that never happened, a port that is no port, a person written as a place, a made-up clan or place
                if (wrong == null && S.Get.FactCheckEvents)
                {
                    try { wrong = GroundingContradiction(e, x, names ?? (names = BuildNames()), model ?? (model = Facts.BuildModel())); }
                    catch (Exception ex) { Log.Error("[world] checking places, falls and names", ex); }
                }
                if (wrong != null)
                {
                    Log.Warn($"[world] event discarded for contradicting the world: «{e.Title}» {wrong}");
                    rejected?.Add($"«{e.Title}»: {wrong}");
                    continue;
                }
                // A next chapter of an open story keeps its id (so its effects and its news stay tied to it) and its past
                string cont = ((string)(x["continues"]?.Type == JTokenType.String ? x["continues"] : null) ?? "").Trim();
                if (cont.Length > 0 && !continued)
                {
                    var old = State.Events.FirstOrDefault(o => o.Id == cont && o.Source == "world" && e.Day - o.Day <= OpenStoryDays);
                    if (old != null)
                    {
                        continued = true;
                        e.Id = old.Id;
                        string why = Clean((string)(x["update_reason"]?.Type == JTokenType.String ? x["update_reason"] : null), 160);
                        if (why.Length > 2) e.UpdateReason = why;
                        e.History = old.History ?? new List<string>();
                        e.History.Add((int)old.Day + "|" + (string.IsNullOrWhiteSpace(old.SummaryEn) ? old.Title : old.SummaryEn));
                        while (e.History.Count > 5) e.History.RemoveAt(0);
                        foreach (var k in old.Kingdoms) if (!e.Kingdoms.Contains(k)) e.Kingdoms.Add(k);
                        foreach (var st0 in old.Settlements) if (!e.Settlements.Contains(st0)) e.Settlements.Add(st0);
                        // rulers already due to speak about it still have their say on the new chapter
                        foreach (var kv in old.Engagement) if (!e.Engagement.ContainsKey(kv.Key)) e.Engagement[kv.Key] = kv.Value;
                        State.Events.Remove(old);
                        // The earlier chapter stays in the news under an id of its own ("ev123#1"), so the story can be
                        // read from its first card on. The newest chapter always carries the plain event id.
                        int oldChapter = old.Chapter > 0 ? old.Chapter : (old.History?.Count ?? 0) + 1;
                        var prev = NewsStore.Find(old.Id);
                        if (prev != null)
                        {
                            if (prev.Chapter > 0) oldChapter = prev.Chapter;
                            prev.StoryId = old.Id;
                            prev.Chapter = oldChapter;
                            prev.Id = old.Id + "#" + oldChapter;
                        }
                        e.Chapter = oldChapter + 1;
                        Log.Info($"[world] continues story «{old.Title}» (chapter {e.Chapter}, {e.History.Count} previous chapter(s) remembered)");
                    }
                }
                var strangers = new List<string>();
                if (x["kingdoms_involved"] is JArray ks)
                {
                    var named = ks.Select(k => FindKingdom(k?.ToString())?.StringId).Where(id => id != null).ToList();
                    foreach (var id in allowed == null ? named : FactCheck.FilterKingdoms(named, allowed, strangers))
                        if (!e.Kingdoms.Contains(id)) e.Kingdoms.Add(id);
                }
                if (x["settlements_involved"] is JArray ss)
                    foreach (var s in ss) { var st = OrderSystem.FindSettlement(s?.ToString()); if (st != null && !e.Settlements.Contains(st.StringId)) e.Settlements.Add(st.StringId); }
                if (x["kingdom_engagement"] is JObject eng)
                    foreach (var p in eng.Properties())
                    {
                        var kg = FindKingdom(p.Name);
                        if (kg == null || kg.Leader == Hero.MainHero) continue;      // the player speaks when they want to
                        // a crown the real event has nothing to do with gets no turn to speak about it
                        if (allowed != null && FactCheck.FilterKingdoms(new[] { kg.StringId }, allowed, strangers).Count == 0) continue;
                        if (!e.Kingdoms.Contains(kg.StringId)) e.Kingdoms.Add(kg.StringId);
                        int chance = 0;
                        try { chance = (int?)p.Value ?? 0; } catch { }
                        e.Engagement[kg.StringId] = Math.Max(0, Math.Min(100, chance));
                    }
                if (strangers.Count > 0) Log.Info($"[world] «{e.Title}»: kingdoms unrelated to the real event, discarded: {string.Join(", ", strangers)}");
                // From conversations only the main event (the first one that calls on a crown) gives rulers a turn
                if (mode == "dialogue" && e.Engagement.Count > 0)
                {
                    if (engaged) { Log.Info($"[world] «{e.Title}»: another event of the same talk already calls on the crowns, its engagement is dropped"); e.Engagement.Clear(); }
                    engaged = true;
                }
                // A sovereign's death card says who follows him, as the game has it right now
                if (mode == "death" && reactTo != null)
                    foreach (var tr in reactTo)
                    {
                        string line = SuccessionLocal(tr);
                        if (line.Length > 0 && !e.Text.Contains(line)) e.Text = e.Text.TrimEnd() + "\n\n" + line;
                    }
                // A reaction left with no kingdom is local talk. With importance 3 or 4 and no kingdom the news would
                // reach every court in the world, so it is held at 2: only the place it names hears of it.
                if (allowed != null && e.Kingdoms.Count == 0 && e.Importance > 2)
                {
                    Log.Info($"[world] «{e.Title}»: no kingdoms tied to the event, importance {e.Importance} → 2");
                    e.Importance = 2;
                }
                Publish(e);
                published++;
                titles?.Add(e.Title);
                if (x["economic_effects"] is JArray fx) foreach (var f in fx.OfType<JObject>().Take(4)) AddEffect(e, f, allowed);
                if (x["clan_effects"] is JArray cfx) foreach (var f in cfx.OfType<JObject>().Take(2)) AddClanEffect(e, f);
                // What's behind the event, known only to a few
                if (S.Get.StorySecrets && x["secret"] is JObject sec)
                    StorySecrets.Add(sec, e.Kingdoms.Select(FindKingdom).FirstOrDefault(k => k != null), "event");
                if (x["disease"] is JObject dis) { Diseases.FromEvent(dis); NoteDisease(e, dis); }
                var rebel = (string)(x["clan_rebellion"]?.Type == JTokenType.String ? x["clan_rebellion"] : null);
                if (!string.IsNullOrWhiteSpace(rebel)) Diplomacy.Rebellion(rebel);
            }
            return published;
        }

        // ---- names, owners and reach: what an event is checked against before it is published

        /// <summary>Every real name in the world (with its Soft form), every word of them, and who holds each place. Built once per batch.</summary>
        private sealed class WorldNames
        {
            public readonly List<KeyValuePair<string, string>> All = new List<KeyValuePair<string, string>>();
            public readonly HashSet<string> Words = new HashSet<string>();
            public readonly Dictionary<string, string> Owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Places under siege or being raided right now (a realm may set out to liberate its own).</summary>
            public readonly HashSet<string> Threatened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Every town, castle and village with its holder and whether it has a harbour.</summary>
            public readonly List<PlaceFact> Places = new List<PlaceFact>();
            /// <summary>The towns and castles that really changed hands lately.</summary>
            public readonly List<OwnerChange> Changes = new List<OwnerChange>();
            /// <summary>Names a word written wrong may be set to from the whole world: places, realms, cultures and clans.</summary>
            public readonly List<string> Global = new List<string>();
            /// <summary>Words of living lords' names that are no place, realm or clan word (lowercase).</summary>
            public readonly HashSet<string> People = new HashSet<string>();
            /// <summary>Other words a chronicle may write capitalised without making anything up: the names of every
            /// hero alive or dead (notables and wanderers too), of every clan (bandits too) and of every troop (lowercase).</summary>
            public readonly HashSet<string> Others = new HashSet<string>();
            /// <summary>Whether any town or castle has a harbour (none without the naval content: then no port is checked).</summary>
            public bool AnyPort;
        }

        /// <summary>
        /// Who holds each town, castle and village now (name to kingdom id) and the places under siege or being raided,
        /// for checking a text other than an event against the world (a ruler's statement).
        /// </summary>
        internal static void PlaceOwners(out Dictionary<string, string> owners, out HashSet<string> threatened)
        {
            owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            threatened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in Settlement.All)
            {
                if (st == null || !(st.IsTown || st.IsCastle || st.IsVillage)) continue;
                string name = st.Name?.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (st.MapFaction is Kingdom k && !owners.ContainsKey(name)) owners[name] = k.StringId;
                try
                {
                    if (st.IsUnderSiege || (st.IsVillage && st.Village != null && st.Village.VillageState != Village.VillageStates.Normal)) threatened.Add(name);
                }
                catch { }
            }
        }

        private static WorldNames BuildNames()
        {
            var n = new WorldNames();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string s)
            {
                s = s?.Trim();
                if (string.IsNullOrEmpty(s) || s.IndexOf('{') >= 0 || !seen.Add(s)) return;
                string soft = FactCheck.Soft(s);
                if (soft.Trim().Length < 3) return;
                n.All.Add(new KeyValuePair<string, string>(s, soft));
                foreach (var w in FactCheck.NameWords(s)) n.Words.Add(w.ToLowerInvariant());
            }
            foreach (var st in Settlement.All)
            {
                if (st == null || !(st.IsTown || st.IsCastle || st.IsVillage)) continue;
                string name = st.Name?.ToString();
                Add(name);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    bool port = !st.IsVillage && Facts.HasPort(st);
                    n.Places.Add(new PlaceFact { Name = name, Kind = st.IsTown ? "town" : st.IsCastle ? "castle" : "village", Owner = (st.MapFaction as Kingdom)?.StringId ?? "", Port = port });
                    n.Global.Add(name);
                    if (port) n.AnyPort = true;
                }
                if (!string.IsNullOrWhiteSpace(name) && st.MapFaction is Kingdom k && !n.Owners.ContainsKey(name)) n.Owners[name] = k.StringId;
                try
                {
                    if (!string.IsNullOrWhiteSpace(name) && (st.IsUnderSiege || (st.IsVillage && st.Village != null && st.Village.VillageState != Village.VillageStates.Normal)))
                        n.Threatened.Add(name);
                }
                catch { }
            }
            foreach (var k in Kingdoms) { Add(k.Name?.ToString()); Add(k.InformalName?.ToString()); Add(k.Culture?.Name?.ToString()); }
            foreach (var c in Clan.All) if (c != null && !c.IsEliminated && !c.IsBanditFaction) Add(c.Name?.ToString());
            try { foreach (var cu in TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObjectTypeList<CultureObject>()) if (cu != null) Add(cu.Name?.ToString()); }
            catch (Exception ex) { Log.Error("[world] culture names", ex); }
            // what a name written wrong may become: everything but people (too many, too short and too alike)
            var notPeople = new HashSet<string>(n.Words);
            foreach (var kv in n.All) if (!n.Global.Contains(kv.Key)) n.Global.Add(kv.Key);
            foreach (var h in Hero.AllAliveHeroes) if (h != null && h.IsLord) { Add(h.Name?.ToString()); Add(h.FirstName?.ToString()); }
            foreach (var h in Hero.AllAliveHeroes)
            {
                if (h == null || !h.IsLord) continue;
                foreach (var w in FactCheck.NameWords(h.Name?.ToString()).Concat(FactCheck.NameWords(h.FirstName?.ToString())))
                {
                    string low = w.ToLowerInvariant();
                    if (!notPeople.Contains(low) && !FactCheck.IsCommon(low)) n.People.Add(low);
                }
            }
            try
            {
                void Other(TaleWorlds.Localization.TextObject t) { foreach (var w in FactCheck.NameWords(t?.ToString())) n.Others.Add(w.ToLowerInvariant()); }
                foreach (var h in Hero.AllAliveHeroes.Concat(Hero.DeadOrDisabledHeroes)) if (h != null) { Other(h.Name); Other(h.FirstName); }
                foreach (var c in Clan.All) if (c != null) Other(c.Name);
                foreach (var ch in CharacterObject.All) if (ch != null && !ch.IsHero) Other(ch.Name);
            }
            catch (Exception ex) { Log.Error("[world] other names", ex); }
            try
            {
                double now = CampaignTime.Now.ToDays;
                foreach (var c in History.RecentChanges(Facts.FiefCheckDays))
                    if (c.Place != null && (c.Place.IsTown || c.Place.IsCastle))
                        n.Changes.Add(new OwnerChange { Place = c.Place.Name.ToString(), From = c.FromKingdom ?? "", To = c.ToKingdom ?? "", DaysAgo = now - c.Day });
            }
            catch (Exception ex) { Log.Error("[world] recent changes of hands for the checks", ex); }
            return n;
        }

        /// <summary>
        /// Sets right a place, realm or person the title, the text or the summary writes slightly wrong: "Opor" in the
        /// title of an event whose text and places say Omor. The title is read against the names the text, the summary
        /// and the event's own places and kingdoms use; the text and the summary against each other and those.
        /// </summary>
        private static void FixEventNames(WorldEvent e, JObject x, WorldNames names)
        {
            var facts = new List<string>();
            void Place(JToken t) { var st = t != null && t.Type == JTokenType.String ? OrderSystem.FindSettlement((string)t) : null; if (st != null) facts.Add(st.Name.ToString()); }
            if (x["settlements_involved"] is JArray ss) foreach (var s in ss) Place(s);
            Place(x["target"]);
            foreach (var t in new[] { x["actor"] }.Concat(x["kingdoms_involved"] is JArray ks ? ks.ToArray() : new JToken[0]))
            {
                var kg = t != null && t.Type == JTokenType.String ? FindKingdom((string)t) : null;
                if (kg != null) { facts.Add(kg.Name?.ToString()); facts.Add(kg.InformalName?.ToString()); }
            }
            List<string> Used(string text)
            {
                string soft = FactCheck.Soft(text);
                return names.All.Where(n => soft.Contains(n.Value)).Select(n => n.Key).ToList();
            }
            var inText = Used(e.Text);
            var inSummary = Used(e.SummaryEn);
            var changes = new List<string>();
            string before = e.Title;
            e.Title = FactCheck.FixNames(e.Title, facts.Concat(inText).Concat(inSummary), names.Words, e.Text + " " + e.SummaryEn, changes);
            e.Text = FactCheck.FixNames(e.Text, facts.Concat(inSummary), names.Words, e.SummaryEn, changes);
            e.SummaryEn = FactCheck.FixNames(e.SummaryEn, facts.Concat(inText), names.Words, e.Text, changes);
            if (changes.Count > 0) Log.Info($"[world] «{before}»: names set right against the event's own: {string.Join(", ", changes)}");
            // Then against every place, realm, culture and clan of the world: a name written wrong in all three texts
            // alike ("Asinai" for Aserai, "Praven" for Pravend) has nothing of its own to be set right against
            var global = new List<string>();
            e.Title = FactCheck.FixNamesGlobal(e.Title, names.Global, names.Words, global);
            e.Text = FactCheck.FixNamesGlobal(e.Text, names.Global, names.Words, global);
            e.SummaryEn = FactCheck.FixNamesGlobal(e.SummaryEn, names.Global, names.Words, global);
            if (global.Count > 0) Log.Info($"[world] «{before}»: names set right against the whole world: {string.Join(", ", global.Distinct())}");
        }

        /// <summary>
        /// What the event says about places that the world denies: a town or castle that fell or was taken without
        /// changing hands, a place called a port that has none, a living lord written as a place, a clan or a place
        /// with a made-up name. Also a lord given as one of the event's settlements. null when fine.
        /// </summary>
        private static string GroundingContradiction(WorldEvent e, JObject x, WorldNames names, FactModel model)
        {
            // a person listed as a place of the event, or as the place an effect or an outbreak strikes
            var listed = new List<string>();
            if (x["settlements_involved"] is JArray ss) listed.AddRange(ss.Select(Str));
            listed.Add(Str(x["target"]));
            if (x["economic_effects"] is JArray fx) listed.AddRange(fx.OfType<JObject>().Select(f => Str(f["settlement"])));
            if (x["disease"] is JObject dis) listed.Add(Str(dis["settlement"]));
            foreach (var s in listed)
            {
                if (string.IsNullOrWhiteSpace(s) || OrderSystem.FindSettlement(s) != null) continue;
                var words = FactCheck.NameWords(s).Select(w => w.ToLowerInvariant()).ToList();
                if (words.Count > 0 && words.All(names.People.Contains)) return $"gives {s.Trim()} as a settlement: {s.Trim()} is a person, not a place";
            }
            var texts = new[] { e.Title, e.Text, e.SummaryEn };
            foreach (var t in texts)
            {
                string bad = FactCheck.CheckCaptureClaims(t, names.Places, names.Changes, model, Facts.FiefCheckDays)
                             ?? (names.AnyPort ? FactCheck.CheckPortClaims(t, names.Places) : null)
                             ?? FactCheck.CheckHeroAsPlace(t, names.People);
                if (bad != null) return bad;
            }
            string siege = SiegeContradiction(e);
            if (siege != null) return siege;
            // titles may be written with every word capitalised, so only the text and the summary are read for made-up names
            return FactCheck.CheckInventedNames(e.Text, names.Words, names.People) ?? FactCheck.CheckInventedNames(e.SummaryEn, names.Words, names.People)
                   // any other made-up name ("burned Varmonath farms"), read in the English summary alone
                   ?? FactCheck.CheckStrayNames(e.SummaryEn, names.Words, names.People, names.Others)
                   ?? TradeAcrossWar(e, x) ?? AllianceAmongAllies(e, x);
        }

        // ---- open trade between realms at war

        private static readonly System.Text.RegularExpressions.Regex TradeTies = new System.Text.RegularExpressions.Regex(
            @"\b(trade (deals?|agreements?|pacts?|accords?|routes?|ties|partnership)|trading partners?|(trade|trades|trading|commerce) (with|between)"
            + @"|open(s|ed|ing)? (up )?(its |their |the )?(ports?|markets?|roads?|borders?|mines?|gates?|harbou?rs?|routes?) to"
            + @"|let(s|ting)? [^.;]{0,60}\bthrough|welcom\w+|allow(s|ed|ing)? [^.;]{0,40}\b(caravans?|merchants?|traders?|goods|trade)"
            + @"|buy(s|ing)? [^.;]{0,30}\bfrom|sell(s|ing)? [^.;]{0,30}\bto|resum\w+ (trade|commerce)|exports? to|imports? from)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        // Next to it, these make it the war cutting trade, or trade that crosses the lines in secret
        private static readonly System.Text.RegularExpressions.Regex TradeAgainst = new System.Text.RegularExpressions.Regex(
            @"\b(smuggl\w*|contraband|black market|illicit|secret\w*|covert\w*|bribe\w*|cuts?|cutting|halt\w*|bans?|banned|embargo\w*|disrupt\w*|block\w*"
            + @"|seiz\w*|stops?|stopped|closes?|closed|closing|suspend\w*|chok\w*|strangl\w*|raid\w*|plunder\w*|loot\w*|refus\w*|forbid\w*|forbade)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// The English summary has two realms at war trading in the open ("Sturgia lets Khuzait salt caravans through
        /// its ports"). The realms are the ones the summary names, or the event's two when it names fewer. Smuggling, a
        /// secret deal or the war cutting trade are fine. null when fine.
        /// </summary>
        private static string TradeAcrossWar(WorldEvent e, JObject x)
        {
            string s = e.SummaryEn ?? "";
            if (s.Length == 0 || !TradeTies.IsMatch(s) || TradeAgainst.IsMatch(s)) return null;
            var pair = NamedPair(s, x);
            if (pair == null || !pair[0].IsAtWarWith(pair[1])) return null;
            return $"has {pair[0].Name} and {pair[1].Name} trading in the open while they are at war: a war cuts trade between them (only smugglers or a secret deal cross the lines, and the text must say so)";
        }

        /// <summary>
        /// The two realms an English text is about: the ones it names, or the event's two when it names fewer. null
        /// when it is not exactly two, since with a third named the deal or the war may be with someone else
        /// ("Sturgia opens its markets to the Aserai while its war with Khuzait drags on").
        /// </summary>
        private static List<Kingdom> NamedPair(string s, JObject x)
        {
            var alive = Kingdoms.Where(k => k != null && !k.IsEliminated).ToList();
            // a short name that is part of another realm's name ("Empire") says nothing about which one
            bool Ambiguous(Kingdom k, string n) => alive.Any(o => o != k && (o.Name?.ToString() ?? "").IndexOf(n.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            var named = alive.Where(k => new[] { k.Name?.ToString(), k.InformalName?.ToString() }
                .Any(n => !string.IsNullOrWhiteSpace(n) && !Ambiguous(k, n) && System.Text.RegularExpressions.Regex.IsMatch(s, @"\b" + System.Text.RegularExpressions.Regex.Escape(n.Trim()),
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))).ToList();
            if (named.Count < 2 && x["kingdoms_involved"] is JArray ks)
            {
                var involved = ks.Select(t => t != null && t.Type == JTokenType.String ? FindKingdom((string)t) : null).Where(k => k != null && !k.IsEliminated).Distinct().ToList();
                if (involved.Count == 2) named = involved;
            }
            return named.Count == 2 ? named : null;
        }

        // ---- an alliance offered to an ally

        private static readonly System.Text.RegularExpressions.Regex AllianceOffer = new System.Text.RegularExpressions.Regex(
            @"\b(offer\w*|propos\w*|seek\w*|sought|court\w*|request\w*|ask\w*|woo\w*|sue\w*|forg\w*|seal\w*|form\w*)\b[^.;]{0,40}\b(an? |new |an? new )(alliance|pact|league)\b"
            + @"|\b(alliance|pact) (is |was )?(offered|proposed|sought|forged|sealed|formed)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        // the alliance they have, renewed, reaffirmed or called on: fine
        private static readonly System.Text.RegularExpressions.Regex AllianceKept = new System.Text.RegularExpressions.Regex(
            @"\b(renew\w*|reaffirm\w*|extend\w*|strengthen\w*|honou?r\w*|invok\w*|call\w* (on|upon)|existing|old|standing)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// The title or the English summary has a realm offering, seeking or sealing a new alliance with a realm it is
        /// already allied with ("Northern Empire offers Sturgia an alliance"). Renewing or calling on the alliance they
        /// have reads "the alliance", "their pact", and is fine. null when fine.
        /// </summary>
        private static string AllianceAmongAllies(WorldEvent e, JObject x)
        {
            foreach (var s in new[] { e.SummaryEn ?? "", e.Title ?? "" })
            {
                if (s.Length == 0 || !AllianceOffer.IsMatch(s) || AllianceKept.IsMatch(s)) continue;
                var pair = NamedPair(s, x);
                if (pair != null && Diplomacy.Allied(pair[0], pair[1]))
                    return $"has {pair[0].Name} and {pair[1].Name} seeking or making an alliance, and they are already allies: write about the alliance they have (calling on it, straining it, honouring it) instead";
            }
            return null;
        }

        private static string Str(JToken t) => t != null && t.Type == JTokenType.String ? (string)t : "";

        // A siege going on, in the languages of the game (enough to catch it in the text or the English summary)
        private static readonly System.Text.RegularExpressions.Regex SiegeWords = new System.Text.RegularExpressions.Regex(
            @"\b(siege|sieges|besieg\w*|beleaguer\w*|asedi\w*|sitiad\w*|si[eè]ge|assi[eé]g\w*|assedi\w*|belager\w*)\b|осад\w*|围城|攻城",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        // Next to it, these make it a threat, a plan, a fear or a preparation, which is fine at peace
        private static readonly System.Text.RegularExpressions.Regex SiegeHedges = new System.Text.RegularExpressions.Regex(
            @"\b(threat\w*|prepar\w*|plan\w*|fear\w*|would|could|might|may|if|ready|readies|engines?|equipment|rumou?r\w*|talk of|warn\w*|amenaz\w*|prepar\w*|plane\w*|teme\w*|temor|miedo|podr\w*|si|listos?|m[aá]quinas|rumor\w*|advierte\w*|ingenios)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// A siege written as going on when none of the event's realms is at war and none of its places is under siege:
        /// "Vlandia's siege lines" between realms at peace. A siege threatened, feared or prepared is fine. null when fine.
        /// </summary>
        private static string SiegeContradiction(WorldEvent e)
        {
            var realms = e.Kingdoms.Select(FindKingdom).Where(k => k != null).ToList();
            if (realms.Count == 0) return null;
            if (realms.Any(k => Kingdoms.Any(o => o != k && k.IsAtWarWith(o)))) return null;
            if (e.Settlements.Select(Settlement.Find).Any(st => st != null && st.IsUnderSiege)) return null;
            foreach (var t in new[] { e.Title, e.Text, e.SummaryEn })
            {
                if (string.IsNullOrWhiteSpace(t)) continue;
                foreach (var sentence in System.Text.RegularExpressions.Regex.Split(t, @"(?<=[.!?;])\s+"))
                {
                    if (!SiegeWords.IsMatch(sentence) || SiegeHedges.IsMatch(sentence)) continue;
                    return $"writes of a siege going on («{(sentence.Length > 90 ? sentence.Substring(0, 90) + "…" : sentence.Trim())}»), but {string.Join(", ", realms.Select(k => k.Name.ToString()))} {(realms.Count == 1 ? "is" : "are")} at war with nobody and no place of the event is under siege: at peace there are threats, patrols and border posts, never sieges";
                }
            }
            return null;
        }

        /// <summary>A realm the summary, the text or a reason sets out to recover a place it already holds, or a place said to be held by the wrong realm.</summary>
        private static string OwnershipContradiction(WorldEvent e, JObject x, WorldNames names, FactModel model)
        {
            var texts = new List<string> { e.SummaryEn, e.Text, Str(x["update_reason"]) };
            if (x["economic_effects"] is JArray fx) foreach (var f in fx.OfType<JObject>()) texts.Add(Str(f["reason"]));
            if (x["clan_effects"] is JArray cfx) foreach (var f in cfx.OfType<JObject>()) texts.Add(Str(f["reason"]));
            foreach (var t in texts)
            {
                string bad = FactCheck.CheckOwnership(t, names.Owners, model, names.Threatened);
                if (bad != null) return bad;
            }
            return null;
        }

        private static readonly string[] MilitaryStems =
            { "raid", "burn", "torch", "besieg", "siege", "pillag", "ravag", "plunder", "sack", "incursion", "invad", "invasion", "provocat", "skirmish", "assault", "march", "army", "armies", "warband", "attack" };

        /// <summary>
        /// A military event (a raid, fields burnt, a siege, an army on the march, a border provocation) whose acting
        /// kingdom cannot reach the place it strikes: not on its border nor near its lands, with no army of its own
        /// there and no siege of its own. The acting kingdom is "actor" when the AI gives it; otherwise any kingdom of the
        /// event that neither holds the place nor is allied with whoever does, and then the event stands if any of them
        /// reaches any of its places. The place struck is "target" when given, otherwise the event's places.
        /// </summary>
        private static string OutOfReach(WorldEvent e, JObject x)
        {
            var words = FactCheck.Soft(e.SummaryEn).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool military = e.Type == "military" || words.Any(w => MilitaryStems.Any(m => w.StartsWith(m, StringComparison.Ordinal)));
            if (!military) return null;
            var actor = FindKingdom(Str(x["actor"]));
            var involved = x["kingdoms_involved"] is JArray ks ? ks.Select(k => FindKingdom(k?.ToString())).Where(k => k != null).Distinct().ToList() : new List<Kingdom>();
            var targets = new List<Settlement>();
            void AddTarget(string s)
            {
                var st = string.IsNullOrWhiteSpace(s) ? null : OrderSystem.FindSettlement(s);
                if (st != null && (st.IsTown || st.IsCastle || st.IsVillage) && !targets.Contains(st)) targets.Add(st);
            }
            AddTarget(Str(x["target"]));
            // With a known actor every place of the event counts, so a near "target" cannot cover a far strike; without
            // one, the event's places are only looked at when no target is named (they may be the actor's own towns)
            if ((actor != null || targets.Count == 0) && x["settlements_involved"] is JArray ss) foreach (var s in ss) AddTarget(s?.ToString());
            var far = new List<string>();
            foreach (var st in targets)
            {
                if (!(st.MapFaction is Kingdom owner)) continue;
                var actors = actor != null ? new List<Kingdom> { actor } : involved.Where(k => k != owner && !Diplomacy.Allied(k, owner)).ToList();
                actors.Remove(owner);
                if (actors.Count == 0 || actors.Any(k => Diplomacy.Allied(k, owner))) continue;
                // a place is fine when some acting kingdom reaches it; the event stands only if every struck place is
                if (actors.Any(k => InReach(st, k))) { if (actor == null) return null; continue; }      // without an actor, one place within reach is enough
                foreach (var k in actors)
                {
                    int r = Facts.Reach(st, k, out _);
                    far.Add($"{k.StringId} at {st.Name} ({owner.StringId}, {(r >= 3 ? "out of its reach altogether" : "far from its lands")})");
                }
            }
            if (far.Count == 0) return null;
            return $"has a kingdom strike a place its armies cannot reach, with no army of its own near it: {string.Join("; ", far)}";
        }

        /// <summary>The place lies on the kingdom's border or near its lands, or an army or lord of that kingdom stands by it, or besieges it.</summary>
        private static bool InReach(Settlement st, Kingdom k)
        {
            if (st == null || k == null || st.MapFaction == k) return true;
            int r = Facts.Reach(st, k, out _);
            if (r < 0 || r <= 1) return true;
            try
            {
                if (st.IsUnderSiege && st.SiegeEvent?.BesiegerCamp?.LeaderParty?.MapFaction == k) return true;
                float near = NearDistance();
                if (near <= 0f) return false;
                var p = st.GetPosition2D;
                foreach (var mp in MobileParty.All)
                    if (mp != null && mp.IsActive && mp.IsLordParty && mp.MapFaction == k && mp.GetPosition2D.Distance(p) <= near) return true;
            }
            catch (Exception ex) { Log.Error("[world] armies near a place", ex); }
            return false;
        }

        private static float _span = -1f;
        private static int _spanDay = -1;
        private static Campaign _spanFor;

        /// <summary>A tenth of the map across, from the towns and castles: the "on its border" distance of Facts.Reach.</summary>
        private static float NearDistance()
        {
            int day = (int)CampaignTime.Now.ToDays;
            if (day != _spanDay || _spanFor != Campaign.Current || _span < 0f)
            {
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                foreach (var st in Settlement.All)
                {
                    if (st == null || !(st.IsTown || st.IsCastle)) continue;
                    var p = st.GetPosition2D;
                    minX = Math.Min(minX, p.x); maxX = Math.Max(maxX, p.x); minY = Math.Min(minY, p.y); maxY = Math.Max(maxY, p.y);
                }
                _span = maxX > minX ? (float)Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY)) : 0f;
                _spanDay = day; _spanFor = Campaign.Current;
            }
            return _span * 0.10f;
        }

        private static readonly Tpl TReach = new Tpl("dynamic_events_generator/reach.txt",
@"## Within reach of each kingdom (right now)
For each kingdom, the towns and castles of OTHER realms on its border or near its lands, nearest first, with the id of the realm that holds them; their villages lie by them. A military development (a raid, fields burnt, a siege, an army on the march, a border provocation) may only strike a place within reach of the kingdom whose forces act, its own lands, or a place where an army of it stands right now: anything farther lies beyond the reach of its armies and the event is thrown away. For such an event also give ""actor"": the id of the kingdom whose forces act, and ""target"": the name of the place they strike.
Look up who holds a place before writing that a realm must recover, retake, reclaim or liberate it, or that it lost it: a realm never recovers what it already holds, and an event that says so, in its text or in a reason, is thrown away.
{list}");

        // Most the list may add to the prompt. The kingdoms in keep always stay
        private const int ReachBudget = 2500;

        private static string ReachBlock(ICollection<string> keep)
        {
            var lines = new List<KeyValuePair<string, string>>();
            foreach (var k in Kingdoms.OrderByDescending(x => x.CurrentTotalStrength))
            {
                var near = new List<Tuple<float, string>>();
                foreach (var st in Settlement.All)
                {
                    if (st == null || !(st.IsTown || st.IsCastle) || !(st.MapFaction is Kingdom o) || o == k) continue;
                    int r = Facts.Reach(st, k, out float gap);
                    if (r < 0 || r > 1) continue;
                    near.Add(Tuple.Create(gap, $"{st.Name} ({o.StringId})"));
                }
                string list = near.Count > 0 ? string.Join(", ", near.OrderBy(t => t.Item1).Take(8).Select(t => t.Item2))
                            : k.Fiefs.Count > 0 ? "no town or castle of another realm" : "it holds no land: only where its armies stand";
                lines.Add(new KeyValuePair<string, string>(k.StringId, $"- {k.Name} [{k.StringId}]: {list}"));
            }
            int total = lines.Sum(l => l.Value.Length + 1);
            for (int i = lines.Count - 1; i >= 0 && total > ReachBudget; i--)
            {
                if (keep != null && keep.Contains(lines[i].Key)) continue;
                total -= lines[i].Value.Length + 1;
                lines.RemoveAt(i);
            }
            return TReach.Format("list", string.Join("\n", lines.Select(l => l.Value)));
        }

        // ---- the succession of a dead sovereign, read from the game when the death is told

        /// <summary>The kingdom a ruler's death news is about, when the dead was its ruler (importance 4).</summary>
        private static Kingdom RealmOfDeadRuler(Trigger t)
        {
            var n = t?.News;
            if (n == null || n.Type != "death" || n.Importance < 4) return null;
            foreach (var id in n.Kingdoms)
            {
                var k = Campaign.Current?.Kingdoms.FirstOrDefault(x => x.StringId == id);
                if (k != null) return k;
            }
            return null;
        }

        /// <summary>A new ruler being elected right now in this realm.</summary>
        private static bool Electing(Kingdom k)
        {
            try { return k.UnresolvedDecisions.Any(d => d != null && d.GetType().Name.IndexOf("KingSelection", StringComparison.Ordinal) >= 0); }
            catch { return false; }
        }

        /// <summary>For the prompt: who follows a dead sovereign (English), or empty.</summary>
        private static string SuccessionNote(Trigger t)
        {
            try
            {
                var k = RealmOfDeadRuler(t);
                if (k == null) return "";
                string dead = Hero.Find(t.News.Heroes.FirstOrDefault() ?? "")?.Name?.ToString();
                if (k.IsEliminated) return " Succession: the realm did not survive its ruler.";
                if (Electing(k)) return " Succession: undecided; the lords of the realm are electing a new ruler.";
                if (k.Leader != null && k.Leader.IsAlive && k.Leader.Name?.ToString() != dead) return $" Succession: {k.Leader.Name} of clan {k.RulingClan?.Name} now rules {k.Name}.";
                return " Succession: undecided; the realm awaits it.";
            }
            catch { return ""; }
        }

        /// <summary>For the player's card: who follows a dead sovereign, in the player's language, or empty.</summary>
        public static string SuccessionLocal(Trigger t)
        {
            try
            {
                var k = RealmOfDeadRuler(t);
                if (k == null) return "";
                string dead = Hero.Find(t.News.Heroes.FirstOrDefault() ?? "")?.Name?.ToString();
                if (k.IsEliminated) return L.F("DAI_e7b1d807", $"Sucesión: el reino de {k.Name} no sobrevive a su soberano.");
                if (Electing(k)) return L.F("DAI_e7b1d808", $"Sucesión: los señores de {k.Name} eligen un nuevo soberano.");
                if (k.Leader != null && k.Leader.IsAlive && k.Leader.Name?.ToString() != dead) return L.F("DAI_e7b1d809", $"Sucesión: {k.Leader.Name} reina ahora en {k.Name}.");
                return L.F("DAI_e7b1d80a", $"Sucesión: {k.Name} espera a su nuevo soberano.");
            }
            catch { return ""; }
        }

        private const int OpenStoryDays = 45, InstantFactor = 6;

        /// <summary>Recent world events the chronicler may carry on, with what was told before.</summary>
        private static string OpenStories()
        {
            try
            {
                double now = CampaignTime.Now.ToDays;
                var open = State.Events.Where(e => e.Source == "world" && now - e.Day <= OpenStoryDays).OrderByDescending(e => e.Day).Take(6).ToList();
                if (open.Count == 0) return "(none)";
                var sb = new StringBuilder();
                foreach (var e in open)
                {
                    sb.Append($"- id {e.Id}, {(int)(now - e.Day)} day(s) ago: {(string.IsNullOrWhiteSpace(e.SummaryEn) ? e.Title : e.SummaryEn)}");
                    if (!string.IsNullOrWhiteSpace(e.UpdateReason)) sb.Append($" (this chapter came because: {e.UpdateReason})");
                    if (e.History != null && e.History.Count > 0)
                        sb.Append(" Before that: " + string.Join(" Then: ", e.History.Select(h => h.Substring(h.IndexOf('|') + 1))));
                    sb.AppendLine();
                }
                return sb.ToString().TrimEnd();
            }
            catch { return "(none)"; }
        }

        public static string Clean(string s, int max)
        {
            s = (s ?? "").Replace("\"", "»").Replace("{", "(").Replace("}", ")").Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        /// <summary>Stores the event and turns it into news, so NPCs learn about it depending on their reach.</summary>
        public static void Publish(WorldEvent e)
        {
            State.Events.Add(e);
            while (State.Events.Count > 150) State.Events.RemoveAt(0);
            NewsStore.Add(new NewsItem
            {
                Id = e.Id,      // effects store EventId = e.Id, and Books looks them up by the news id
                Type = "event_" + e.Type, Importance = e.Importance, Text = string.IsNullOrWhiteSpace(e.SummaryEn) ? e.Title : e.SummaryEn,
                TitleEs = e.Title, TextEs = e.Text, Kingdoms = e.Kingdoms.ToList(), SettlementId = e.Settlements.FirstOrDefault(),
                StoryId = e.Chapter > 1 ? e.Id : null, Chapter = e.Chapter > 1 ? e.Chapter : 0,
            });
            Log.Info($"[world] event [{e.Type}, imp {e.Importance}]: {e.Title}");
            if (e.Chapter <= 1 && S.Get.EventImages) EventPicture(e);
            if (e.Importance < S.Get.WorldEventNotifyImportance) return;
            // A new chapter of a story already told comes in orange, a new story in cyan
            if (e.Chapter > 1) Say(L.F("DAI_e7b1cb00", $"La historia sigue: {e.Title}"), StoryColor);
            else Say(L.F("DAI_ee278059", $"Se cuenta por Calradia: {e.Title}"), Colors.Cyan);
        }

        private static readonly Color StoryColor = Color.FromUint(0xFFE8963Cu);

        /// <summary>
        /// A picture for a new event's card (a later chapter keeps the first one's). The realms go with their banner
        /// colours and the people the text names with their looks. Failing only leaves the card without a picture.
        /// </summary>
        private static void EventPicture(WorldEvent e)
        {
            try
            {
                if (!SceneImages.EnabledFor(SceneImages.Kind.Event)) return;
                var realms = e.Kingdoms.Select(FindKingdom).Where(k => k != null).ToList();
                string Hex(uint c) => $"#{(c >> 16) & 0xFF:X2}{(c >> 8) & 0xFF:X2}{c & 0xFF:X2}";
                string colours = realms.Count == 0 ? "none named" : string.Join("; ", realms.Select(k => $"{k.Name} ({k.Culture?.Name}): {Hex(k.Color)} and {Hex(k.Color2)}"));
                string place = string.Join(", ", e.Settlements.Select(Settlement.Find).Where(s => s != null)
                    .Select(s => $"{s.Name} ({(s.IsTown ? "a walled town" : s.IsCastle ? "a castle" : s.IsVillage ? "a village" : "a place")} of the {s.Culture?.Name} people)"));
                string desc = (e.Text ?? "").Trim();
                if (desc.Length > 1200) desc = desc.Substring(0, 1200);
                string body = $"Type: {e.Type}\nRealms and their banner colours: {colours}\n" + (place.Length > 0 ? $"Where: {place}\n" : "") + "Event:\n" + desc
                              + (string.IsNullOrWhiteSpace(e.SummaryEn) ? "" : "\nIn short: " + e.SummaryEn);
                string people = SceneImages.EventPeople(e.Title + " " + e.Text, realms, out var eventHeroes);
                int session = Session;
                string id = e.Id;
                SceneImages.RequestEvent(e.Title, body, people, file =>
                {
                    if (session != Session || string.IsNullOrEmpty(file)) return;
                    // the story may have moved on meanwhile: its first card is then "id#1"
                    var n = NewsStore.Find(id + "#1") ?? NewsStore.Find(id);
                    if (n == null) return;
                    n.Image = file;
                    DiplomacyAI.Memory.SaveFiles.Dirty();
                }, eventHeroes);
            }
            catch (Exception ex) { Log.Error("[world] event picture", ex); }
        }

        /// <summary>The outbreak an event just set off, kept on its news card.</summary>
        private static void NoteDisease(WorldEvent e, JObject dis)
        {
            try
            {
                var st = OrderSystem.FindSettlement((string)dis["settlement"]);
                var o = Diseases.At(st);
                var news = NewsStore.Find(e.Id);
                if (o == null || news == null || CampaignTime.Now.ToDays - o.StartDay > 0.05) return;
                news.Disease = new NewsDisease { Id = o.Id, Name = o.Name, SettlementId = st.StringId, Severity = o.Severity, Days = Math.Max(1, (int)Math.Round(o.UntilDay - o.StartDay)) };
            }
            catch (Exception ex) { Log.Error("[world] disease of an event", ex); }
        }

        private static void AddClanEffect(WorldEvent e, JObject f)
        {
            var cfg = S.Get;
            if (!cfg.EnableEconomicEffects || !cfg.EnableClanEffects) return;
            string name = Norm((string)f["clan"]);
            if (name.Length < 2) return;
            var clan = Clan.All.FirstOrDefault(c => c != null && !c.IsEliminated && (Norm(c.Name.ToString()) == name || Norm(c.StringId) == name));
            if (clan == null) return;
            int max = cfg.ClanEffectMaxPercent;
            float pct = Math.Max(-max, Math.Min(max, (float?)f["income_percent"] ?? 0f));
            if (Math.Abs(pct) < 1f) return;
            State.Effects.RemoveAll(x => x.ClanId == clan.StringId && x.EventId == e.Id);
            State.Effects.Add(new EconomicEffect
            {
                ClanId = clan.StringId, IncomePercent = pct, EventId = e.Id, Reason = Clean((string)f["reason"], 120),
                UntilDay = CampaignTime.Now.ToDays + Math.Max(1, Math.Min(cfg.EffectMaxDays, (int?)f["duration_days"] ?? 14)),
            });
            Log.Info($"[world] effect on clan {clan.Name}: income {pct:+0;-0}% ");
            if (clan == Clan.PlayerClan) Say(L.F("DAI_c81ffc1c", $"Tu clan lo nota: ingresos {pct:+0;-0} % mientras dure ({Clean((string)f["reason"], 120)})."), pct < 0 ? Colors.Red : Colors.Green);
        }

        /// <summary>How much current events push that place's market prices up or down (0.25 = +25%).</summary>
        /// <summary>Which of our price groups an item falls in.</summary>
        private static string PriceGroup(ItemObject item)
        {
            if (item == null) return "";
            if (item.IsFood) return "food";
            if (item.HasHorseComponent) return "horses";
            if (item.HasWeaponComponent) return "weapons";
            if (item.HasArmorComponent) return "armor";
            return item.IsTradeGood ? "goods" : "";
        }

        public static float PriceFactor(Settlement st, ItemObject item = null)
        {
            if (st == null || State.Effects.Count == 0) return 0f;
            double now = CampaignTime.Now.ToDays;
            float sum = 0f;
            string group = null;
            foreach (var fx in State.Effects)
            {
                if (fx.SettlementId != st.StringId || fx.UntilDay <= now) continue;
                if (fx.PricePercent != 0f)
                {
                    bool hit = true;
                    if (!string.IsNullOrEmpty(fx.PriceCategory))
                    {
                        if (group == null) group = PriceGroup(item);
                        hit = group == fx.PriceCategory;
                    }
                    if (hit) sum += fx.PricePercent;
                }
                if (fx.PriceByCategory != null && fx.PriceByCategory.Count > 0 && item != null)
                {
                    // the item's own category first, then its broad group
                    if (item.ItemCategory != null && fx.PriceByCategory.TryGetValue(item.ItemCategory.StringId, out float own)) sum += own;
                    else
                    {
                        if (group == null) group = PriceGroup(item);
                        if (group.Length > 0 && fx.PriceByCategory.TryGetValue(group, out float broad)) sum += broad;
                    }
                }
            }
            int max = S.Get.EffectMaxPricePercent;
            return Math.Max(-max, Math.Min(max, sum)) / 100f;
        }

        /// <summary>How much current events push that clan's income up or down (0.2 = +20%), and why.</summary>
        public static float ClanIncomeFactor(Clan clan, out string reason)
        {
            reason = "";
            if (clan == null || State.Effects.Count == 0) return 0f;
            double now = CampaignTime.Now.ToDays;
            float sum = 0f;
            foreach (var fx in State.Effects)
            {
                if (fx.ClanId != clan.StringId || fx.UntilDay <= now) continue;
                sum += fx.IncomePercent;
                if (reason.Length == 0) reason = fx.Reason ?? "";
            }
            int max = S.Get.ClanEffectMaxPercent;
            return Math.Max(-max, Math.Min(max, sum)) / 100f;
        }

        private static readonly HashSet<string> PriceCategories = new HashSet<string> { "food", "goods", "weapons", "armor", "horses" };

        /// <summary>How much current events push that town's tax income up or down (0.2 = +20%).</summary>
        public static float SettlementTaxFactor(Settlement st)
        {
            if (st == null || State.Effects.Count == 0) return 0f;
            double now = CampaignTime.Now.ToDays;
            float sum = 0f;
            foreach (var fx in State.Effects)
                if (fx.TaxPercent != 0f && fx.SettlementId == st.StringId && fx.UntilDay > now) sum += fx.TaxPercent;
            int max = S.Get.ClanEffectMaxPercent;
            return Math.Max(-max, Math.Min(max, sum)) / 100f;
        }

        private static List<ItemCategory> _tradeCategories;
        private static List<ItemCategory> TradeCategories()
        {
            if (_tradeCategories != null && _tradeCategories.Count > 0) return _tradeCategories;
            try
            {
                _tradeCategories = TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObjectTypeList<ItemCategory>()
                    .Where(c => c != null && c.IsValid && c.IsTradeGood && !string.IsNullOrEmpty(c.StringId)).ToList();
            }
            catch { _tradeCategories = new List<ItemCategory>(); }
            return _tradeCategories;
        }

        /// <summary>The game's trade goods, as ids the chronicler can use in price_changes.</summary>
        private static string GameCategoryList()
        {
            var ids = TradeCategories().Select(c => c.StringId).Distinct().Take(40).ToList();
            return ids.Count == 0 ? "(none listed)" : string.Join(", ", ids);
        }

        /// <summary>A price key the chronicler wrote, as a broad group, "all", a game category id, or null.</summary>
        private static string PriceKey(string raw)
        {
            string k = (raw ?? "").Trim().ToLowerInvariant().Replace(' ', '_');
            if (k.Length == 0) return null;
            if (k == "all" || k == "everything") return "all";
            if (PriceCategories.Contains(k)) return k;
            if (k == "horse" || k == "weapon") return k + "s";
            var cats = TradeCategories();
            var hit = cats.FirstOrDefault(c => c.StringId.ToLowerInvariant() == k)
                      ?? cats.FirstOrDefault(c => string.Equals(c.GetName()?.ToString(), raw?.Trim(), StringComparison.OrdinalIgnoreCase));
            return hit?.StringId;
        }

        /// <param name="allowed">For a reaction to a real event: the only kingdoms a realm-wide effect may fall on. null for the scheduled batch.</param>
        private static void AddEffect(WorldEvent e, JObject f, HashSet<string> allowed = null)
        {
            var cfg = S.Get;
            if (!cfg.EnableEconomicEffects) return;
            // A whole realm: the same effect in each of its towns, with no sudden blow
            string kname = ((string)(f["kingdom"]?.Type == JTokenType.String ? f["kingdom"] : null) ?? "").Trim();
            if (kname.Length > 0 && string.IsNullOrWhiteSpace((string)f["settlement"]))
            {
                var kg = FindKingdom(kname);
                if (kg == null) return;
                if (allowed != null && !allowed.Contains(kg.StringId)) { Log.Info($"[world] «{e.Title}»: effect on {kg.Name} discarded, kingdom unrelated to the real event"); return; }
                foreach (var town in kg.Settlements.Where(s0 => s0.IsTown).Take(14))
                {
                    var one = (JObject)f.DeepClone();
                    one["settlement"] = town.StringId; one["kingdom"] = "";
                    foreach (var k in new[] { "prosperity_now", "food_now", "security_now", "loyalty_now" }) one.Remove(k);
                    AddEffectAt(e, one, town, kg.StringId);
                }
                return;
            }
            var st = OrderSystem.FindSettlement((string)f["settlement"]);
            if (st == null) return;
            AddEffectAt(e, f, st);
        }

        private static void AddEffectAt(WorldEvent e, JObject f, Settlement st, string realm = null)
        {
            var cfg = S.Get;
            float C(string k, int max) { float v = (float?)f[k] ?? 0f; return Math.Max(-max, Math.Min(max, v)); }
            var fx = new EconomicEffect
            {
                SettlementId = st.StringId, EventId = e.Id, Reason = Clean((string)f["reason"], 120),
                ProsperityPerDay = C("prosperity_per_day", cfg.EffectMaxProsperityPerDay), FoodPerDay = C("food_per_day", cfg.EffectMaxFoodPerDay),
                SecurityPerDay = C("security_per_day", cfg.EffectMaxSecurityPerDay), LoyaltyPerDay = C("loyalty_per_day", cfg.EffectMaxLoyaltyPerDay),
                UntilDay = CampaignTime.Now.ToDays + Math.Max(1, Math.Min(cfg.EffectMaxDays, (int?)f["duration_days"] ?? 7)),
                PricePercent = st.IsTown || st.IsVillage ? C("price_percent", cfg.EffectMaxPricePercent) : 0f,
                ScopeKingdom = realm,
            };
            string cat = ((string)(f["price_of"]?.Type == JTokenType.String ? f["price_of"] : null) ?? "").Trim().ToLowerInvariant();
            if (fx.PricePercent != 0 && PriceCategories.Contains(cat)) fx.PriceCategory = cat;
            // A list of price changes, each for a broad group or one of the game's goods
            if ((st.IsTown || st.IsVillage) && f["price_changes"] is JArray pcs)
            {
                foreach (var pc in pcs.OfType<JObject>().Take(4))
                {
                    string of = PriceKey((string)(pc["of"]?.Type == JTokenType.String ? pc["of"] : null));
                    float pct = Math.Max(-cfg.EffectMaxPricePercent, Math.Min(cfg.EffectMaxPricePercent, (float?)(pc["percent"]?.Type == JTokenType.Integer || pc["percent"]?.Type == JTokenType.Float ? pc["percent"] : null) ?? 0f));
                    if (of == null || Math.Abs(pct) < 1f) continue;
                    if (of == "all") { fx.PricePercent += pct; continue; }
                    if (fx.PriceByCategory == null) fx.PriceByCategory = new Dictionary<string, float>();
                    fx.PriceByCategory[of] = pct;
                }
                fx.PricePercent = Math.Max(-cfg.EffectMaxPricePercent, Math.Min(cfg.EffectMaxPricePercent, fx.PricePercent));
            }
            if (st.Town != null) fx.TaxPercent = C("tax_percent", cfg.ClanEffectMaxPercent);
            // The sudden blow lands now, once, straight on the place
            try
            {
                float pNow = C("prosperity_now", cfg.EffectMaxProsperityPerDay * InstantFactor), fNow = C("food_now", cfg.EffectMaxFoodPerDay * InstantFactor);
                float sNow = C("security_now", cfg.EffectMaxSecurityPerDay * InstantFactor), lNow = C("loyalty_now", cfg.EffectMaxLoyaltyPerDay * InstantFactor);
                // a village has only its hearths: the other three have nowhere to land
                if (st.Town == null) { fNow = 0; sNow = 0; lNow = 0; }
                if (pNow != 0 || fNow != 0 || sNow != 0 || lNow != 0)
                {
                    if (st.Town != null)
                    {
                        if (pNow != 0) st.Town.Prosperity = Math.Max(0f, st.Town.Prosperity + pNow);
                        if (fNow != 0) st.Town.FoodStocks = Math.Max(0f, st.Town.FoodStocks + fNow);
                        if (sNow != 0) st.Town.Security = Math.Max(0f, Math.Min(100f, st.Town.Security + sNow));
                        if (lNow != 0) st.Town.Loyalty = Math.Max(0f, Math.Min(100f, st.Town.Loyalty + lNow));
                    }
                    else if (st.Village != null && pNow != 0) st.Village.Hearth = Math.Max(10f, st.Village.Hearth + pNow);
                    // kept on the event's card: these leave no lasting effect behind to show
                    var news = NewsStore.Find(e.Id);
                    if (news != null)
                    {
                        if (news.Hits == null) news.Hits = new List<NewsHit>();
                        if (news.Hits.Count < 20) news.Hits.Add(new NewsHit { SettlementId = st.StringId, Prosperity = pNow, Food = fNow, Security = sNow, Loyalty = lNow });
                    }
                    Log.Info($"[world] hit on {st.Name}: prosperity {pNow:+0.#;-0.#;0}, food {fNow:+0.#;-0.#;0}, security {sNow:+0.#;-0.#;0}, loyalty {lNow:+0.#;-0.#;0} ({fx.Reason})");
                    if (st.OwnerClan == Clan.PlayerClan)
                        Say(L.F("DAI_e7b1c514", $"{st.Name} lo sufre de golpe: {fx.Reason}"), pNow + fNow + sNow + lNow < 0 ? Colors.Red : Colors.Green);
                }
            }
            catch (Exception ex) { Log.Error("Instant effect", ex); }
            if (fx.ProsperityPerDay == 0 && fx.FoodPerDay == 0 && fx.SecurityPerDay == 0 && fx.LoyaltyPerDay == 0 && fx.PricePercent == 0
                && (fx.PriceByCategory == null || fx.PriceByCategory.Count == 0) && fx.TaxPercent == 0) return;
            State.Effects.Add(fx);
            string prices = fx.PriceByCategory == null ? "" : ", precios " + string.Join(", ", fx.PriceByCategory.Select(kv => $"{kv.Key} {kv.Value:+0;-0}%"));
            Log.Info($"[world] effect on {st.Name}: prosperity {fx.ProsperityPerDay:+0.#;-0.#;0}/day, food {fx.FoodPerDay:+0.#;-0.#;0}, security {fx.SecurityPerDay:+0.#;-0.#;0}, loyalty {fx.LoyaltyPerDay:+0.#;-0.#;0}{prices}{(fx.TaxPercent != 0 ? $", taxes {fx.TaxPercent:+0;-0}%" : "")} ({fx.Reason})");
        }

        // ============================================================ ticks

        public static void OnDailyTick()
        {
            try
            {
                if (Campaign.Current == null) return;
                var cfg = S.Get;
                double now = CampaignTime.Now.ToDays;

                ApplyEffects(now);
                PayTributes(now);
                ApplyTaxPressure();
                Diseases.ApplyLaws();
                Diseases.OnDailyTick();
                Banished.OnDailyTick();
                NpcRomance.OnDailyTick();
                // each on its own: one that fails must not take the others with it
                try { TickFatigue(); } catch (Exception ex) { Log.Error("[world] war weariness", ex); }
                try { WarTolls.OnDailyTick(now); } catch (Exception ex) { Log.Error("[world] war losses and strength", ex); }
                Diplomacy.TrackKingdoms();
                try { Diplomacy.OnDailyTick(now); } catch (Exception ex) { Log.Error("[diplomacy] daily tick", ex); }

                // Background batch: things brewing even when nothing big happened. Reactions to real events are separate (TryReact).
                if (Enabled && cfg.BackgroundEvents)
                {
                    if (State.NextEventGenerationDay < 0 || State.NextEventGenerationDay - now > cfg.WorldEventsIntervalDays * 2)
                        State.NextEventGenerationDay = now + 2;      // first one after two days
                    else if (now >= State.NextEventGenerationDay) GenerateEvents();
                }
            }
            catch (Exception ex) { Log.Error("[world] daily tick", ex); }
        }

        // ---- daily effects inside the game's own calculation (see Patches\TownEffectsPatch.cs)
        public const int StatProsperity = 0, StatFood = 1, StatSecurity = 2, StatLoyalty = 3, StatHearth = 4;
        // Last day the game ran each calculation through our hook. If it stops (another mod replaced the model),
        // the effects are added by hand again so they aren't lost.
        private static readonly double[] ModelDay = { -1, -1, -1, -1, -1 };

        public static void ModelSeen(int stat)
        {
            try { if (stat >= 0 && stat < ModelDay.Length && Campaign.Current != null) ModelDay[stat] = CampaignTime.Now.ToDays; } catch { }
        }

        /// <summary>Whether the game's calculation for that stat goes through our hook (so it already includes our effects).</summary>
        private static bool ViaModel(int stat, double now)
        {
            if (ModelDay[stat] < 0) { ModelDay[stat] = now; return true; }      // first day of the session: assume yes
            return now - ModelDay[stat] < 2.0;
        }

        /// <summary>All four calculations go through the game, so laws don't need adding by hand.</summary>
        public static bool LawsViaModel()
        {
            try
            {
                double now = CampaignTime.Now.ToDays;
                return ViaModel(StatProsperity, now) && ViaModel(StatFood, now) && ViaModel(StatSecurity, now) && ViaModel(StatLoyalty, now);
            }
            catch { return false; }
        }

        /// <summary>What events and laws add to or take from that stat of the town or castle today, with the reason.</summary>
        public static List<(float value, string label)> TownModifiers(Town town, int stat)
        {
            var list = new List<(float, string)>();
            try
            {
                var st = town?.Settlement;
                if (st == null || State == null) return list;
                double now = CampaignTime.Now.ToDays;
                foreach (var fx in State.Effects)
                {
                    if (fx.SettlementId != st.StringId || !string.IsNullOrEmpty(fx.ClanId) || now >= fx.UntilDay) continue;
                    float v = stat == StatProsperity ? fx.ProsperityPerDay : stat == StatFood ? fx.FoodPerDay : stat == StatSecurity ? fx.SecurityPerDay : fx.LoyaltyPerDay;
                    if (Math.Abs(v) < 0.005f) continue;
                    string why = string.IsNullOrWhiteSpace(fx.Reason) ? L.T("DAI_a9c3e7f1", "Sucesos del mundo") : (fx.Reason.Length > 60 ? fx.Reason.Substring(0, 60) + "…" : fx.Reason);
                    list.Add((v, why));
                }
                // the crown's extraordinary tax wears loyalty and prosperity down (a cut gives them back)
                float press = TaxPressure(town, stat, out int pct);
                if (Math.Abs(press) >= 0.005f) list.Add((press, L.F("DAI_e7b1cb01", $"Impuesto extraordinario de la corona ({pct:+0;-0} %)")));
                Laws.SettlementLines(st, stat == StatProsperity ? Laws.Prosperity : stat == StatFood ? Laws.Food : stat == StatSecurity ? Laws.Security : Laws.Loyalty, list);
            }
            catch { }
            return list;
        }

        /// <summary>What the crown tax of the town's realm takes from its loyalty or prosperity each day (a cut gives it back).</summary>
        private static float TaxPressure(Town town, int stat, out int pct)
        {
            pct = 0;
            if ((stat != StatLoyalty && stat != StatProsperity) || town == null) return 0f;
            pct = TaxPercentAt(town.Settlement);
            if (pct == 0) return 0f;
            return stat == StatLoyalty ? -TaxLoyaltyPerPoint * pct * (town.IsCastle ? 0.55f : 1f) : -TaxProsperityPerPoint * pct * (town.IsCastle ? 0.42f : 1f);
        }

        // Daily wear per point of crown tax: a town loses 0.4 prosperity and 2/15 loyalty a day per point, a castle 0.42 and
        // 0.55 of that, a village 0.4 x 0.42 x 0.35 hearths. A cut gives the same back.
        private const float TaxProsperityPerPoint = 0.4f, TaxLoyaltyPerPoint = 2f / 15f, TaxHearthPerPoint = 0.4f * 0.42f * 0.35f;

        public const string TaxAll = "all", TaxTowns = "towns", TaxCastles = "castles", TaxVillages = "villages", TaxSingle = "single";

        /// <summary>The scope words the AI may use, folded into ours. Anything unknown: the whole realm.</summary>
        public static string TaxScopeOf(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_"))
            {
                case "towns": case "town": case "cities": case "city": case "all_towns": return TaxTowns;
                case "castles": case "castle": case "all_castles": return TaxCastles;
                case "villages": case "village": case "all_villages": return TaxVillages;
                case "single": case "one": case "settlement": case "one_settlement": return TaxSingle;
                default: return TaxAll;
            }
        }

        public static bool AnyTax => State != null && (State.KingdomTaxPercent.Count > 0 || State.SettlementTaxPercent.Count > 0);

        /// <summary>
        /// The crown tax a place pays now, in percent: its own rate if its realm set one, otherwise the realm's rate if the
        /// scope covers it. Looked up by the realm that holds it today, so a place that changes hands stops paying.
        /// </summary>
        public static int TaxPercentAt(Settlement st)
        {
            if (st == null || State == null || !(st.MapFaction is Kingdom k)) return 0;
            if (State.SettlementTaxPercent.TryGetValue(k.StringId + "|" + st.StringId, out var own)) return own;
            if (!State.KingdomTaxPercent.TryGetValue(k.StringId, out var pct) || pct == 0) return 0;
            State.KingdomTaxScope.TryGetValue(k.StringId, out var scope);
            switch (scope)
            {
                case TaxAll: return pct;
                case TaxTowns: return st.IsTown ? pct : 0;
                case TaxCastles: return st.IsCastle ? pct : 0;
                case TaxVillages: return st.IsVillage ? pct : 0;
                default: return st.IsTown || st.IsCastle ? pct : 0;        // set before scopes existed
            }
        }

        /// <summary>For the prompts: the realm's crown tax as it stands, with its scope and the places that have their own rate.</summary>
        public static string TaxFacts(Kingdom k)
        {
            if (k == null || State == null) return "";
            var parts = new List<string>();
            if (State.KingdomTaxPercent.TryGetValue(k.StringId, out var pct) && pct != 0)
            {
                State.KingdomTaxScope.TryGetValue(k.StringId, out var scope);
                string where = scope == TaxAll ? "all its towns, castles and villages" : scope == TaxTowns ? "its towns only" : scope == TaxCastles ? "its castles only" : scope == TaxVillages ? "its villages only" : "its towns and castles";
                parts.Add($"extra crown tax {pct:+0;-0}% on {where}");
            }
            string prefix = k.StringId + "|";
            var own = State.SettlementTaxPercent.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(kv => (st: Settlement.Find(kv.Key.Substring(prefix.Length)), pct: kv.Value))
                .Where(x => x.st != null && x.st.MapFaction == k).Select(x => $"{x.st.Name} {x.pct:+0;-0}%").ToList();
            if (own.Count > 0) parts.Add("own crown tax rate in " + string.Join(", ", own));
            return string.Join("; ", parts);
        }

        /// <summary>What events add to or take from a village's hearths today, with the reason.</summary>
        public static List<(float value, string label)> VillageModifiers(Village village)
        {
            var list = new List<(float, string)>();
            try
            {
                var st = village?.Settlement;
                if (st == null || State == null) return list;
                int tax = TaxPercentAt(st);
                if (tax != 0) list.Add((-TaxHearthPerPoint * tax, L.F("DAI_e7b1cb01", $"Impuesto extraordinario de la corona ({tax:+0;-0} %)")));
                if (State.Effects.Count == 0) return list;
                double now = CampaignTime.Now.ToDays;
                foreach (var fx in State.Effects)
                {
                    if (fx.SettlementId != st.StringId || !string.IsNullOrEmpty(fx.ClanId) || now >= fx.UntilDay || Math.Abs(fx.ProsperityPerDay) < 0.005f) continue;
                    string why = string.IsNullOrWhiteSpace(fx.Reason) ? L.T("DAI_a9c3e7f1", "Sucesos del mundo") : (fx.Reason.Length > 60 ? fx.Reason.Substring(0, 60) + "…" : fx.Reason);
                    list.Add((fx.ProsperityPerDay, why));
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// Factors on a town's tax income (0.2 = +20%), with the reason: the crown's extraordinary tax and the world
        /// events that hurt or help its trade. Event lines are scaled down together when they pass the cap.
        /// </summary>
        public static List<(float factor, string label)> TaxModifiers(Town town)
        {
            var list = new List<(float, string)>();
            try
            {
                var st = town?.Settlement;
                if (st == null || State == null) return list;
                int pct = TaxPercentAt(st);
                if (pct != 0 && st.MapFaction is Kingdom k)
                    list.Add((Math.Max(-0.8f, pct / 100f), L.F("DAI_e7b1cb02", $"Impuesto extraordinario de {k.Name} ({pct:+0;-0} %)")));
                if (State.Effects.Count == 0) return list;
                double now = CampaignTime.Now.ToDays;
                var events = new List<(float, string)>();
                float sum = 0f;
                foreach (var fx in State.Effects)
                {
                    if (fx.TaxPercent == 0f || fx.SettlementId != st.StringId || fx.UntilDay <= now) continue;
                    string why = string.IsNullOrWhiteSpace(fx.Reason) ? L.T("DAI_a9c3e7f1", "Sucesos del mundo") : (fx.Reason.Length > 60 ? fx.Reason.Substring(0, 60) + "…" : fx.Reason);
                    events.Add((fx.TaxPercent / 100f, why));
                    sum += fx.TaxPercent;
                }
                float max = S.Get.ClanEffectMaxPercent;
                float scale = Math.Abs(sum) > max && sum != 0f ? max / Math.Abs(sum) : 1f;
                foreach (var (f, why) in events) list.Add((f * scale, why));
            }
            catch { }
            return list;
        }

        /// <summary>
        /// Tributes paid or received today by a kingdom's ruler, as lines of their clan's gold breakdown
        /// (negative = paid). The gold itself moves in PayTributes, these only explain it.
        /// </summary>
        public static List<(int amount, string label)> TributeLines(Clan clan)
        {
            var list = new List<(int, string)>();
            try
            {
                if (clan?.Leader == null || State?.Tributes == null || State.Tributes.Count == 0) return list;
                foreach (var t in State.Tributes)
                {
                    var payer = FindKingdom(t.Payer); var receiver = FindKingdom(t.Receiver);
                    if (payer == null || receiver == null || t.Daily <= 0) continue;
                    int amount = Math.Min(t.Daily, Math.Max(0, payer.Leader.Gold));
                    if (amount <= 0) continue;
                    if (payer.Leader == clan.Leader) list.Add((-amount, L.F("DAI_e7b1cb03", $"Pago de tributo a {receiver.Name}")));
                    else if (receiver.Leader == clan.Leader) list.Add((amount, L.F("DAI_e7b1cb04", $"Tributo recibido de {payer.Name}")));
                }
            }
            catch { }
            return list;
        }

        private static void ApplyEffects(double now)
        {
            foreach (var fx in State.Effects.ToList())
            {
                if (now >= fx.UntilDay) { State.Effects.Remove(fx); continue; }
                if (!string.IsNullOrEmpty(fx.ClanId)) continue;      // clan effects aren't daily, they act on income
                var st = Settlement.Find(fx.SettlementId);
                if (st == null) { State.Effects.Remove(fx); continue; }
                try
                {
                    if (st.Town != null)
                    {
                        // Normally these effects are already part of the game's daily calculation (and show in its breakdown).
                        // Only add by hand the ones that stopped going through it.
                        if (!ViaModel(StatProsperity, now)) st.Town.Prosperity = Math.Max(0f, st.Town.Prosperity + fx.ProsperityPerDay);
                        if (!ViaModel(StatFood, now)) st.Town.FoodStocks = Math.Max(0f, st.Town.FoodStocks + fx.FoodPerDay);
                        if (!ViaModel(StatSecurity, now)) st.Town.Security = Math.Max(0f, Math.Min(100f, st.Town.Security + fx.SecurityPerDay));
                        if (!ViaModel(StatLoyalty, now)) st.Town.Loyalty = Math.Max(0f, Math.Min(100f, st.Town.Loyalty + fx.LoyaltyPerDay));
                    }
                    // for villages, prosperity means hearths. Normally added in the game's hearth calculation (Patches\KingdomLawPatch.cs)
                    else if (st.Village != null && !ViaModel(StatHearth, now))
                        st.Village.Hearth = Math.Max(10f, st.Village.Hearth + fx.ProsperityPerDay);
                }
                catch (Exception ex) { Log.Error("[world] economic effect", ex); State.Effects.Remove(fx); }
            }
        }

        /// <summary>For the news window: that event's current effects in plain words, one line per group.</summary>
        public static string EffectsLineEs(string newsId, string settlementId, string type)
            => string.Join("\n", EffectLines(newsId, null).Select(x => x.text));

        /// <summary>
        /// The consequences block of an event's card. Effects with the same numbers are told once for all the places
        /// they fall on ("In the towns of Vlandia", "In Pravend, Sargot and 3 more"), then what they do, good things
        /// and bad things on lines of their own. The sudden blows the event dealt when it was told come last.
        /// tone: 0 = where it falls, 1 = good, 2 = bad.
        /// </summary>
        public static List<(string text, int tone)> EffectLines(string eventId, List<NewsHit> hits)
        {
            var rows = new List<(string, int)>();
            try
            {
                double now = CampaignTime.Now.ToDays;
                var list = string.IsNullOrEmpty(eventId) ? new List<EconomicEffect>()
                         : State.Effects.Where(f => f.UntilDay > now && !string.IsNullOrEmpty(f.EventId) && f.EventId == eventId).ToList();
                string Sign(float v) => v > 0 ? "+" : "−";
                int Left(EconomicEffect f) => Math.Max(1, (int)Math.Ceiling(f.UntilDay - now));

                // clans: one group each
                foreach (var f in list.Where(f => !string.IsNullOrEmpty(f.ClanId)).Take(4))
                {
                    var cl = Clan.All.FirstOrDefault(c => c.StringId == f.ClanId);
                    rows.Add((L.F("DAI_e7b1cb05", $"Clan {cl?.Name?.ToString() ?? "?"} · quedan {Left(f)} días"), 0));
                    string line = L.F("DAI_e7b1cb06", $"Ingresos {Sign(f.IncomePercent)}{Math.Abs(f.IncomePercent):0} %") + (string.IsNullOrWhiteSpace(f.Reason) ? "" : " (" + f.Reason + ")");
                    rows.Add((line, f.IncomePercent > 0 ? 1 : 2));
                }

                // settlements: grouped by what they do and how long they still last
                string Key(EconomicEffect f) => string.Join("|", Math.Round(f.ProsperityPerDay, 2), Math.Round(f.FoodPerDay, 2), Math.Round(f.SecurityPerDay, 2),
                    Math.Round(f.LoyaltyPerDay, 2), Math.Round(f.PricePercent), f.PriceCategory ?? "", Math.Round(f.TaxPercent), Left(f), f.ScopeKingdom ?? "",
                    f.PriceByCategory == null ? "" : string.Join(",", f.PriceByCategory.OrderBy(kv => kv.Key).Select(kv => kv.Key + Math.Round(kv.Value))));
                foreach (var g in list.Where(f => string.IsNullOrEmpty(f.ClanId)).GroupBy(Key).Take(6))
                {
                    var f = g.First();
                    var good = new List<string>(); var bad = new List<string>();
                    void Stat(string name, float v) { if (Math.Abs(v) >= 0.01f) (v > 0 ? good : bad).Add(L.F("DAI_4d99daae", $"{name} {(v > 0 ? "+" : "−")}{Math.Abs(v):0.##} al día")); }
                    var st0 = Settlement.Find(f.SettlementId);
                    // a village's "prosperity" is its hearths
                    Stat(st0 != null && st0.IsVillage ? L.T("DAI_e7b1cb07", "hogares") : L.T("DAI_e4a9f3a0", "prosperidad"), f.ProsperityPerDay);
                    Stat(L.T("DAI_d93015a6", "comida"), f.FoodPerDay); Stat(L.T("DAI_5fd22751", "seguridad"), f.SecurityPerDay); Stat(L.T("DAI_e3f5b714", "lealtad"), f.LoyaltyPerDay);
                    // dearer goods hurt those who buy them, cheaper ones help
                    if (Math.Abs(f.PricePercent) >= 1f)
                    {
                        string what = string.IsNullOrEmpty(f.PriceCategory) ? null : CategoryName(f.PriceCategory);
                        string txt = what == null ? L.F("DAI_9d381c5c", $"precios del mercado {(f.PricePercent > 0 ? "+" : "−")}{Math.Abs(f.PricePercent):0} %")
                                                  : L.F("DAI_e7b1c7a8", $"precio de {what} {(f.PricePercent > 0 ? "+" : "−")}{Math.Abs(f.PricePercent):0} %");
                        (f.PricePercent > 0 ? bad : good).Add(txt);
                    }
                    if (f.PriceByCategory != null)
                        foreach (var kv in f.PriceByCategory.Where(kv => Math.Abs(kv.Value) >= 1f))
                        {
                            string what = CategoryName(kv.Key);
                            (kv.Value > 0 ? bad : good).Add(L.F("DAI_e7b1c7a8", $"precio de {what} {(kv.Value > 0 ? "+" : "−")}{Math.Abs(kv.Value):0} %"));
                        }
                    if (Math.Abs(f.TaxPercent) >= 1f) (f.TaxPercent > 0 ? good : bad).Add(L.F("DAI_e7b1c7a9", $"impuestos {(f.TaxPercent > 0 ? "+" : "−")}{Math.Abs(f.TaxPercent):0} %"));
                    if (good.Count == 0 && bad.Count == 0) continue;
                    rows.Add((L.F("DAI_e7b1cb08", $"{PlacesText(g.Select(x => x.SettlementId).ToList(), f.ScopeKingdom)} · quedan {Left(f)} días"), 0));
                    if (bad.Count > 0) rows.Add((Cap(string.Join(", ", bad)), 2));
                    if (good.Count > 0) rows.Add((Cap(string.Join(", ", good)), 1));
                }

                // the blows dealt once, when the event was told
                if (hits != null)
                    foreach (var g in hits.Where(h => h != null).GroupBy(h => string.Join("|", Math.Round(h.Prosperity), Math.Round(h.Food), Math.Round(h.Security), Math.Round(h.Loyalty))).Take(4))
                    {
                        var h = g.First();
                        var st0 = Settlement.Find(h.SettlementId);
                        var good = new List<string>(); var bad = new List<string>();
                        void Hit(string name, float v) { if (Math.Abs(v) >= 0.5f) (v > 0 ? good : bad).Add(L.F("DAI_e7b1cb09", $"{name} {(v > 0 ? "+" : "−")}{Math.Abs(v):0}")); }
                        Hit(st0 != null && st0.IsVillage ? L.T("DAI_e7b1cb07", "hogares") : L.T("DAI_e4a9f3a0", "prosperidad"), h.Prosperity);
                        Hit(L.T("DAI_d93015a6", "comida"), h.Food); Hit(L.T("DAI_5fd22751", "seguridad"), h.Security); Hit(L.T("DAI_e3f5b714", "lealtad"), h.Loyalty);
                        if (good.Count == 0 && bad.Count == 0) continue;
                        rows.Add((L.F("DAI_e7b1cb0a", $"{PlacesText(g.Select(x => x.SettlementId).ToList(), null)} · de golpe, una sola vez"), 0));
                        if (bad.Count > 0) rows.Add((Cap(string.Join(", ", bad)), 2));
                        if (good.Count > 0) rows.Add((Cap(string.Join(", ", good)), 1));
                    }
            }
            catch (Exception ex) { Log.Error("[world] effects for the news", ex); }
            return rows;
        }

        /// <summary>"In the towns of Vlandia" when an effect fell on a whole realm, else up to three names and how many more.</summary>
        private static string PlacesText(List<string> settlementIds, string realm)
        {
            var ids = settlementIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
            if (!string.IsNullOrEmpty(realm) && ids.Count > 1)
            {
                var k = Campaign.Current?.Kingdoms.FirstOrDefault(x => x.StringId == realm);
                if (k != null) return L.F("DAI_e7b1cb0b", $"En las ciudades de {k.Name}");
            }
            var names = ids.Select(id => Settlement.Find(id)?.Name?.ToString()).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (names.Count == 0) return L.T("DAI_c8ad772b", "El lugar");
            if (names.Count <= 3) return L.F("DAI_e7b1cb0c", $"En {string.Join(", ", names)}");
            return L.F("DAI_e7b1cb0d", $"En {string.Join(", ", names.Take(3))} y {names.Count - 3} más");
        }

        private static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        /// <summary>For an NPC's prompt: what's happening in their settlement because of an event.</summary>
        public static string DescribeEffectsAt(Settlement st)
        {
            if (st == null) return "";
            double now = CampaignTime.Now.ToDays;
            var here = State.Effects.Where(f => f.SettlementId == st.StringId && f.UntilDay > now).ToList();
            var list = here.Where(f => !string.IsNullOrWhiteSpace(f.Reason)).Select(f => f.Reason).Distinct().Take(3).ToList();
            if (list.Count == 0) return "";
            // what the market feels like, so a trader can speak of it
            var prices = new List<string>();
            foreach (var f in here)
            {
                if (Math.Abs(f.PricePercent) >= 1f) prices.Add($"{(string.IsNullOrEmpty(f.PriceCategory) ? "everything" : f.PriceCategory)} {f.PricePercent:+0;-0}%");
                if (f.PriceByCategory != null) prices.AddRange(f.PriceByCategory.Where(kv => Math.Abs(kv.Value) >= 1f).Select(kv => $"{kv.Key} {kv.Value:+0;-0}%"));
            }
            return "Life here is being affected by: " + string.Join("; ", list) + "."
                   + (prices.Count > 0 ? " Market prices meanwhile: " + string.Join(", ", prices.Distinct().Take(6)) + "." : "");
        }

        /// <summary>A price key in the player's language: our broad groups, or the game's own name for the goods.</summary>
        private static string CategoryName(string key)
        {
            switch (key)
            {
                case "food": return L.T("DAI_d93015a6", "comida");
                case "goods": return L.T("DAI_e7b1c7aa", "mercancías");
                case "weapons": return L.T("DAI_e7b1c7ab", "armas");
                case "armor": return L.T("DAI_e7b1c7ac", "armaduras");
                case "horses": return L.T("DAI_e7b1c7ad", "caballos");
            }
            try { return TradeCategories().FirstOrDefault(c => c.StringId == key)?.GetName()?.ToString() ?? key; } catch { return key; }
        }

        // A tribute agreed outside a peace that goes this many days in a row without being paid in full is over
        private const int TributeUnpaidDays = 7;

        private static readonly Tpl TTributeBroken = new Tpl("world/tribute_broken_news.txt",
            "{payer} has gone {days} days without being able to pay in full the tribute of {daily} denars a day it owed {receiver}: the tribute is broken and nothing more is owed.");

        private static void PayTributes(double now)
        {
            foreach (var t in State.Tributes.ToList())
            {
                var payer = FindKingdom(t.Payer); var receiver = FindKingdom(t.Receiver);
                if (now >= t.UntilDay || payer == null || receiver == null || payer.IsAtWarWith(receiver)) { State.Tributes.Remove(t); continue; }
                int amount = Math.Min(t.Daily, Math.Max(0, payer.Leader.Gold));
                if (amount > 0)
                {
                    TaleWorlds.CampaignSystem.Actions.GiveGoldAction.ApplyBetweenCharacters(payer.Leader, receiver.Leader, amount, true);
                    t.TotalPaid += amount;
                }
                if (amount >= t.Daily) { t.UnpaidDays = 0; continue; }
                if (++t.UnpaidDays < TributeUnpaidDays) continue;
                State.Tributes.Remove(t);
                Log.Info($"[world] tribute from {payer.Name} to {receiver.Name} broken: {t.UnpaidDays} days without paying in full");
                string text = L.F("DAI_e7b1c795", $"{payer.Name} lleva {t.UnpaidDays} días sin poder pagar entero el tributo que debía a {receiver.Name}: el tributo queda roto.");
                NewsStore.Add(new NewsItem
                {
                    Type = "custom", Importance = 2, Kingdoms = new List<string> { payer.StringId, receiver.StringId },
                    Heroes = new List<string> { payer.Leader.StringId, receiver.Leader.StringId },
                    Text = TTributeBroken.Format("payer", payer.Name, "days", t.UnpaidDays, "daily", t.Daily, "receiver", receiver.Name),
                    TitleEs = L.F("DAI_e7b1c794", $"{payer.Name} deja de pagar tributo a {receiver.Name}"), TextEs = text,
                });
                if (payer.Leader == Hero.MainHero || receiver.Leader == Hero.MainHero) Say(text, Colors.Yellow);
            }
        }

        /// <summary>
        /// An extra crown tax gives more gold (Harmony patch) and wears down loyalty and prosperity in return. That wear
        /// is a line of the game's own daily calculation (TownModifiers); it is only added by hand here when that
        /// calculation stopped going through our hook.
        /// </summary>
        private static void ApplyTaxPressure()
        {
            if (!AnyTax) return;
            double now = CampaignTime.Now.ToDays;
            bool loyaltyByHand = !ViaModel(StatLoyalty, now), prosperityByHand = !ViaModel(StatProsperity, now), hearthByHand = !ViaModel(StatHearth, now);
            if (loyaltyByHand || prosperityByHand)
                foreach (var town in Town.AllFiefs)
                {
                    if (loyaltyByHand) { float d = TaxPressure(town, StatLoyalty, out _); if (d != 0f) town.Loyalty = Math.Max(0f, Math.Min(100f, town.Loyalty + d)); }
                    if (prosperityByHand) { float d = TaxPressure(town, StatProsperity, out _); if (d != 0f) town.Prosperity = Math.Max(0f, town.Prosperity + d); }
                }
            if (hearthByHand)
                foreach (var v in Village.All)
                {
                    int pct = TaxPercentAt(v.Settlement);
                    if (pct != 0) v.Hearth = Math.Max(10f, v.Hearth - TaxHearthPerPoint * pct);
                }
        }

        /// <summary>A village's income to its owner, times (1 + the crown tax there), as the town tax is.</summary>
        public static int VillageIncomeWithTax(Village village, int income)
        {
            int pct = TaxPercentAt(village?.Settlement);
            return pct == 0 ? income : (int)Math.Round(income * Math.Max(0.2f, 1f + pct / 100f));
        }

        // ============================================================ war fatigue

        public static void AddFatigue(Kingdom k, float amount)
        {
            if (k == null || amount == 0) return;
            State.WarFatigue.TryGetValue(k.StringId, out var f);
            State.WarFatigue[k.StringId] = Math.Max(0f, Math.Min(100f, f + amount));
        }

        /// <summary>
        /// What a day of war costs a kingdom. Each war weighs more the longer it has lasted (half as much again per
        /// year, up to three times), and every war beyond the first makes all of them a quarter heavier, so a realm
        /// fighting many at once wears out far faster than the sum of its wars. Recovery only comes at full peace.
        /// </summary>
        public static float DailyFatigue(Kingdom k)
        {
            var cfg = S.Get;
            var foes = Kingdoms.Where(o => o != k && k.IsAtWarWith(o)).ToList();
            if (foes.Count == 0) return -cfg.FatigueRecoveryPerDayX10 / 10f;
            float year = Math.Max(1, CampaignTime.DaysInYear), sum = 0f;
            foreach (var o in foes) sum += 1f + Math.Min(2f, Math.Max(0, Diplomacy.WarDays(k, o)) / year * 0.5f);
            return sum * (1f + 0.25f * (foes.Count - 1)) * cfg.FatiguePerWarDayX10 / 10f;
        }

        private static void TickFatigue()
        {
            if (State.WarFatigue == null) State.WarFatigue = new Dictionary<string, float>();
            foreach (var k in Kingdoms.ToList())
            {
                try { AddFatigue(k, DailyFatigue(k)); }
                catch (Exception ex) { Log.Error($"[world] war weariness of {k?.StringId}", ex); }
            }
        }

        public static void OnMapEventEnded(MapEvent e)
        {
            // only a battle between two kingdoms at war wears them down, by the men each lost (World/WarTolls.cs)
            try { WarTolls.OnBattleEnded(e); }
            catch (Exception ex) { Log.Error("[world] weariness from a battle", ex); }
            Mood.OnMapEventEnded(e);
        }

        public static void OnHeroKilled(Hero victim, Hero killer, TaleWorlds.CampaignSystem.Actions.KillCharacterAction.KillCharacterActionDetail detail, bool show)
        {
            // Only its own lords weary a kingdom: a hired sword lost is not its blood (MapFaction would give the
            // paymaster). And only a death that a kingdom at war with it brought about: not old age or sickness.
            try
            {
                var own = victim != null && victim.IsLord ? Facts.Subject(victim.Clan) : null;
                if (own != null && WarTolls.KilledByEnemy(victim, killer, detail, own) != null) AddFatigue(own, S.Get.WarWearinessPerLordSlain);
            }
            catch (Exception ex) { Log.Error("[world] weariness from a dead noble", ex); }
            Chronicle.OnHeroKilled(victim, killer, detail);
            Mood.OnHeroKilled(victim, killer);
        }

        public static void OnPrisonerTaken(PartyBase captor, Hero prisoner)
        {
            try { WarTolls.OnPrisonerTaken(captor, prisoner); }
            catch (Exception ex) { Log.Error("[world] weariness from a captured noble", ex); }
        }

        public static void OnPrisonerReleased(Hero prisoner, PartyBase captor, IFaction faction, TaleWorlds.CampaignSystem.Actions.EndCaptivityDetail detail, bool show)
        {
            try { WarTolls.OnPrisonerReleased(prisoner); }
            catch (Exception ex) { Log.Error("[world] weariness returned by a freed noble", ex); }
        }

        public static void OnSettlementOwnerChanged(Settlement s, bool openToClaim, Hero newOwner, Hero oldOwner, Hero capturer,
            TaleWorlds.CampaignSystem.Actions.ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail)
        {
            try
            {
                var oldK = oldOwner?.MapFaction as Kingdom; var newK = newOwner?.MapFaction as Kingdom;
                // Lost to the enemy's arms. One handed over as a term of peace or granted in a chat changes hands with
                // another detail (and the war is over by then), and one lost to rebels goes to no kingdom.
                if (oldK != null && newK != null && oldK != newK && s != null && (s.IsTown || s.IsCastle) && oldK.IsAtWarWith(newK)
                    && detail == TaleWorlds.CampaignSystem.Actions.ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.BySiege)
                    AddFatigue(oldK, S.Get.WarWearinessPerFiefLost);
                // a town or castle passing from one crown to another: their war, if they have one, is not a stalemate
                if (oldK != null && newK != null && oldK != newK && s != null && (s.IsTown || s.IsCastle))
                    State.WarLastCapture[FactCheck.Pair(oldK.StringId, newK.StringId)] = CampaignTime.Now.ToDays;
                Facts.Invalidate();
            }
            catch { }
        }
    }
}
