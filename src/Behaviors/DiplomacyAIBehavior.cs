using System;
using System.Collections.Generic;
using DiplomacyAI.Core;
using DiplomacyAI.Dialogue;
using DiplomacyAI.Letters;
using DiplomacyAI.Memory;
using DiplomacyAI.Settings;
using DiplomacyAI.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.Localization;

namespace DiplomacyAI.Behaviors
{
    /// <summary>Hooks Diplomacy AI into the campaign: dialogue, news, letters and saving.</summary>
    public class DiplomacyAIBehavior : CampaignBehaviorBase
    {
        private const string SaveKey = "DiplomacyAI_Memory_v1";

        public override void RegisterEvents()
        {
            _creationDone = false; _seedAfterCreation = false;
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, LetterSystem.OnDailyTick);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, LetterSystem.OnHourlyTick);

            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Bonds.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, QuestSystem.OnDailyTick);
            CampaignEvents.SettlementEntered.AddNonSerializedListener(this, QuestObjectives.OnSettlementEntered);
            CampaignEvents.SettlementEntered.AddNonSerializedListener(this, Diseases.OnSettlementEntered);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, Diseases.OnHourlyTick);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, Diseases.OnMapEventEnded);
            // Quarantine really closes the place: map AI parties stay away and the player is stopped at the gate
            CampaignEvents.AiHourlyTickEvent.AddNonSerializedListener(this, QuarantineRules.OnAiHourlyTick);
            CampaignEvents.GameMenuOpened.AddNonSerializedListener(this, QuarantineRules.OnGameMenuOpened);
            CampaignEvents.OnSettlementLeftEvent.AddNonSerializedListener(this, QuarantineRules.OnSettlementLeft);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, InfoExchange.OnHourlyTick);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, Diplomacy.OnHourlyTick);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, MapInitiative.OnHourlyTick);
            // World simulation
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, WorldSim.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Intrigue.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Dialogue.Verdict.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.StorySecrets.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.UniqueCharacters.OnDailyTick);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, WorldSim.OnMapEventEnded);
            // Mood causes (each one lasts a few days)
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.Mood.OnDailyTick);
            CampaignEvents.TournamentFinished.AddNonSerializedListener(this, World.Mood.OnTournamentFinished);
            CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this, World.Mood.OnPrisonerReleased);
            CampaignEvents.WarDeclared.AddNonSerializedListener(this, World.Mood.OnWarDeclared);
            CampaignEvents.WarDeclared.AddNonSerializedListener(this, Diplomacy.OnWarDeclared);
            CampaignEvents.OnGivenBirthEvent.AddNonSerializedListener(this, World.Mood.OnGivenBirth);
            CampaignEvents.OnGivenBirthEvent.AddNonSerializedListener(this, Baseborn.OnGivenBirth);
            CampaignEvents.BeforeHeroesMarried.AddNonSerializedListener(this, Baseborn.OnMarried);
            CampaignEvents.OnClanLeaderChangedEvent.AddNonSerializedListener(this, Baseborn.OnClanLeaderChanged);
            CampaignEvents.BeforeHeroKilledEvent.AddNonSerializedListener(this, Baseborn.OnHeroKilled);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Baseborn.OnDailyTick);
            CampaignEvents.DailyTickHeroEvent.AddNonSerializedListener(this, Baseborn.OnDailyTickHero);
            CampaignEvents.BeforeHeroesMarried.AddNonSerializedListener(this, Concubines.OnMarried);
            CampaignEvents.BeforeHeroKilledEvent.AddNonSerializedListener(this, Concubines.OnHeroKilled);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Concubines.OnDailyTick);
            CampaignEvents.HeroCreated.AddNonSerializedListener(this, World.People.OnHeroCreated);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, () => World.People.SyncAll());
            // hospitals: made each day, out of the towns before a save and back after it
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, () => { World.Diseases.EnsureHospitals(); World.Diseases.HospitalDay(); });
            CampaignEvents.OnSaveStartedEvent.AddNonSerializedListener(this, World.Diseases.OnSaveStarted);
            CampaignEvents.OnBeforeSaveEvent.AddNonSerializedListener(this, World.Diseases.OnSaveStarted);
            CampaignEvents.OnSaveOverEvent.AddNonSerializedListener(this, World.Diseases.OnSaveOver);
            CampaignEvents.OnSaveOverEvent.AddNonSerializedListener(this, SaveFiles.Snapshot);
            CampaignEvents.OnChildConceivedEvent.AddNonSerializedListener(this, World.Mood.OnChildConceived);
            // Political history: rulers and fief owners
            CampaignEvents.RulingClanChanged.AddNonSerializedListener(this, World.History.OnRulingClanChanged);
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(this, World.History.OnSettlementOwnerChanged);
            CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, WorldSim.OnHeroKilled);
            CampaignEvents.HeroPrisonerTaken.AddNonSerializedListener(this, WorldSim.OnPrisonerTaken);
            CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this, WorldSim.OnPrisonerReleased);
            CampaignEvents.HeroPrisonerTaken.AddNonSerializedListener(this, World.Mood.OnPrisonerTaken);
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(this, WorldSim.OnSettlementOwnerChanged);
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, QuestObjectives.OnPartyDestroyed);
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, QuestObjectives.OnMapEventStarted);
            CampaignEvents.OnPlayerBattleEndEvent.AddNonSerializedListener(this, QuestObjectives.OnPlayerBattleEnd);
            // Remembered townsfolk get their face back right before the game spawns the people of a place
            CampaignEvents.LocationCharactersAreReadyToSpawnEvent.AddNonSerializedListener(this, World.ResidentFaces.OnLocationCharactersReady);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.LandlessPatrols.OnDailyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.AiArenaTraining.OnDailyTick);
            // A prophecy of the hermit whose day has come happens in the world
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, World.Hermit.OnDailyTick);
            NewsTracker.Register(this);
            // A campaign that starts with every kingdom at peace: only ever on creation, after the game has set its starting wars
            CampaignEvents.OnNewGameCreatedEvent.AddNonSerializedListener(this, Diplomacy.OnNewGameCreated);
            CampaignEvents.OnGameLoadedEvent.AddNonSerializedListener(this, Diplomacy.OnGameLoaded);
            CampaignEvents.OnCharacterCreationIsOverEvent.AddNonSerializedListener(this, Diplomacy.OnCharacterCreationIsOver);
            CampaignEvents.OnCharacterCreationIsOverEvent.AddNonSerializedListener(this, OnCreationOver);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, Diplomacy.PeaceAtStart);
            // Dates the game does not keep: when a kingdom was founded and when an alliance began
            CampaignEvents.KingdomCreatedEvent.AddNonSerializedListener(this, Diplomacy.OnKingdomCreated);
            CampaignEvents.OnAllianceStartedEvent.AddNonSerializedListener(this, Diplomacy.OnAllianceStarted);
            CampaignEvents.OnAllianceEndedEvent.AddNonSerializedListener(this, Diplomacy.OnAllianceEnded);
            // The lists of who serves whom are built once a day: a clan changing crown rebuilds them at once
            CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(this, World.Facts.OnClanChangedKingdom);
            CampaignEvents.KingdomDestroyedEvent.AddNonSerializedListener(this, World.Facts.OnKingdomChanged);
            // A kingdom that falls leaves nothing behind it: pacts, proposals, turns to speak
            CampaignEvents.KingdomDestroyedEvent.AddNonSerializedListener(this, Diplomacy.OnKingdomDestroyed);
            CampaignEvents.RulingClanChanged.AddNonSerializedListener(this, World.Facts.OnRulingClanChanged);
            CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, World.Facts.OnHeroKilled);
            // Whom the player puts to death, read before the game hands their clan and crown to someone else
            CampaignEvents.BeforeHeroKilledEvent.AddNonSerializedListener(this, World.Captivity.OnBeforeHeroKilled);
            // Where "Back" returns is only good for the conversation it was set in
            CampaignEvents.ConversationEnded.AddNonSerializedListener(this, OnConversationEnded);
        }

        public override void SyncData(IDataStore dataStore)
        {
            // The data lives in per-campaign files (Memory/SaveFiles.cs), written on save and read on load
            // (in OnSessionLaunched). The save itself only carries a backup copy.
            // The game's save format stores each string's length in a short. One string over ~32 KB corrupts the
            // save ("Array dimensions exceeded supported range" on load). So the copy is gzipped and split into
            // small strings (v2 key), and the old key is left empty.
            string legacy = null;
            List<string> chunks = null;
            string stamp = null;
            try
            {
                if (dataStore.IsSaving)
                {
                    legacy = "";
                    chunks = Pack(MemoryStore.Serialize());
                    SaveFiles.Save(Campaign.Current?.UniqueGameId, CampaignTime.Now.ToDays);
                    stamp = SaveFiles.Stamp ?? "";   // current files stamp, so on load we can tell if the files come from another branch
                }
                dataStore.SyncData(SaveKey, ref legacy);
                dataStore.SyncData(SaveKeyChunks, ref chunks);
                dataStore.SyncData(SaveKeyStamp, ref stamp);
                // What the hermit of Mount Erithrys remembers, and the prophecy he has woven (World/Hermit.cs)
                World.Hermit.SyncData(dataStore);
                if (dataStore.IsLoading)
                {
                    _inSaveCopy = chunks != null && chunks.Count > 0 ? Unpack(chunks) : legacy;
                    _inSaveStamp = stamp;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Error saving/loading Diplomacy AI memory", ex);
            }
        }

        /// <summary>Copy that came inside the save. Used when the save should own the memory or the campaign files are missing.</summary>
        private string _inSaveCopy;
        /// <summary>Files stamp at the moment that save was made (null for saves from older versions).</summary>
        private string _inSaveStamp;

        private void LoadCampaignData()
        {
            try
            {
                var id = Campaign.Current?.UniqueGameId;
                // Editable prompt templates for this campaign (save_data\<id>\prompts)
                Prompt.PromptBuilder.Touch();
                Prompt.Templates.UseCampaign(id);
                bool hasCopy = !string.IsNullOrEmpty(_inSaveCopy);
                bool adopt = false;
                if (hasCopy && S.Get.MemoryFollowsSave)
                {
                    // Memory comes from THIS save, with nothing from another branch. Hand edits to the files are kept.
                    var edited = SaveFiles.ManualEdits(id);
                    // If the files belong to another branch (you kept playing after this save), archive them before overwriting
                    SaveFiles.ArchiveIfDiverged(id, _inSaveStamp, CampaignTime.Now.ToDays);
                    if (MemoryStore.Deserialize(_inSaveCopy))
                    {
                        foreach (var m in edited) MemoryStore.Put(m);
                        SaveFiles.AdoptStamp(id, _inSaveStamp);
                        adopt = !string.IsNullOrEmpty(_inSaveStamp);
                        Log.Info($"Memory restored from the save" + (edited.Count > 0 ? $" ({edited.Count} hand-edited characters kept)" : ""));
                    }
                    // Unreadable copy in the save: the files or a backup, and whatever is on disk is set aside before
                    // anything gets written over it. The files keep their own stamp
                    else SaveFiles.Recover(id);
                }
                else if (!SaveFiles.Load(id))
                {
                    if (hasCopy && MemoryStore.Deserialize(_inSaveCopy))
                    {
                        SaveFiles.AdoptStamp(id, _inSaveStamp);
                        adopt = !string.IsNullOrEmpty(_inSaveStamp);
                        Log.Info($"Campaign {id} had no files: memory recovered from the save copy");
                    }
                    // Files that are there but did not load, or a copy that did not read: same fallback
                    else if (hasCopy || SaveFiles.Exists(id)) SaveFiles.Recover(id);
                }
                _inSaveCopy = null;
                _inSaveStamp = null;
                SeedCharacters();
                GameJournal.Reconcile();
                // The files now match this save and carry its stamp, so reloading it isn't taken as another branch
                SaveFiles.Flush(keepStamp: adopt, wait: true);
            }
            catch (Exception ex) { Log.Error("Error loading campaign data", ex); }
        }

        private static bool _seedAfterCreation, _creationDone;

        /// <summary>A new campaign: the important characters are prepared once the player's character exists.</summary>
        private static void OnCreationOver(int _)
        {
            _creationDone = true;
            if (!_seedAfterCreation) return;
            _seedAfterCreation = false;
            SeedCharacters(afterCreation: true);
            try { SaveFiles.Flush(); } catch (Exception ex) { Log.Error("Files", ex); }
        }

        /// <summary>
        /// On new game or load, creates the files for important characters (rulers, your family and clan, story characters)
        /// with their share of world knowledge, before you ever talk to them.
        /// </summary>
        private static void SeedCharacters(bool afterCreation = false)
        {
            // Before the player's character exists there is nobody to be family or clan of: wait for it
            bool newGame = false;
            try { newGame = Campaign.Current?.CampaignGameLoadingType == Campaign.GameLoadingType.NewCampaign; } catch { }
            // (the event of its end comes while that screen is still the active one)
            if (!afterCreation && !_creationDone && (SubModule.InCharacterCreation || newGame))
            { _seedAfterCreation = true; Log.Info("Important characters: will be prepared once character creation ends"); return; }
            try
            {
                var p = Hero.MainHero;
                var wanted = new HashSet<Hero>();
                foreach (var k in Campaign.Current.Kingdoms) if (k != null && !k.IsEliminated && k.Leader != null) wanted.Add(k.Leader);
                if (Clan.PlayerClan != null) foreach (var h in Clan.PlayerClan.Heroes) wanted.Add(h);
                foreach (var h in new[] { p.Spouse, p.Father, p.Mother }) if (h != null) wanted.Add(h);
                foreach (var h in p.Siblings) wanted.Add(h);
                foreach (var h in p.Children) wanted.Add(h);
                foreach (var h in Hero.AllAliveHeroes)
                {
                    var id = h.StringId ?? "";
                    if (id.StartsWith("storymode_") || id.StartsWith("tutorial_npc") || id.Contains("storyline")) wanted.Add(h);
                }

                int created = 0;
                foreach (var h in wanted)
                {
                    if (h == null || h == p || !h.IsAlive) continue;   // children too (your little siblings in the story)
                    bool isNew = MemoryStore.Find(h.StringId) == null;
                    var s = Speaker.FromHero(h);
                    if (isNew) { s.Memory.Seeded = true; created++; }
                    s.Memory.Snapshot = Prompt.ContextBuilder.Snapshot(h);
                    try { Knowledge.EnsureRolled(s); } catch { }
                    try { World.Lore.EnsureArchetype(s); } catch { }      // character archetype, without waiting for a first talk
                    Bonds.EnsureTrust(s);
                    Bonds.EnsureRomance(s);
                }
                if (created > 0) Log.Info($"Important characters prepared without talking to them: {created} new of {wanted.Count}");
            }
            catch (Exception ex) { Log.Error("Preparing important characters", ex); }
        }

        private const string SaveKeyChunks = "DiplomacyAI_Memory_v2";
        private const string SaveKeyStamp = "DiplomacyAI_FilesStamp";
        private const int ChunkSize = 12000;   // base64 is ASCII, so chars = bytes; well under the limit

        private static List<string> Pack(string json)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(json)) return list;
            byte[] raw = System.Text.Encoding.UTF8.GetBytes(json);
            string b64;
            using (var ms = new System.IO.MemoryStream())
            {
                using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Compress, true))
                    gz.Write(raw, 0, raw.Length);
                b64 = Convert.ToBase64String(ms.ToArray());
            }
            for (int i = 0; i < b64.Length; i += ChunkSize)
                list.Add(b64.Substring(i, Math.Min(ChunkSize, b64.Length - i)));
            Log.Info($"Saved: {raw.Length / 1024} KB of memory compressed into {list.Count} chunks");
            return list;
        }

        private static string Unpack(List<string> chunks)
        {
            byte[] packed = Convert.FromBase64String(string.Concat(chunks));
            using (var ms = new System.IO.MemoryStream(packed))
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
            using (var outMs = new System.IO.MemoryStream())
            {
                gz.CopyTo(outMs);
                return System.Text.Encoding.UTF8.GetString(outMs.ToArray());
            }
        }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try { World.People.SyncAll(); World.PartyRepair.Request(3f); } catch (Exception ex) { Log.Warn("Repairs after loading: " + ex.Message); }
            try { World.Diseases.RegisterHospitals(); World.Diseases.EnsureHospitals(); } catch (Exception ex) { Log.Warn("Hospitals after loading: " + ex.Message); }
            SubModule.PatchForCampaign();
            World.QuestJournalGuards.Apply();
            LoadCampaignData();
            World.NewsTracker.Live = true;       // from here on, what happens counts as news
            World.History.Snapshot();
            Diplomacy.CleanPacts();               // a save may carry an alliance with a kingdom that is gone or has no ruler
            QuarantineRules.NotePlayerInside();   // loading a save inside a quarantined place doesn't kick you out
            AddDialogStyleLines(starter);
            LetterSystem.AddMenu(starter);
            Diseases.AddMenus(starter);
            try { World.ArenaTraining.AddMenus(starter); } catch (Exception ex) { Log.Error("Arena training menu", ex); }
            try { World.Activities.AddMenus(starter); } catch (Exception ex) { Log.Error("Activities menus", ex); }
            try { Dialogue.Verdict.AddMenus(starter); } catch (Exception ex) { Log.Error("Dungeon menus", ex); }
            // The hermit of Mount Erithrys: his memory for this campaign, and "Ask a deeper question" on his own dialogue
            World.Hermit.OnSessionLaunched();
            World.Hermit.AddDialogs(starter);

            // --- Heroes (lords, notables, companions, wanderers), chat window style
            starter.AddPlayerLine(
                "diplomacyai_talk_start", "hero_main_options", "diplomacyai_npc_listen",
                L.T("DAI_d1c3cda0", "{=!}Quiero hablar contigo de algo. [Charla libre]"),
                () => !S.Get.UseDialogStyle && CanTalkHero(),
                () => MainThread.Post(() => ChatSession.Start(Speaker.FromHero(Hero.OneToOneConversationHero))),
                priority: 110);
            starter.AddDialogLine("diplomacyai_npc_listen", "diplomacyai_npc_listen", "hero_main_options", L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);
            // Heroes held prisoner in your party: the game skips hero_main_options and uses its prisoner branch
            // (PrisonerRecruitCampaignBehavior: "start" -> "prisoner_recruit_start_player", whose only exit is the threat line and close)
            starter.AddPlayerLine(
                "diplomacyai_talk_start_p", PrisonerOptions, "diplomacyai_npc_listen_p",
                L.T("DAI_d1c3cda0", "{=!}Quiero hablar contigo de algo. [Charla libre]"),
                () => !S.Get.UseDialogStyle && CanTalkHero(),
                () => MainThread.Post(() => ChatSession.Start(Speaker.FromHero(Hero.OneToOneConversationHero))),
                priority: 110);
            starter.AddDialogLine("diplomacyai_npc_listen_p", "diplomacyai_npc_listen_p", PrisonerOptions, L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);

            // --- A soldier standing guard in a town or castle: the game has him say his line ("Can't talk right now...") and
            // closes the talk, so nothing of ours could be offered. Same line, then the player gets to choose.
            starter.AddDialogLine("diplomacyai_guard_start", "start", "diplomacyai_guard_opts", "{=!}{GUARD_COMMENT}",
                () => CanTalkResident(false) && GuardOnDutyLine(), null, priority: 101);
            starter.AddPlayerLine("diplomacyai_guard_leave", "diplomacyai_guard_opts", "close_window", L.T("DAI_f0a10404", "{=!}No es nada, sigue con lo tuyo."),
                null, null, priority: 1);

            // --- Common people in towns and villages, in every branch of the game's where one is met (tavern, arena,
            // shops, guards, alleys, children...), chat window style. Each returns to its own branch.
            foreach (var b in ResidentBranches)
            {
                string back = b.Token, role = b.Role;
                bool child = b.Child;
                starter.AddPlayerLine("diplomacyai_res_start_" + back, back, "diplomacyai_res_listen_" + back,
                    L.T("DAI_73c1647d", "{=!}Oye, ¿tienes un momento? [Charla libre]"),
                    () => !S.Get.UseDialogStyle && CanTalkResident(child),
                    () => MainThread.Post(() => { var sp = ResidentSpeaker(role, child); if (sp != null) ChatSession.Start(sp); }),
                    priority: 110);
                starter.AddDialogLine("diplomacyai_res_listen_" + back, "diplomacyai_res_listen_" + back, back, L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);
            }

            // --- Parties met on the map (bandits, caravans, villagers on the road, patrols, minor factions, your caravans,
            // a party breaking up), chat window style
            foreach (var b in PartyBranches)
            {
                string back = b.Token, role = b.Role;
                starter.AddPlayerLine("diplomacyai_band_start_" + back, back, "diplomacyai_band_listen_" + back,
                    L.T("DAI_73c1647d", "{=!}Oye, ¿tienes un momento? [Charla libre]"),
                    () => !S.Get.UseDialogStyle && CanTalkParty(),
                    () => MainThread.Post(() => { var sp = PartySpeaker(role); if (sp != null) ChatSession.Start(sp); }),
                    priority: 110);
                starter.AddDialogLine("diplomacyai_band_listen_" + back, "diplomacyai_band_listen_" + back, back, L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);
            }

            Log.Info($"Diplomacy AI ready: dialogues added, {MemoryStore.Count} characters in memory, {System.Linq.Enumerable.Count(NewsStore.All)} news items");
            // Once per load: a short welcome in the log once the map is on screen (Core/Welcome.cs)
            try { Welcome.Arm(); } catch (Exception ex) { Log.Error("Welcome message", ex); }
        }

        /// <summary>
        /// The chat inside the game's own dialogue box.
        /// Talk -> you type -> "(wait)" -> "See their reply" -> reply -> Say something else / Back / Leave.
        /// </summary>
        private void AddDialogStyleLines(CampaignGameStarter starter)
        {
            ChatSession Cur() => ChatSession.Active != null && ChatSession.IsBusy ? ChatSession.Active : null;

            // Initiative: the NPC walked up to you (a guard after a fight, say) and their first line is already written
            starter.AddDialogLine("diplomacyai_init_start", "start", "diplomacyai_d_opts", "{=!}{DAI_DLG}",
                () =>
                {
                    if (!Initiative.Matches()) return false;
                    bool hostile = Initiative.HostilePending;
                    var c = Initiative.Take();
                    if (c == null) return false;
                    ResetReturn();
                    _fromHostileInit = hostile;
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + c.ConsumeDialogText()));
                    return true;
                },
                () => Initiative.Done(), priority: 10000);

            // Talk on foot by default: meeting a lord on the map you are not at war with opens the scene straight away
            starter.AddDialogLine("diplomacyai_maptalk_auto", "start", "close_window", L.T("DAI_e7b1c870", "{=!}*desmonta y te hace un gesto para que hagas lo mismo*"),
                () =>
                {
                    try
                    {
                        var h = Hero.OneToOneConversationHero;
                        if (!S.Get.MapTalkAutomatic || h == null || !h.IsLord || h.IsPrisoner || h.Clan == Clan.PlayerClan || h.PartyBelongedTo?.LeaderHero != h) return false;
                        if (h.PartyBelongedTo.Army != null && h.PartyBelongedTo.Army == TaleWorlds.CampaignSystem.Party.MobileParty.MainParty.Army) return false;
                        if (Campaign.Current.CurrentConversationContext != ConversationContext.PartyEncounter || Initiative.Matches()) return false;
                        // enemies too: the battle, a surrender or being let go is settled in the scene (MapTalk.ModeFor checks the setting for enemies)
                        return Scenes.MapTalk.AutoFor(h);
                    }
                    catch { return false; }
                },
                () => Scenes.MapTalk.Queue(Hero.OneToOneConversationHero), priority: 9500);

            // Bandits who block the road speak first, in their own words. The game's own opening still runs first (its
            // condition sets the texts its later lines use), so "Back" leads to its usual choices.
            starter.AddDialogLine("diplomacyai_band_ambush", "start", "diplomacyai_d_optw", "{=!}{DAI_DLG}",
                () =>
                {
                    try
                    {
                        if (!S.Get.UseDialogStyle || !S.Get.BanditsSpeakFirst || !CanTalkBand() || !BanditAmbush()) return false;
                        var who = BandSpeaker();
                        if (who == null) return false;
                        who.SituationKind = "initiative";
                        who.Situation = TAmbush.Format("theirs", BandParty().MemberRoster.TotalManCount, "yours", TaleWorlds.CampaignSystem.Party.MobileParty.MainParty.MemberRoster.TotalManCount,
                            "purse", Hero.MainHero.Gold, "sea", BandParty().IsCurrentlyAtSea ? TAmbushSea.Text : "", "player", Hero.MainHero.Name.ToString());
                        ResetReturn(); _bandReturn = "bandit_defender";
                        var s = ChatSession.StartDialog(who);
                        if (s == null) return false;
                        s.AskOpening("You and your men have just blocked their way on the road. Speak first.");
                        MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + L.F("DAI_e7b1c7d8", $"*{who.Name} se adelanta con los suyos y os corta el paso…*")));
                        return true;
                    }
                    catch (Exception ex) { Log.Error("Bandits who speak first", ex); return false; }
                }, null, priority: 9000);

            // Entry points from heroes and from townsfolk. With a hero, one line opens Diplomacy AI's own menu (plain talk,
            // with a picture, with a video, the scene on foot, the romance mark) instead of filling the game's list.
            starter.AddPlayerLine("diplomacyai_menu_h", "hero_main_options", "diplomacyai_menu", L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                () => S.Get.UseDialogStyle && Hero.OneToOneConversationHero != null
                      && (CanTalkHero() || Scenes.MapTalk.CanOffer(Hero.OneToOneConversationHero) || Bonds.CanForceRomance(Hero.OneToOneConversationHero) || Bonds.RomanceForced(Hero.OneToOneConversationHero)),
                () => ResetReturn(), priority: 120);
            starter.AddDialogLine("diplomacyai_menu_listen", "diplomacyai_menu", "diplomacyai_menu_opts", L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);
            starter.AddPlayerLine("diplomacyai_menu_back", "diplomacyai_menu_opts", "lord_pretalk", L.T("DAI_1df7d173", "{=!}Volver"), null, () => ResetReturn(), priority: 1);
            starter.AddPlayerLine("diplomacyai_d_start_h", "diplomacyai_menu_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df41", "{=!}Hablar"),
                () => CanTalkHero(),
                () =>
                {
                    ResetReturn();
                    var s = ChatSession.StartDialog(Speaker.FromHero(Hero.OneToOneConversationHero));
                    if (s != null) { s.WithPictures = false; s.WithVideo = false; MainThread.Post(s.AskInput); }
                }, priority: 120);
            // A lord who caught you and demands your surrender: the game goes straight to this branch and never
            // shows hero_main_options, so Talk needs its own entry here. "Back" returns to the demand.
            starter.AddPlayerLine("diplomacyai_d_start_s", SurrenderDemandOptions, "diplomacyai_d_wait", L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                () => S.Get.UseDialogStyle && CanTalkHero(),
                () =>
                {
                    ResetReturn();
                    _fromSurrenderDemand = true;
                    var s = ChatSession.StartDialog(Speaker.FromHero(Hero.OneToOneConversationHero));
                    if (s != null) { s.WithPictures = false; s.WithVideo = false; MainThread.Post(s.AskInput); }
                }, priority: 120);
            // Same from your party's prisoner branch. "Back" returns to that branch (diplomacyai_d_ret_p)
            starter.AddPlayerLine("diplomacyai_d_start_p", PrisonerOptions, "diplomacyai_d_wait", L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                () => S.Get.UseDialogStyle && CanTalkHero(),
                () =>
                {
                    ResetReturn();
                    _fromPrisonerBranch = true;
                    var s = ChatSession.StartDialog(Speaker.FromHero(Hero.OneToOneConversationHero));
                    if (s != null) { s.WithPictures = false; s.WithVideo = false; MainThread.Post(s.AskInput); }
                }, priority: 120);
            // The same, with a picture of each moment (only with an image service set up)
            starter.AddPlayerLine("diplomacyai_d_start_hi", "diplomacyai_menu_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df42", "{=!}Hablar con imagen de la escena"),
                () => World.SceneImages.TalkEnabled && CanTalkHero(),
                () =>
                {
                    ResetReturn();
                    var s = ChatSession.StartDialog(Speaker.FromHero(Hero.OneToOneConversationHero));
                    if (s != null) { s.WithPictures = true; s.WithVideo = false; MainThread.Post(s.AskInput); }
                }, priority: 119);
            starter.AddPlayerLine("diplomacyai_d_start_ri", "diplomacyai_rmenu_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df42", "{=!}Hablar con imagen de la escena"),
                () => World.SceneImages.TalkEnabled && CanTalkResident(false),
                () =>
                {
                    ResetReturn();
                    _bandReturn = "town_or_village_player";
                    var s = ChatSession.StartDialog(ResidentSpeaker(null, false));
                    if (s != null) { s.WithPictures = true; s.WithVideo = false; MainThread.Post(s.AskInput); }
                }, priority: 119);
            // The same, with a video of each moment (only with a video service set up)
            starter.AddPlayerLine("diplomacyai_d_start_hv", "diplomacyai_menu_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df43", "{=!}Hablar con vídeo de la escena"),
                () => World.SceneVideos.Enabled && CanTalkHero(),
                () =>
                {
                    ResetReturn();
                    var s = ChatSession.StartDialog(Speaker.FromHero(Hero.OneToOneConversationHero));
                    if (s != null) { s.WithVideo = true; s.WithPictures = false; MainThread.Post(s.AskInput); }
                }, priority: 118);
            starter.AddPlayerLine("diplomacyai_d_start_rv", "diplomacyai_rmenu_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df43", "{=!}Hablar con vídeo de la escena"),
                () => World.SceneVideos.Enabled && CanTalkResident(false),
                () =>
                {
                    ResetReturn();
                    _bandReturn = "town_or_village_player";
                    var s = ChatSession.StartDialog(ResidentSpeaker(null, false));
                    if (s != null) { s.WithVideo = true; s.WithPictures = false; MainThread.Post(s.AskInput); }
                }, priority: 118);
            // An adult child of yours born out of wedlock: you acknowledge them before everyone
            starter.AddPlayerLine("diplomacyai_acknowledge", "hero_main_options", "diplomacyai_acknowledge_reply", L.T("DAI_e7b1c823", "{=!}Te reconozco como hijo mío. Desde hoy eres de verdad parte de nuestra familia."),
                () => Baseborn.CanAcknowledge(Hero.OneToOneConversationHero),
                () => Baseborn.Acknowledge(Hero.OneToOneConversationHero), priority: 101,
                clickableConditionDelegate: (out TextObject why) => Baseborn.CanPayLegitimize(out why));
            starter.AddDialogLine("diplomacyai_acknowledge_reply", "diplomacyai_acknowledge_reply", "lord_pretalk", L.T("DAI_e7b1c824", "{=!}*se te queda mirando un largo momento* Toda la vida esperando oír eso."),
                null, null, priority: 100);
            // Concubines: part ways, make it a marriage, or take one away from another
            starter.AddPlayerLine("diplomacyai_concubine_part", "hero_main_options", "diplomacyai_concubine_part_reply", L.T("DAI_e7b1de23", "{=!}Creo que ha llegado el momento de separarnos."),
                () => Concubines.IsWithPlayer(Hero.OneToOneConversationHero),
                () => { var h = Hero.OneToOneConversationHero; var msg = Concubines.End(h); if (!string.IsNullOrEmpty(msg)) WorldSim.Say(msg, TaleWorlds.Library.Colors.Yellow); }, priority: 500);
            starter.AddDialogLine("diplomacyai_concubine_part_reply", "diplomacyai_concubine_part_reply", "lord_pretalk", L.T("DAI_e7b1de24", "{=!}Si insistes. Adiós."),
                null, null, priority: 100);
            starter.AddPlayerLine("diplomacyai_concubine_marry", "hero_main_options", "diplomacyai_concubine_marry_reply", L.T("DAI_e7b1de25", "{=!}Quiero hacer oficial lo nuestro. ¿Te casarás conmigo?"),
                () => Concubines.IsWithPlayer(Hero.OneToOneConversationHero) && Hero.MainHero.Spouse == null,
                () => { var h = Hero.OneToOneConversationHero; Campaign.Current.ConversationManager.ConversationEndOneShot += () => NpcActions.WedConcubine(h); }, priority: 600);
            starter.AddDialogLine("diplomacyai_concubine_marry_reply", "diplomacyai_concubine_marry_reply", "close_window", L.T("DAI_e7b1de26", "{=!}¡Preparémoslo, entonces!"),
                null, null, priority: 100);
            // Romance with someone kinship or sex would keep out: the player can mark them as open to it
            starter.AddPlayerLine("diplomacyai_romance_force_on", "diplomacyai_menu_opts", "diplomacyai_romance_force_on_reply", L.T("DAI_e7b1de40", "{=!}(Forzar que este personaje pueda tener romance.)"),
                () => Bonds.CanForceRomance(Hero.OneToOneConversationHero),
                () => Bonds.SetRomanceForced(Hero.OneToOneConversationHero, true), priority: 10);
            starter.AddDialogLine("diplomacyai_romance_force_on_reply", "diplomacyai_romance_force_on_reply", "lord_pretalk", L.T("DAI_e7b1de41", "{=!}(Ahora este personaje puede tener romance contigo.)"),
                null, null, priority: 100);
            starter.AddPlayerLine("diplomacyai_romance_force_off", "diplomacyai_menu_opts", "diplomacyai_romance_force_off_reply", L.T("DAI_e7b1de42", "{=!}(Quitar el romance forzado de este personaje.)"),
                () => Bonds.RomanceForced(Hero.OneToOneConversationHero),
                () => Bonds.SetRomanceForced(Hero.OneToOneConversationHero, false), priority: 10);
            starter.AddDialogLine("diplomacyai_romance_force_off_reply", "diplomacyai_romance_force_off_reply", "lord_pretalk", L.T("DAI_e7b1de43", "{=!}(Ya no se fuerza el romance con este personaje.)"),
                null, null, priority: 100);
            starter.AddPlayerLine("diplomacyai_concubine_steal", "hero_main_options", "diplomacyai_concubine_steal_reply", L.T("DAI_e7b1de20", "{=!}Vente conmigo. Deja lo que tienes con tu amante."),
                () => Concubines.CanSteal(Hero.OneToOneConversationHero),
                () => Concubines.Steal(Hero.OneToOneConversationHero), priority: 700);
            starter.AddDialogLine("diplomacyai_concubine_steal_reply", "diplomacyai_concubine_steal_reply", "lord_pretalk", L.T("DAI_e7b1de21", "{=!}Mi corazón solo late por ti. Iré contigo."),
                null, null, priority: 100);            // On the map: dismount and talk face to face in a terrain scene
            starter.AddPlayerLine("diplomacyai_maptalk", "diplomacyai_menu_opts", "close_window", L.T("DAI_e7b1df44", "{=!}Desmontemos y hablemos cara a cara."),
                () => Scenes.MapTalk.CanOffer(Hero.OneToOneConversationHero),
                () => Scenes.MapTalk.Queue(Hero.OneToOneConversationHero), priority: 119);
            // Townsfolk in every branch of the game's where one is met: the tavern, the arena, the shops, the guards, the
            // alleys, the children... Each has its own branch in the game, and "Back" returns to it.
            foreach (var b in ResidentBranches)
            {
                string back = b.Token, role = b.Role;
                bool child = b.Child;
                bool menu = back == "town_or_village_player";
                if (menu)
                {
                    starter.AddPlayerLine("diplomacyai_rmenu", back, "diplomacyai_rmenu", L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                        () => S.Get.UseDialogStyle && CanTalkResident(child), () => { ResetReturn(); _bandReturn = back; }, priority: 120);
                    starter.AddDialogLine("diplomacyai_rmenu_listen", "diplomacyai_rmenu", "diplomacyai_rmenu_opts", L.T("DAI_a5da1c9c", "{=!}*te escucha*"), null, null, priority: 110);
                    starter.AddPlayerLine("diplomacyai_rmenu_back", "diplomacyai_rmenu_opts", "diplomacyai_d_ret", L.T("DAI_1df7d173", "{=!}Volver"), null, () => { _bandReturn = back; }, priority: 1);
                }
                starter.AddPlayerLine("diplomacyai_d_start_res_" + back, menu ? "diplomacyai_rmenu_opts" : back, "diplomacyai_d_wait", menu ? L.T("DAI_e7b1df41", "{=!}Hablar") : L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                    () => (menu || S.Get.UseDialogStyle) && CanTalkResident(child),
                    () =>
                    {
                        ResetReturn();
                        _bandReturn = back;
                        var s = ChatSession.StartDialog(ResidentSpeaker(role, child));
                        if (s != null) { s.WithPictures = false; s.WithVideo = false; MainThread.Post(s.AskInput); }
                    }, priority: 120);
                starter.AddDialogLine("diplomacyai_d_ret_res_" + back, "diplomacyai_d_ret", back, L.T("DAI_fb96809a", "{=!}¿Algo más?"),
                    () => _bandReturn == back && Hero.OneToOneConversationHero == null && TaleWorlds.MountAndBlade.Mission.Current != null, null, priority: 126);
            }

            // Parties on the map: the leader of some bandits (whether they attack you or you approach them), a caravan,
            // villagers, a patrol, a minor faction, one of your own caravans, a party breaking up. Each has its own branch
            // in the game, and "Back" returns to it.
            foreach (var b in PartyBranches)
            {
                string back = b.Token, role = b.Role;
                starter.AddPlayerLine("diplomacyai_d_start_" + back, back, "diplomacyai_d_wait", L.T("DAI_9a8d90d8", "{=!}Hablar [Diplomacy AI]"),
                    () => S.Get.UseDialogStyle && CanTalkParty(),
                    () =>
                    {
                        ResetReturn();
                        _bandReturn = back;
                        var s = ChatSession.StartDialog(PartySpeaker(role));
                        if (s != null) { s.WithPictures = false; s.WithVideo = false; MainThread.Post(s.AskInput); }
                    }, priority: 120);
                starter.AddDialogLine("diplomacyai_d_ret_" + back, "diplomacyai_d_ret", back, L.T("DAI_fb96809a", "{=!}¿Algo más?"),
                    () => _bandReturn == back && TaleWorlds.MountAndBlade.Mission.Current == null, null, priority: 126);
            }

            // The NPC "waits" while you type. The options here are evaluated BEFORE you type,
            // so they can only be "See their reply" / "Back".
            starter.AddDialogLine("diplomacyai_d_wait", "diplomacyai_d_wait", "diplomacyai_d_optw", "{=!}{DAI_DLG}",
                () => { MBTextManager.SetTextVariable("DAI_DLG", new TextObject(L.T("DAI_58ce073f", "{=!}(Envía tu mensaje y espera su respuesta)"))); return true; },
                null, priority: 120);
            starter.AddPlayerLine("diplomacyai_d_view", "diplomacyai_d_optw", "diplomacyai_d_show", L.T("DAI_98823032", "{=!}Ver su respuesta"),
                () => Cur() != null, null, priority: 130);
            starter.AddPlayerLine("diplomacyai_d_backw", "diplomacyai_d_optw", "diplomacyai_d_ret", L.T("DAI_0042ce81", "{=!}Volver"),
                () => true, null, priority: 110);

            // After seeing the reply. While a reply that ends or turns the talk is held, Continue is the only way on.
            bool Open(ChatSession c) => c != null && !c.Holding;
            starter.AddPlayerLine("diplomacyai_d_say", "diplomacyai_d_opts", "diplomacyai_d_wait", L.T("DAI_92eb34bb", "{=!}Decir algo más"),
                () => { var c = Cur(); return Open(c) && !c.Ended; },
                () => { var c = Cur(); if (c != null) { c.WithPictures = false; c.WithVideo = false; MainThread.Post(c.AskInput); } }, priority: 125);
            starter.AddPlayerLine("diplomacyai_d_say_pic", "diplomacyai_d_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df82", "{=!}Decir algo más con imagen de la escena"),
                () => { var c = Cur(); return Open(c) && !c.Ended && World.SceneImages.TalkEnabled; },
                () => { var c = Cur(); if (c != null) { c.WithPictures = true; c.WithVideo = false; MainThread.Post(c.AskInput); } }, priority: 124);
            starter.AddPlayerLine("diplomacyai_d_say_vid", "diplomacyai_d_opts", "diplomacyai_d_wait", L.T("DAI_e7b1df83", "{=!}Decir algo más con vídeo de la escena"),
                () => { var c = Cur(); return Open(c) && !c.Ended && World.SceneVideos.Enabled && !World.SceneVideos.Busy; },
                () => { var c = Cur(); if (c != null) { c.WithVideo = true; c.WithPictures = false; MainThread.Post(c.AskInput); } }, priority: 124);
            // Whole conversation in a scrollable window
            starter.AddPlayerLine("diplomacyai_d_log", "diplomacyai_d_opts", "diplomacyai_d_show", L.T("DAI_cdf7046b", "{=!}Repasar lo hablado"),
                () => { var c = Cur(); return Open(c) && c.Who != null && c.Who.Memory.Turns.Count > 2; },
                () => { var c = Cur(); if (c != null) { var who = c.Who; MainThread.Post(() => UI.Books.OpenTranscript(who)); } }, priority: 109);
            starter.AddPlayerLine("diplomacyai_d_video_make", "diplomacyai_d_opts", "diplomacyai_d_show", L.T("DAI_e7b1c85f", "{=!}Grabar esta escena en vídeo"),
                () => { var c = Cur(); return Open(c) && c.CanMakeVideo && !c.HasVideo; },
                () => { var c = Cur(); if (c != null) MainThread.Post(c.MakeVideo); }, priority: 106);
            starter.AddPlayerLine("diplomacyai_d_video_show", "diplomacyai_d_opts", "diplomacyai_d_show", L.T("DAI_e7b1c860", "{=!}Ver el vídeo"),
                () => { var c = Cur(); return Open(c) && c.HasVideo; },
                () => { var c = Cur(); if (c != null) MainThread.Post(c.ShowVideo); }, priority: 122);
            starter.AddPlayerLine("diplomacyai_d_picture", "diplomacyai_d_opts", "diplomacyai_d_show", L.T("DAI_e7b1c7d1", "{=!}Ver la escena"),
                () => { var c = Cur(); return Open(c) && c.HasPicture; },
                () => { var c = Cur(); if (c != null) MainThread.Post(c.ShowPicture); }, priority: 123);
            // The last reply went wrong: the player says how, and it may become a lesson
            starter.AddPlayerLine("diplomacyai_d_flag", "diplomacyai_d_opts", "diplomacyai_d_show", L.T("DAI_e7b1c7b6", "{=!}Señalar un error de la IA"),
                () => { var c = Cur(); return Open(c) && c.CanReport; },
                () => { var c = Cur(); if (c != null) MainThread.Post(c.ReportMistake); }, priority: 108);
            starter.AddPlayerLine("diplomacyai_d_leave", "diplomacyai_d_opts", "close_window", L.T("DAI_41e43789", "{=!}Marcharse"),
                () => { var c = Cur(); return Open(c) && c.Ended; },
                LeaveMapEncounter, priority: 124);
            starter.AddPlayerLine("diplomacyai_d_back", "diplomacyai_d_opts", "diplomacyai_d_ret", L.T("DAI_0042ce81", "{=!}Volver"),
                () => { var c = Cur(); return c == null || (!c.Holding && !c.Ended); }, null, priority: 110);

            // The reply that ends or turns the talk: read it, hear it out, then Continue carries it out. Pressed while the
            // voice still speaks, it waits and goes on by itself when the voice ends.
            starter.AddPlayerLine("diplomacyai_d_cont", "diplomacyai_d_opts", "diplomacyai_d_hold", L.T("DAI_e7b1ca08", "{=!}Continuar"),
                () => { var c = Cur(); return c != null && c.Holding; },
                () => { var c = Cur(); c?.Continue(); }, priority: 200);
            starter.AddDialogLine("diplomacyai_d_hold_wait", "diplomacyai_d_hold", "diplomacyai_d_opts", "{=!}{DAI_DLG}",
                () =>
                {
                    var c = Cur();
                    if (c == null || !c.Holding) return false;
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + c.WaitVoiceText()));
                    return true;
                }, null, priority: 130);
            // It was carried out and the talk is over: what came of it, then the conversation closes
            starter.AddDialogLine("diplomacyai_d_hold_end", "diplomacyai_d_hold", "close_window", "{=!}{DAI_DLG}",
                () =>
                {
                    var c = Cur();
                    if (c == null || !c.Ended) return false;
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + c.ConsumeDialogText()));
                    return true;
                }, LeaveMapEncounter, priority: 125);
            // It was carried out and the talk goes on (a new companion, a walk together)
            starter.AddDialogLine("diplomacyai_d_hold_go", "diplomacyai_d_hold", "diplomacyai_d_opts", "{=!}{DAI_DLG}",
                () =>
                {
                    var c = Cur();
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + (c?.ConsumeDialogText() ?? "...")));
                    return true;
                }, null, priority: 120);

            // The reply in the dialogue box. If they're still thinking, loop back to "See their reply".
            starter.AddDialogLine("diplomacyai_d_think", "diplomacyai_d_show", "diplomacyai_d_optw", "{=!}{DAI_DLG}",
                () =>
                {
                    var c = Cur();
                    if (c == null || !c.IsWaiting) return false;
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + c.ConsumeDialogText()));
                    return true;
                }, null, priority: 130);
            starter.AddDialogLine("diplomacyai_d_show", "diplomacyai_d_show", "diplomacyai_d_opts", "{=!}{DAI_DLG}",
                () =>
                {
                    var c = Cur();
                    MBTextManager.SetTextVariable("DAI_DLG", new TextObject("{=!}" + (c?.ConsumeDialogText() ?? "...")));
                    return true;
                }, null, priority: 120);

            // Back to the game's normal options
            // (to the prisoner branch if we came from there, since the game's exit lives in it: "Don't do anything stupid..." -> close)
            starter.AddDialogLine("diplomacyai_d_ret_p", "diplomacyai_d_ret", PrisonerOptions, L.T("DAI_fb96809a", "{=!}¿Algo más?"),
                () => _fromPrisonerBranch && IsMainPartyPrisoner(), null, priority: 125);
            starter.AddDialogLine("diplomacyai_d_ret_s", "diplomacyai_d_ret", SurrenderDemandOptions, L.T("DAI_e7b1c4d7", "{=!}¿Y bien? ¿Os rendís o no?"),
                () => _fromSurrenderDemand && Hero.OneToOneConversationHero != null, null, priority: 124);
            // An enemy who rode the player down spoke first: "Back" goes to the game's own hostile encounter (its greeting,
            // then the surrender demand or whatever the game has for this meeting), as if the talk had not happened
            starter.AddDialogLine("diplomacyai_d_ret_hostile", "diplomacyai_d_ret", "start", L.T("DAI_e7b1ca09", "{=!}Basta de palabras."),
                () => _fromHostileInit && Hero.OneToOneConversationHero != null && TaleWorlds.MountAndBlade.Mission.Current == null,
                () => _fromHostileInit = false, priority: 127);
            starter.AddDialogLine("diplomacyai_d_ret_h", "diplomacyai_d_ret", "hero_main_options", L.T("DAI_fb96809a", "{=!}¿Algo más?"),
                () => Hero.OneToOneConversationHero != null, null, priority: 120);
            starter.AddDialogLine("diplomacyai_d_ret_r", "diplomacyai_d_ret", "town_or_village_player", L.T("DAI_fb96809a", "{=!}¿Algo más?"),
                () => Hero.OneToOneConversationHero == null, null, priority: 110);
        }

        /// <summary>Player options when talking to a prisoner in your party (PrisonerRecruitCampaignBehavior).</summary>
        private const string PrisonerOptions = "prisoner_recruit_start_player";
        /// <summary>The current Diplomacy AI chat was started from the prisoner branch.</summary>
        private static bool _fromPrisonerBranch;
        /// <summary>Player options after a hostile lord's surrender demand (LordConversationsCampaignBehavior).</summary>
        private const string SurrenderDemandOptions = "player_responds_to_surrender_demand";
        private static bool _fromSurrenderDemand;

        /// <summary>The hero you're talking to is a prisoner in your party (same check the game uses for its branch).</summary>
        private static bool IsMainPartyPrisoner()
        {
            try
            {
                var c = CharacterObject.OneToOneConversationCharacter;
                return c != null && c.IsHero && Hero.OneToOneConversationHero != null
                       && TaleWorlds.CampaignSystem.Party.MobileParty.MainParty?.PrisonRoster?.Contains(c) == true;
            }
            catch { return false; }
        }

        private static bool CanTalkHero()
        {
            var h = Hero.OneToOneConversationHero;
            return h != null && h != Hero.MainHero && h.IsAlive && !h.IsChild;
        }

        private struct Branch
        {
            public string Token;    // the game's player-options state the talk line is added to, and where "Back" returns
            public string Role;     // what the character is there, for the prompt (null = from their occupation)
            public bool Child;      // a branch for children only
            public Branch(string token, string role, bool child = false) { Token = token; Role = role; Child = child; }
        }

        /// <summary>
        /// The game's own branches where a townsperson (an agent in the scene, not a hero) waits for the player's choice,
        /// checked against SandBox.dll and TaleWorlds.CampaignSystem.dll 1.5.7: CommonVillagers, Guards, TavernEmployees,
        /// BoardGame, Barber, Traders, Crafting, WorkshopsCharacters, ArenaMaster, Recruitment and Alley campaign behaviors.
        /// </summary>
        private static readonly Branch[] ResidentBranches =
        {
            new Branch("town_or_village_player", null),
            new Branch("town_or_village_player_children_post_rhyme", "a child of this place, out playing in the streets", true),
            new Branch("town_or_village_children_player_no_rhyme", "a child of this place, on the way back to their parents", true),
            new Branch("town_or_village_escorting", "a local who is walking the stranger to the person they asked for"),
            new Branch("prison_guard_talk", "guard of the prison here, who keeps the keys and the prisoners"),
            new Branch("diplomacyai_guard_opts", "guard on duty here, keeping an eye on the streets"),
            new Branch("castle_guard_talk", "guard at the door of the lord's hall, who decides who goes in"),
            new Branch("tavernkeeper_talk", "keeper of this tavern: you pour, cook, rent rooms and hear every rumour"),
            new Branch("tavernmaid_talk", "serving maid in this tavern"),
            new Branch("talk_bard_player", "musician who plays and sings in this tavern for coins"),
            new Branch("ransom_broker_intro", "ransom broker: you buy prisoners and arrange ransoms between enemies"),
            new Branch("ransom_broker_info_talk", "ransom broker: you buy prisoners and arrange ransoms between enemies"),
            new Branch("ransom_broker_talk", "ransom broker: you buy prisoners and arrange ransoms between enemies"),
            new Branch("taverngamehost_talk", "host of the board games in this tavern, who plays against all comers for bets"),
            new Branch("barber_question1", "barber, who cuts hair and trims beards"),
            new Branch("weaponsmith_talk_player", "weapon seller in the market"),
            new Branch("blacksmith_player", "blacksmith who works the forge"),
            new Branch("shopworker_npc_player", "worker in a workshop here"),
            new Branch("player_options", "worker in a workshop that belongs to the stranger in front of you, your employer"),
            new Branch("arena_intro_1", "master of the arena: you run the practice fights and the tournaments"),
            new Branch("arena_intro_1a", "master of the arena: you run the practice fights and the tournaments"),
            new Branch("arena_master_talk", "master of the arena: you run the practice fights and the tournaments"),
            new Branch("arena_master_post_practice_fight_talk", "master of the arena: you run the practice fights and the tournaments"),
            new Branch("mercenary_tavern_talk", "leader of a few mercenaries waiting in the tavern for someone to hire them"),
            new Branch("alley_player_owned_start_thug", "a thug of the gang that holds one of the alleys for the stranger in front of you, your boss"),
            new Branch("alley_player_owned_start", "the one who runs an alley here for the stranger in front of you, your boss"),
            new Branch("alley_talk_start", "a thug of the gang that controls this alley"),
            new Branch("alley_talk_start_confront", "a thug of the gang that controls this alley, ready for a fight"),
            new Branch("alley_first_talk_start", "a thug of the gang that controls this alley"),
            new Branch("alley_options", "a thug of the gang that controls this alley"),
        };

        /// <summary>
        /// The game's branches for parties met on the map: BanditInteractions ("bandit_attacker" if you approach them,
        /// "bandit_defender" if they attack you, minor factions), Caravans (also your own), Villagers, PatrolParties and
        /// DisbandParty. The leader can be a hero (a minor faction, your caravan master) or not.
        /// </summary>
        private static readonly Branch[] PartyBranches =
        {
            new Branch("bandit_attacker", null),
            new Branch("bandit_defender", null),
            new Branch("minor_faction_talk_hostile_response", null),
            new Branch("caravan_talk", null),
            new Branch("player_caravan_talk_start", "the master of a caravan that trades for the stranger in front of you, your employer"),
            new Branch("player_caravan_talk_end", "the master of a caravan that trades for the stranger in front of you, your employer"),
            new Branch("village_farmer_talk", null),
            new Branch("patrol_talk_start_1", "the leader of a patrol that keeps the roads around its town safe"),
            new Branch("disbanding_leaderless_party_start_response", "one of a party whose leader is gone: the men are breaking up and going home"),
        };

        /// <summary>Branch that "Back" returns to when the current chat started in one of the branches above.</summary>
        private static string _bandReturn;
        /// <summary>The current chat began with an enemy who rode the player down (initiative).</summary>
        private static bool _fromHostileInit;

        /// <summary>A new chat entry: forget where the last one came from.</summary>
        private static void ResetReturn()
        {
            _bandReturn = null;
            _fromPrisonerBranch = false;
            _fromSurrenderDemand = false;
            _fromHostileInit = false;
        }

        private static void OnConversationEnded(IEnumerable<CharacterObject> _) => ResetReturn();

        /// <summary>On the map, talking to a party is an encounter: leaving the talk leaves it, as the game's farewell does.</summary>
        private static void LeaveMapEncounter()
        {
            try { if (PlayerEncounter.Current != null && !PlayerEncounter.InsideSettlement && !Combat.KeepEncounter) PlayerEncounter.LeaveEncounter = true; }
            catch (Exception ex) { Log.Error("Leaving", ex); }
        }

        /// <summary>Talk with the one leading a party on the map, a hero or not.</summary>
        private static bool CanTalkParty()
        {
            if (CanTalkBand()) return true;
            try
            {
                var h = Hero.OneToOneConversationHero;
                return TaleWorlds.MountAndBlade.Mission.Current == null && CanTalkHero() && h.PartyBelongedTo != null && h.PartyBelongedTo.LeaderHero == h;
            }
            catch { return false; }
        }

        private static Speaker PartySpeaker(string role)
        {
            var h = Hero.OneToOneConversationHero;
            if (h != null) return Speaker.FromHero(h);
            var s = BandSpeaker();
            if (s != null) s.Role = role;
            return s;
        }

        private static Speaker ResidentSpeaker(string role, bool child)
        {
            var cm = Campaign.Current?.ConversationManager;
            var c = cm?.OneToOneConversationCharacter;
            if (c == null) return null;
            var s = Speaker.FromResident(c, cm.OneToOneConversationAgent);
            s.Role = role;
            // a child branch can still put an adult in front of you: only a real child gets the child rules
            s.KnownChild = child && c != null && c.Age < 18f;
            return s;
        }

        /// <summary>The lordless party you're talking to on the map right now.</summary>
        private static TaleWorlds.CampaignSystem.Party.MobileParty BandParty()
        {
            try
            {
                if (TaleWorlds.MountAndBlade.Mission.Current != null) return null;
                // When bandits attack you, the conversation party may only be reachable through the encounter
                var p = TaleWorlds.CampaignSystem.Party.MobileParty.ConversationParty ?? (PlayerEncounter.Current != null ? PlayerEncounter.EncounteredMobileParty : null);
                return p != null && p.IsActive && !p.IsMainParty && p.LeaderHero == null ? p : null;
            }
            catch { return null; }
        }

        private static bool CanTalkBand()
        {
            try
            {
                if (!S.Get.EnableResidents || Hero.OneToOneConversationHero != null) return false;
                var c = Campaign.Current?.ConversationManager?.OneToOneConversationCharacter;
                return c != null && !c.IsHero && BandParty() != null;
            }
            catch { return false; }
        }

        private static readonly Prompt.Tpl TAmbush = new Prompt.Tpl("npc_initiative/bandit_ambush.txt",
@"You lead a band of outlaws ({theirs} men) and you have just caught {player}'s party ({yours} men) on the road and barred its way. They carry {purse} denars.{sea}
Speak first, as the leader of such men would: make your demand (their purse, their goods, a toll, or their lives), boast, or test them. Weigh the odds honestly: with fewer men than them you bluff, bargain or look for a way out; with many more you press hard.
How it ends is decided by what is said, with your actions: take their money (take_gold), let them pass (let_pass), attack them (attack), surrender to them if you are beaten, or, if they offer something better than the road, join them with your whole band. Do not settle it in your very first words.");
        private static readonly Prompt.Tpl TAmbushSea = new Prompt.Tpl("npc_initiative/bandit_ambush_sea.txt", " You are pirates, and it is at sea: you have come alongside their ship.");

        /// <summary>Bandits stopped the player (the game's "bandit_defender" branch). Runs the game's own condition so its later lines have their texts.</summary>
        private static bool BanditAmbush()
        {
            try
            {
                var party = PlayerEncounter.EncounteredParty;
                if (PlayerEncounter.Current == null || party == null || !party.IsMobile || party.MapFaction == null || !party.MapFaction.IsBanditFaction) return false;
                if (PlayerEncounter.PlayerIsAttacker) return false;
                var behavior = Campaign.Current.GetCampaignBehavior<TaleWorlds.CampaignSystem.CampaignBehaviors.BanditInteractionsCampaignBehavior>();
                var cond = HarmonyLib.AccessTools.Method(typeof(TaleWorlds.CampaignSystem.CampaignBehaviors.BanditInteractionsCampaignBehavior), "bandit_start_defender_condition");
                if (behavior == null || cond == null) return false;      // without its texts, its own lines would come out empty
                return (bool)cond.Invoke(behavior, null);
            }
            catch (Exception ex) { Log.Error("Bandit ambush?", ex); return false; }
        }

        private static Speaker BandSpeaker()
        {
            var p = BandParty();
            var c = Campaign.Current?.ConversationManager?.OneToOneConversationCharacter;
            return p == null || c == null ? null : Speaker.FromBand(c, p);
        }

        /// <summary>
        /// A townsperson in a scene. Children only in the game's branches for children, where the prompt keeps them
        /// children (no actions, nothing romantic or violent; romance is for adult heroes only anyway).
        /// </summary>
        private static bool CanTalkResident(bool childBranch)
        {
            if (!S.Get.EnableResidents) return false;
            var cm = Campaign.Current?.ConversationManager;
            var c = cm?.OneToOneConversationCharacter;
            return c != null && !c.IsHero && cm.OneToOneConversationAgent != null && (childBranch || c.Age >= 16);
        }

        private static System.Reflection.MethodInfo _guardLine;
        private static bool _guardLineMissing;

        /// <summary>
        /// The game's own check for a soldier on guard duty in a settlement (SandBox GuardsCampaignBehavior), which also
        /// sets {GUARD_COMMENT} to the line he would say. Asked through the game so his words and his conditions stay the
        /// game's; false when that behaviour or method is not there (another game version).
        /// </summary>
        private static bool GuardOnDutyLine()
        {
            try
            {
                if (_guardLineMissing) return false;
                var beh = Campaign.Current?.GetCampaignBehavior<SandBox.CampaignBehaviors.GuardsCampaignBehavior>();
                if (beh == null) return false;
                if (_guardLine == null)
                {
                    _guardLine = HarmonyLib.AccessTools.Method(typeof(SandBox.CampaignBehaviors.GuardsCampaignBehavior), "conversation_guard_start_on_condition");
                    if (_guardLine == null) { _guardLineMissing = true; Log.Warn("Guards: the game's guard line was not found; guards on duty keep the game's own talk"); return false; }
                }
                return (bool)_guardLine.Invoke(beh, null);
            }
            catch (Exception ex) { Log.Error("Guards: the game's guard line", ex); _guardLineMissing = true; return false; }
        }
    }
}
