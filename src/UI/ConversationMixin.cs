using System;
using System.Collections.Generic;
using System.Linq;
using DiplomacyAI.Core;
using DiplomacyAI.Dialogue;
using DiplomacyAI.Memory;
using DiplomacyAI.Settings;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Conversation;
using TaleWorlds.Library;

namespace DiplomacyAI.UI
{
    public class DaiHistoryLineVM : ViewModel
    {
        private string _speaker = "", _text = "";
        private bool _isPlayer;
        [DataSourceProperty] public string Speaker { get => _speaker; set { if (value != _speaker) { _speaker = value; OnPropertyChangedWithValue(value, nameof(Speaker)); } } }
        [DataSourceProperty] public string Text { get => _text; set { if (value != _text) { _text = value; OnPropertyChangedWithValue(value, nameof(Text)); } } }
        [DataSourceProperty] public bool IsPlayer { get => _isPlayer; set { if (value != _isPlayer) { _isPlayer = value; OnPropertyChangedWithValue(value, nameof(IsPlayer)); OnPropertyChanged(nameof(IsNpc)); } } }
        [DataSourceProperty] public bool IsNpc => !_isPlayer;
    }

    /// <summary>
    /// Adds to the game's conversation screen: relation, trust and romance bars next to the name (plus a warning when they
    /// suspect lies or there's tension), and a button that opens a scrollable history of past talks above the dialogue box.
    /// During an Diplomacy AI talk it also feeds the scrollable panel that replaces the game's text inside the box
    /// (ConversationTalkPanel) with every line of the current talk.
    /// </summary>
    [ViewModelMixin("Refresh")]
    internal sealed class ConversationMixin : BaseViewModelMixin<MissionConversationVM>
    {
        private static WeakReference<ConversationMixin> _current;
        private static float _since;

        private bool _cardVisible;
        private bool _statsVisible, _trustVisible, _romanceVisible, _tensionVisible, _warnVisible, _historyAvailable, _historyVisible;
        private string _relationText = "", _trustText = "", _romanceText = "", _tensionText = "", _warnText = "", _historyLabel = "";
        private int _relationFill, _trustFill, _romanceFill, _tensionFill, _scrollVersion;
        private bool _moodVisible, _romanceInfoVisible, _familyVisible;
        private string _moodText = "", _knownText = "", _romanceInfoText = "", _familyText = "";
        private MBBindingList<DaiHistoryLineVM> _history = new MBBindingList<DaiHistoryLineVM>();
        private string _historyOf;
        private int _historyCount = -1;

        // ---- the current talk in the dialogue box (ConversationTalkPanel)
        private static float _talkSince;
        private bool _talkActive, _nativeTextVisible = true;
        private int _talkScrollVersion, _talkAnchor = -1;
        private MBBindingList<DaiTalkLineVM> _talkLines = new MBBindingList<DaiTalkLineVM>();
        private ChatSession _talkOf;
        private int _talkRevision = -1;
        private ChatSession.TalkKind? _pendingKind;
        private DaiTalkLineVM _pendingVm;

        public ConversationMixin(MissionConversationVM vm) : base(vm)
        {
            _current = new WeakReference<ConversationMixin>(this);
            try { Recompute(); } catch (Exception ex) { Log.Error("Conversation: bars", ex); }
            try { UpdateTalk(); } catch (Exception ex) { Log.Error("Conversation: talk panel", ex); }
        }

        /// <summary>True while the bars are on screen, so the stats line under the reply can be skipped.</summary>
        public static bool ShowingStats
        {
            get { try { return _current != null && _current.TryGetTarget(out var m) && m._statsVisible; } catch { return false; } }
        }

        /// <summary>
        /// Replaces the text in the game's dialogue box without moving the conversation. Used while a reply is still being
        /// written. The game puts its own text back the next time the conversation advances. False if there is no box.
        /// </summary>
        public static bool SetDialogText(string text)
        {
            try
            {
                if (_current == null || !_current.TryGetTarget(out var m)) return false;
                var vm = m.ViewModel;
                if (vm == null) return false;
                vm.DialogText = text ?? "";
                return true;
            }
            catch { return false; }
        }

        /// <summary>Runs twice a second. The numbers change after each reply and the game doesn't refresh its screen on its own.</summary>
        public static void Tick(float dt)
        {
            // the talk panel follows the reply as it is written, at the pace ChatSession paints it
            _talkSince += dt;
            if (_talkSince >= 0.1f)
            {
                _talkSince = 0f;
                try { if (_current != null && _current.TryGetTarget(out var t)) t.UpdateTalk(); }
                catch (Exception ex) { Log.Error("Conversation: talk panel", ex); }
            }
            _since += dt;
            if (_since < 0.5f) return;
            _since = 0f;
            try { if (_current != null && _current.TryGetTarget(out var m)) m.Recompute(); }
            catch (Exception ex) { Log.Error("Conversation: bars", ex); }
        }

        public override void OnRefresh()
        {
            try { Recompute(); } catch (Exception ex) { Log.Error("Conversation: bars", ex); }
            // the conversation moved to another line: our panel or the game's text, at once, so neither flashes
            try { UpdateTalk(); } catch (Exception ex) { Log.Error("Conversation: talk panel", ex); }
        }

        // Our player options in the Diplomacy AI dialogue states (DiplomacyAIBehavior.AddDialogStyleLines). While one of them is
        // on screen the box belongs to our talk; anywhere else (the game's own branches, "Anything else?") it is the game's.
        private static readonly HashSet<string> TalkOptions = new HashSet<string>
        {
            "diplomacyai_d_view", "diplomacyai_d_backw", "diplomacyai_d_say", "diplomacyai_d_log", "diplomacyai_d_video_make", "diplomacyai_d_video_show",
            "diplomacyai_d_picture", "diplomacyai_d_flag", "diplomacyai_d_leave", "diplomacyai_d_back", "diplomacyai_d_cont",
        };

        private static bool InOurTalk(ChatSession c)
        {
            if (c == null || !ChatSession.IsBusy || ChatSession.Active != c || !c.IsDialogMode || !c.HasTalkToShow) return false;
            var cm = Campaign.Current?.ConversationManager;
            if (cm == null || !cm.IsConversationInProgress || cm.CurOptions == null) return false;
            foreach (var o in cm.CurOptions) if (o.Id != null && TalkOptions.Contains(o.Id)) return true;
            return false;
        }

        /// <summary>Fills the talk panel from the session and decides whether it or the game's text shows.</summary>
        private void UpdateTalk()
        {
            var c = ChatSession.Active;
            bool active = InOurTalk(c);
            if (!active)
            {
                if (DaiTalkActive) { DaiTalkActive = false; DaiNativeTextVisible = true; }
                if (c == null && _talkOf != null) { _talkOf = null; _talkRevision = -1; _pendingVm = null; _pendingKind = null; _talkLines.Clear(); }
                return;
            }

            var pending = c.TalkPending();
            bool rebuild = c != _talkOf || c.TalkRevision != _talkRevision || (pending?.Kind) != _pendingKind;
            bool changed = rebuild;
            if (rebuild)
            {
                _talkOf = c; _talkRevision = c.TalkRevision; _pendingKind = pending?.Kind;
                _talkLines.Clear();
                _pendingVm = null;
                int anchor = -1;
                foreach (var l in c.TalkLines) AddTalkVm(l, ref anchor);
                if (pending != null) _pendingVm = AddTalkVm(pending, ref anchor);
                string stats = c.TalkStats;
                if (!string.IsNullOrEmpty(stats)) AddTalkVm(new ChatSession.TalkLine { Kind = ChatSession.TalkKind.Note, Text = stats }, ref anchor);
                DaiTalkAnchor = anchor;
            }
            else if (pending != null && _pendingVm != null && _pendingVm.Text != pending.Text)
            {
                _pendingVm.Text = pending.Text;      // the reply grows as it is written
                changed = true;
            }

            if (!DaiTalkActive) { DaiNativeTextVisible = false; DaiTalkActive = true; changed = true; }
            if (changed) DaiTalkScrollVersion = _talkScrollVersion + 1;
        }

        private DaiTalkLineVM AddTalkVm(ChatSession.TalkLine l, ref int anchor)
        {
            bool note = l.Kind == ChatSession.TalkKind.Note;
            var vm = new DaiTalkLineVM
            {
                Speaker = l.Speaker ?? "",
                Text = l.Text ?? "",
                IsPlayer = l.Kind == ChatSession.TalkKind.Player,
                IsNpc = l.Kind == ChatSession.TalkKind.Npc,
                IsNote = note,
                HasSeparator = !note && _talkLines.Count > 0,
            };
            if (!note) anchor = _talkLines.Count;
            _talkLines.Add(vm);
            return vm;
        }

        public override void OnFinalize()
        {
            try { if (_current != null && _current.TryGetTarget(out var m) && m == this) _current = null; } catch { }
            base.OnFinalize();
        }

        private static Hero Conversed()
        {
            try
            {
                if (Campaign.Current == null) return null;
                var cm = Campaign.Current.ConversationManager;
                if (cm == null || !cm.IsConversationInProgress) return null;
                var h = Hero.OneToOneConversationHero;
                if (h == null && ChatSession.Active?.Who != null && ChatSession.Active.Who.IsHero) h = ChatSession.Active.Who.Hero;
                return h == Hero.MainHero ? null : h;
            }
            catch { return null; }
        }

        private void Recompute()
        {
            var cfg = S.Get;
            var h = Conversed();
            var mem = h == null ? null : MemoryStore.Find(h.StringId);

            // ---- bars
            bool stats = h != null && cfg.ShowNameBars;
            DaiStatsVisible = stats;
            if (stats)
            {
                int rel = (int)h.GetRelationWithPlayer();
                DaiRelationText = L.F("DAI_f3138943", $"Relación: {rel:+0;-0;0}");
                DaiRelationFill = Math.Max(0, Math.Min(100, (rel + 100) / 2));
                // All bars show from the first word, at their starting value, so the player sees where things stand
                int trustNow = mem?.Trust ?? 0, romanceNow = mem?.Romance ?? 0, tensionNow = mem == null ? 0 : Bonds.Tension(mem);
                DaiTrustVisible = cfg.EnableTrust;
                DaiTrustText = L.F("DAI_2cb6f858", $"Confianza: {trustNow}"); DaiTrustFill = Math.Max(0, Math.Min(100, (trustNow + 100) / 2));
                DaiRomanceVisible = true;
                DaiRomanceText = L.F("DAI_d5a0e001", $"Romance: {romanceNow}"); DaiRomanceFill = Math.Max(0, Math.Min(100, romanceNow));
                DaiTensionVisible = cfg.EnableTension;
                DaiTensionText = L.F("DAI_55654690", $"Tensión: {tensionNow}"); DaiTensionFill = Math.Max(0, Math.Min(100, tensionNow));
                // Mood, in the player's language when the character has given it that way
                string moodLine = mem == null ? "" : !string.IsNullOrWhiteSpace(mem.MoodShown) ? mem.MoodShown : (mem.Mood ?? "");
                DaiMoodText = moodLine; DaiMoodVisible = moodLine.Trim().Length > 0;
                // Whether they know who the player is
                string knownAs = null;
                try { knownAs = Prompt.ContextBuilder.PlayerNameFor(Speaker.FromHero(h)); } catch { }
                DaiKnownText = string.IsNullOrWhiteSpace(knownAs) ? L.T("DAI_e7b1c4e2", "No sabe quién eres") : L.F("DAI_e7b1c4e1", $"Te conoce como {knownAs}");
                // Romance only where it can exist, with the two values that matter
                bool canLove = false;
                try { canLove = Bonds.RomancePossible(Speaker.FromHero(h)); } catch { }
                DaiRomanceVisible = canLove || romanceNow > 0;
                DaiRomanceInfoVisible = canLove && h.Spouse != Hero.MainHero;
                DaiRomanceInfoText = Phase(romanceNow, cfg.RomanceForMarriage, cfg.RomanceForIntimacy);
                // Family ties with the player
                string family = "";
                try
                {
                    var pc = Hero.MainHero;
                    if (h.Spouse == pc) family = L.T("DAI_e7b1c4e4", "Tu cónyuge");
                    else if (DiplomacyAI.World.Concubines.IsWithPlayer(h)) family = h.IsFemale ? L.T("DAI_e7b1c83e", "Tu concubina") : L.T("DAI_e7b1c83f", "Tu concubino");
                    int kids = h.Children.Count(c => c != null && (c.Father == pc || c.Mother == pc));
                    if (kids > 0) family += (family.Length > 0 ? " · " : "") + L.F("DAI_e7b1c4e5", $"{kids} hijo(s) en común");
                    // expecting your child, or children of yours out of wedlock that pass for someone else's
                    string outside = DiplomacyAI.World.Baseborn.PanelLine(h);
                    // your spouse or concubine carrying your child (out of wedlock it is in the line above already)
                    if (outside.Length == 0 && h.IsPregnant && (h.Spouse == pc || DiplomacyAI.World.Concubines.IsWithPlayer(h))) outside = L.T("DAI_e7b1de4b", "Espera un hijo");
                    if (outside.Length > 0) family += (family.Length > 0 ? " · " : "") + outside;
                }
                catch { }
                DaiFamilyText = family; DaiFamilyVisible = family.Length > 0;
                string warn = mem != null && mem.LiesSuspected > 0 ? L.T("DAI_d5a0e002", "Sospecha que mientes") : "";
                string ill = DiplomacyAI.World.Diseases.MarkerFor(h);
                if (ill.Length > 0) warn = warn.Length > 0 ? warn + " · " + ill : ill;
                DaiWarnText = warn;
                DaiWarnVisible = warn.Length > 0;
                // the AI's signal: what the last reply did, or how long the character has been thinking
                string signal = "";
                var cs = ChatSession.Active;
                if (cs != null && cs.Who != null && cs.Who.IsHero && cs.Who.Hero == h)
                {
                    if (cs.IsWaiting) signal = L.F("DAI_e7b1de4c", $"Escuchando… {(int)(DateTime.UtcNow - cs.AskedAt).TotalSeconds} s");
                    else if (cs.LastSignal.Length > 0) signal = L.F("DAI_e7b1de4d", $"Señal de la IA: {cs.LastSignal}");
                }
                DaiSignalText = signal;
                DaiSignalVisible = signal.Length > 0;
            }
            else { DaiTrustVisible = false; DaiRomanceVisible = false; DaiTensionVisible = false; DaiWarnVisible = false; DaiMoodVisible = false; DaiRomanceInfoVisible = false; DaiFamilyVisible = false; DaiSignalVisible = false; }

            // ---- history
            bool can = h != null && cfg.ShowDialogHistory && mem != null && mem.Turns.Any(t => !t.IsNote);
            DaiHistoryAvailable = can;
            DaiCardVisible = stats || can;
            if (!can) { DaiHistoryVisible = false; return; }
            DaiHistoryLabel = DaiHistoryVisible ? L.T("DAI_d5a0e004", "Cerrar historial") : L.T("DAI_d5a0e003", "Historial");
            if (!DaiHistoryVisible) return;
            if (_historyOf == h.StringId && _historyCount == mem.Turns.Count) return;
            _historyOf = h.StringId; _historyCount = mem.Turns.Count;
            _history.Clear();
            string me = Hero.MainHero?.Name?.ToString() ?? "", them = h.Name?.ToString() ?? "";
            foreach (var t in mem.Turns.Where(t => !t.IsNote && !string.IsNullOrWhiteSpace(t.Text)).Reverse().Take(Math.Max(5, cfg.DialogHistoryLines)).Reverse())
            {
                bool player = t.Role == "player";
                string text = t.Text.Replace("\r", "").Trim();
                if (text.Length > 700) text = text.Substring(0, 700) + "…";
                _history.Add(new DaiHistoryLineVM { Speaker = player ? me : them, Text = text, IsPlayer = player });
            }
            DaiScrollVersion = _scrollVersion + 1;       // scroll to the bottom
        }

        /// <summary>Where the romance stands: no bond yet, flirting (until marriage), courting (until intimacy), an intimate bond.</summary>
        private static string Phase(int lvl, int marry, int intimacy)
        {
            int first = Math.Min(marry, intimacy), second = Math.Max(marry, intimacy);
            bool marryFirst = marry <= intimacy;
            if (lvl <= 0) return L.T("DAI_e7b1de44", "Aún no hay vínculo");
            if (lvl < first) return marryFirst ? L.F("DAI_e7b1de45", $"Coqueteo · boda en {marry}") : L.F("DAI_e7b1de4e", $"Coqueteo · intimidad en {intimacy}");
            if (lvl < second) return marryFirst ? L.F("DAI_e7b1de4f", $"Cortejo · intimidad en {intimacy}") : L.F("DAI_e7b1de50", $"Cortejo · boda en {marry}");
            return L.T("DAI_e7b1de51", "Vínculo íntimo");
        }

        // ---- the picture of the scene, in a frame at the top right (talks with pictures)
        private string _scenePicture = "";
        private bool _scenePictureVisible;
        [DataSourceProperty] public string DaiScenePicture { get => _scenePicture; set { if (value != _scenePicture) { _scenePicture = value; OnPropertyChangedWithValue(value, nameof(DaiScenePicture)); } } }
        [DataSourceProperty] public bool DaiScenePictureVisible { get => _scenePictureVisible; set { if (value != _scenePictureVisible) { _scenePictureVisible = value; OnPropertyChangedWithValue(value, nameof(DaiScenePictureVisible)); } } }

        /// <summary>Shows the scene picture in the conversation screen's frame (a new conversation screen starts without one).</summary>
        public static void ShowScenePicture(string path)
        {
            try
            {
                if (_current == null || !_current.TryGetTarget(out var m) || string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return;
                m.DaiScenePicture = path;
                m.DaiScenePictureVisible = true;
            }
            catch (Exception ex) { Log.Error("Conversation: scene picture", ex); }
        }

        private string _signalText = "";
        private bool _signalVisible;
        [DataSourceProperty] public string DaiSignalText { get => _signalText; set { if (value != _signalText) { _signalText = value; OnPropertyChangedWithValue(value, nameof(DaiSignalText)); } } }
        [DataSourceProperty] public bool DaiSignalVisible { get => _signalVisible; set { if (value != _signalVisible) { _signalVisible = value; OnPropertyChangedWithValue(value, nameof(DaiSignalVisible)); } } }

        [DataSourceMethod]
        public void ExecuteAilToggleHistory()
        {
            try
            {
                DaiHistoryVisible = !DaiHistoryVisible;
                _historyCount = -1;
                Recompute();
            }
            catch (Exception ex) { Log.Error("Conversation: history", ex); }
        }

        [DataSourceProperty] public bool DaiCardVisible { get => _cardVisible; set { if (value != _cardVisible) { _cardVisible = value; OnPropertyChangedWithValue(value, nameof(DaiCardVisible)); } } }
        [DataSourceProperty] public bool DaiStatsVisible { get => _statsVisible; set { if (value != _statsVisible) { _statsVisible = value; OnPropertyChangedWithValue(value, nameof(DaiStatsVisible)); } } }
        [DataSourceProperty] public bool DaiTrustVisible { get => _trustVisible; set { if (value != _trustVisible) { _trustVisible = value; OnPropertyChangedWithValue(value, nameof(DaiTrustVisible)); } } }
        [DataSourceProperty] public bool DaiRomanceVisible { get => _romanceVisible; set { if (value != _romanceVisible) { _romanceVisible = value; OnPropertyChangedWithValue(value, nameof(DaiRomanceVisible)); } } }
        [DataSourceProperty] public bool DaiTensionVisible { get => _tensionVisible; set { if (value != _tensionVisible) { _tensionVisible = value; OnPropertyChangedWithValue(value, nameof(DaiTensionVisible)); } } }
        [DataSourceProperty] public string DaiTensionText { get => _tensionText; set { if (value != _tensionText) { _tensionText = value; OnPropertyChangedWithValue(value, nameof(DaiTensionText)); } } }
        [DataSourceProperty] public int DaiTensionFill { get => _tensionFill; set { if (value != _tensionFill) { _tensionFill = value; OnPropertyChangedWithValue(value, nameof(DaiTensionFill)); } } }
        [DataSourceProperty] public bool DaiMoodVisible { get => _moodVisible; set { if (value != _moodVisible) { _moodVisible = value; OnPropertyChangedWithValue(value, nameof(DaiMoodVisible)); } } }
        [DataSourceProperty] public bool DaiRomanceInfoVisible { get => _romanceInfoVisible; set { if (value != _romanceInfoVisible) { _romanceInfoVisible = value; OnPropertyChangedWithValue(value, nameof(DaiRomanceInfoVisible)); } } }
        [DataSourceProperty] public bool DaiFamilyVisible { get => _familyVisible; set { if (value != _familyVisible) { _familyVisible = value; OnPropertyChangedWithValue(value, nameof(DaiFamilyVisible)); } } }
        [DataSourceProperty] public string DaiMoodText { get => _moodText; set { if (value != _moodText) { _moodText = value; OnPropertyChangedWithValue(value, nameof(DaiMoodText)); } } }
        [DataSourceProperty] public string DaiKnownText { get => _knownText; set { if (value != _knownText) { _knownText = value; OnPropertyChangedWithValue(value, nameof(DaiKnownText)); } } }
        [DataSourceProperty] public string DaiRomanceInfoText { get => _romanceInfoText; set { if (value != _romanceInfoText) { _romanceInfoText = value; OnPropertyChangedWithValue(value, nameof(DaiRomanceInfoText)); } } }
        [DataSourceProperty] public string DaiFamilyText { get => _familyText; set { if (value != _familyText) { _familyText = value; OnPropertyChangedWithValue(value, nameof(DaiFamilyText)); } } }
        [DataSourceProperty] public bool DaiWarnVisible { get => _warnVisible; set { if (value != _warnVisible) { _warnVisible = value; OnPropertyChangedWithValue(value, nameof(DaiWarnVisible)); } } }
        [DataSourceProperty] public bool DaiHistoryAvailable { get => _historyAvailable; set { if (value != _historyAvailable) { _historyAvailable = value; OnPropertyChangedWithValue(value, nameof(DaiHistoryAvailable)); } } }
        [DataSourceProperty] public bool DaiHistoryVisible { get => _historyVisible; set { if (value != _historyVisible) { _historyVisible = value; OnPropertyChangedWithValue(value, nameof(DaiHistoryVisible)); } } }
        [DataSourceProperty] public string DaiRelationText { get => _relationText; set { if (value != _relationText) { _relationText = value; OnPropertyChangedWithValue(value, nameof(DaiRelationText)); } } }
        [DataSourceProperty] public string DaiTrustText { get => _trustText; set { if (value != _trustText) { _trustText = value; OnPropertyChangedWithValue(value, nameof(DaiTrustText)); } } }
        [DataSourceProperty] public string DaiRomanceText { get => _romanceText; set { if (value != _romanceText) { _romanceText = value; OnPropertyChangedWithValue(value, nameof(DaiRomanceText)); } } }
        [DataSourceProperty] public string DaiWarnText { get => _warnText; set { if (value != _warnText) { _warnText = value; OnPropertyChangedWithValue(value, nameof(DaiWarnText)); } } }
        [DataSourceProperty] public string DaiHistoryLabel { get => _historyLabel; set { if (value != _historyLabel) { _historyLabel = value; OnPropertyChangedWithValue(value, nameof(DaiHistoryLabel)); } } }
        [DataSourceProperty] public int DaiRelationFill { get => _relationFill; set { if (value != _relationFill) { _relationFill = value; OnPropertyChangedWithValue(value, nameof(DaiRelationFill)); } } }
        [DataSourceProperty] public int DaiTrustFill { get => _trustFill; set { if (value != _trustFill) { _trustFill = value; OnPropertyChangedWithValue(value, nameof(DaiTrustFill)); } } }
        [DataSourceProperty] public int DaiRomanceFill { get => _romanceFill; set { if (value != _romanceFill) { _romanceFill = value; OnPropertyChangedWithValue(value, nameof(DaiRomanceFill)); } } }
        [DataSourceProperty] public int DaiScrollVersion { get => _scrollVersion; set { if (value != _scrollVersion) { _scrollVersion = value; OnPropertyChangedWithValue(value, nameof(DaiScrollVersion)); } } }
        [DataSourceProperty] public MBBindingList<DaiHistoryLineVM> DaiHistory { get => _history; set { if (value != _history) { _history = value; OnPropertyChangedWithValue(value, nameof(DaiHistory)); } } }

        // ---- talk panel in the dialogue box
        [DataSourceProperty] public bool DaiTalkActive { get => _talkActive; set { if (value != _talkActive) { _talkActive = value; OnPropertyChangedWithValue(value, nameof(DaiTalkActive)); } } }
        [DataSourceProperty] public bool DaiNativeTextVisible { get => _nativeTextVisible; set { if (value != _nativeTextVisible) { _nativeTextVisible = value; OnPropertyChangedWithValue(value, nameof(DaiNativeTextVisible)); } } }
        [DataSourceProperty] public int DaiTalkScrollVersion { get => _talkScrollVersion; set { if (value != _talkScrollVersion) { _talkScrollVersion = value; OnPropertyChangedWithValue(value, nameof(DaiTalkScrollVersion)); } } }
        [DataSourceProperty] public int DaiTalkAnchor { get => _talkAnchor; set { if (value != _talkAnchor) { _talkAnchor = value; OnPropertyChangedWithValue(value, nameof(DaiTalkAnchor)); } } }
        [DataSourceProperty] public MBBindingList<DaiTalkLineVM> DaiTalk { get => _talkLines; set { if (value != _talkLines) { _talkLines = value; OnPropertyChangedWithValue(value, nameof(DaiTalk)); } } }
    }

    /// <summary>
    /// Our own panel to the right of the scene, just above the dialogue options: mood, whether they know who you are,
    /// the bars stacked one under another, family ties, the lie warning and the history button. It copies the dialogue
    /// box height, like the game's name strip, so it moves with the box.
    /// </summary>
    [PrefabExtension("SPConversation", "descendant::ListPanel[@Id='VerticalContainer']")]
    internal sealed class ConversationStatsPrefab : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        // Widths are all Fixed. A StretchToParent child is measured with the whole available size, so a CoverChildren
        // box that holds one grows to that size (that made the first card and its button 680 px wide).
        // The panel's height follows its content. To keep its BOTTOM edge just above the dialogue options it sits at
        // the bottom of a 460 px slot, and the slot hangs from the top of the synced box: PaddingAmount 468 = 8 + 460.
        // MarginLeft 1480 on a centred 320 px box puts it 740 px right of the screen centre.
        [PrefabExtensionText]
        public string Xml =>
            "<DimensionSyncWidget Id=\"DaiStatsSync\" DoNotAcceptEvents=\"true\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"320\" VerticalAlignment=\"Bottom\" HorizontalAlignment=\"Center\" MarginLeft=\"1480\" WidgetToCopyHeightFrom=\"..\\VerticalContainer\\BottomPanelsContainer\\DialogueContainer\" DimensionToSync=\"Vertical\" PaddingAmount=\"468\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"320\" SuggestedHeight=\"460\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\">" +
            "<Children>" +
            "<Widget Id=\"DaiStatsCard\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"320\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Bottom\" IsVisible=\"@DaiCardVisible\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"316\" HorizontalAlignment=\"Center\" MarginTop=\"2\" MarginBottom=\"2\" Sprite=\"BlankWhiteSquare_9\" Color=\"#0D0A07FF\">" +
            "<Children>" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" HorizontalAlignment=\"Center\" MarginTop=\"12\" MarginBottom=\"12\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">" +
            "<Children>" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" StackLayout.LayoutMethod=\"VerticalTopToBottom\" IsVisible=\"@DaiStatsVisible\" DoNotAcceptEvents=\"true\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"17\" Brush.FontColor=\"#C9A6E8FF\" Brush.TextHorizontalAlignment=\"Center\" Text=\"@DaiMoodText\" IsVisible=\"@DaiMoodVisible\" />" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" MarginTop=\"2\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"16\" Brush.FontColor=\"#9FB4D9FF\" Brush.TextHorizontalAlignment=\"Center\" Text=\"@DaiKnownText\" />" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"1\" MarginTop=\"6\" MarginBottom=\"6\" Sprite=\"BlankWhiteSquare_9\" Color=\"#5A4A30FF\" />" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"44\" StackLayout.LayoutMethod=\"VerticalTopToBottom\" DoNotAcceptEvents=\"true\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"24\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#F0E6CCFF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@DaiRelationText\" />" +
            "<FillBarWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" MarginTop=\"3\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2A241AFF\" FillWidget=\"FillWidget\" InitialAmount=\"@DaiRelationFill\" MaxAmount=\"100\" IsEnabled=\"false\">" +
            "<Children>" +
            "<Widget Id=\"FillWidget\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" ClipContents=\"true\">" +
            "<Children><Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"#D9BF86FF\" /></Children>" +
            "</Widget>" +
            "</Children>" +
            "</FillBarWidget>" +
            "</Children>" +
            "</ListPanel>" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"44\" StackLayout.LayoutMethod=\"VerticalTopToBottom\" DoNotAcceptEvents=\"true\" IsVisible=\"@DaiTrustVisible\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"24\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#F0E6CCFF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@DaiTrustText\" />" +
            "<FillBarWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" MarginTop=\"3\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2A241AFF\" FillWidget=\"FillWidget\" InitialAmount=\"@DaiTrustFill\" MaxAmount=\"100\" IsEnabled=\"false\">" +
            "<Children>" +
            "<Widget Id=\"FillWidget\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" ClipContents=\"true\">" +
            "<Children><Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"#7FB0D9FF\" /></Children>" +
            "</Widget>" +
            "</Children>" +
            "</FillBarWidget>" +
            "</Children>" +
            "</ListPanel>" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"44\" StackLayout.LayoutMethod=\"VerticalTopToBottom\" DoNotAcceptEvents=\"true\" IsVisible=\"@DaiRomanceVisible\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"24\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#F0E6CCFF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@DaiRomanceText\" />" +
            "<FillBarWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" MarginTop=\"3\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2A241AFF\" FillWidget=\"FillWidget\" InitialAmount=\"@DaiRomanceFill\" MaxAmount=\"100\" IsEnabled=\"false\">" +
            "<Children>" +
            "<Widget Id=\"FillWidget\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" ClipContents=\"true\">" +
            "<Children><Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"#D97F9FFF\" /></Children>" +
            "</Widget>" +
            "</Children>" +
            "</FillBarWidget>" +
            "</Children>" +
            "</ListPanel>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"14\" Brush.FontColor=\"#A8909AFF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@DaiRomanceInfoText\" IsVisible=\"@DaiRomanceInfoVisible\" />" +
            "<ListPanel WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"44\" StackLayout.LayoutMethod=\"VerticalTopToBottom\" DoNotAcceptEvents=\"true\" IsVisible=\"@DaiTensionVisible\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"24\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#F0E6CCFF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@DaiTensionText\" />" +
            "<FillBarWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" MarginTop=\"3\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2A241AFF\" FillWidget=\"FillWidget\" InitialAmount=\"@DaiTensionFill\" MaxAmount=\"100\" IsEnabled=\"false\">" +
            "<Children>" +
            "<Widget Id=\"FillWidget\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" ClipContents=\"true\">" +
            "<Children><Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"8\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"#D9703FFF\" /></Children>" +
            "</Widget>" +
            "</Children>" +
            "</FillBarWidget>" +
            "</Children>" +
            "</ListPanel>" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" MarginTop=\"4\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"17\" Brush.FontColor=\"#E8D9A6FF\" Brush.TextHorizontalAlignment=\"Center\" Text=\"@DaiFamilyText\" IsVisible=\"@DaiFamilyVisible\" />" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" MarginTop=\"2\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"17\" Brush.FontColor=\"#F0A040FF\" Brush.TextHorizontalAlignment=\"Center\" Text=\"@DaiWarnText\" IsVisible=\"@DaiWarnVisible\" />" +
            "<TextWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\" SuggestedWidth=\"280\" MarginTop=\"4\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"14\" Brush.FontColor=\"#8FA39AFF\" Brush.TextHorizontalAlignment=\"Center\" Text=\"@DaiSignalText\" IsVisible=\"@DaiSignalVisible\" />" +
            "</Children>" +
            "</ListPanel>" +
            "<ButtonWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"280\" SuggestedHeight=\"36\" MarginTop=\"8\" Command.Click=\"ExecuteAilToggleHistory\" IsVisible=\"@DaiHistoryAvailable\" UpdateChildrenStates=\"true\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"#4A3920FF\" DoNotAcceptEvents=\"true\" />" +
            "<TextWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#F0E6CCFF\" Text=\"@DaiHistoryLabel\" DoNotAcceptEvents=\"true\" />" +
            "</Children>" +
            "</ButtonWidget>" +
            "</Children>" +
            "</ListPanel>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</DimensionSyncWidget>";
    }

    /// <summary>The scene picture of a talk with pictures: a gold-edged frame at the top right of the conversation screen.</summary>
    [PrefabExtension("SPConversation", "descendant::ConversationScreenButtonWidget/Children")]
    internal sealed class ConversationScenePicturePrefab : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Child;

        [PrefabExtensionText]
        public string Xml =>
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"574\" SuggestedHeight=\"344\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"40\" MarginTop=\"90\" IsVisible=\"@DaiScenePictureVisible\" DoNotAcceptEvents=\"true\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" DoNotAcceptEvents=\"true\" />" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"566\" SuggestedHeight=\"336\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" Color=\"#000000EE\" DoNotAcceptEvents=\"true\" />" +
            "<DiplomacyAIImageWidget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"550\" SuggestedHeight=\"320\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" ImagePath=\"@DaiScenePicture\" DoNotAcceptEvents=\"true\" />" +
            "</Children>" +
            "</Widget>";
    }

    /// <summary>Scrollable chat history panel above the name strip. Moves with the dialogue box.</summary>
    [PrefabExtension("SPConversation", "descendant::ListPanel[@Id='VerticalContainer']")]
    internal sealed class ConversationHistoryPrefab : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        // PaddingAmount 493 = 55 (the game's name strip margin) + 8 gap + 430 panel height
        [PrefabExtensionText]
        public string Xml =>
            "<DimensionSyncWidget Id=\"DaiHistorySync\" DoNotAcceptEvents=\"true\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"680\" VerticalAlignment=\"Bottom\" HorizontalAlignment=\"Center\" MarginRight=\"700\" WidgetToCopyHeightFrom=\"..\\VerticalContainer\\BottomPanelsContainer\\DialogueContainer\" DimensionToSync=\"Vertical\" PaddingAmount=\"493\">" +
            "<Children>" +
            "<Widget Id=\"DaiHistoryPanel\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"640\" SuggestedHeight=\"430\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"40\" IsVisible=\"@DaiHistoryVisible\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"#0D0A07FF\" AlphaFactor=\"0.92\" />" +
            "<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"2\" VerticalAlignment=\"Top\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" DoNotAcceptEvents=\"true\" />" +
            "<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"2\" VerticalAlignment=\"Bottom\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" DoNotAcceptEvents=\"true\" />" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"2\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" DoNotAcceptEvents=\"true\" />" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"2\" HorizontalAlignment=\"Right\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" DoNotAcceptEvents=\"true\" />" +
            "<ScrollablePanel Id=\"DaiHistoryScroll\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"4\" MarginRight=\"24\" MarginTop=\"8\" MarginBottom=\"8\" AutoHideScrollBars=\"true\" ClipRect=\"DaiHistoryClip\" InnerPanel=\"DaiHistoryClip\\DaiHistoryLines\" VerticalScrollbar=\"..\\DaiHistoryScrollbarHolder\\DaiHistoryScrollbar\">" +
            "<Children>" +
            "<Widget Id=\"DaiHistoryClip\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" ClipContents=\"true\">" +
            "<Children>" +
            "<ListPanel Id=\"DaiHistoryLines\" DataSource=\"{DaiHistory}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">" +
            "<ItemTemplate>" +
            "<ListPanel WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" MarginLeft=\"16\" MarginRight=\"12\" MarginTop=\"8\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">" +
            "<Children>" +
            "<TextWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#D9BF86FF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@Speaker\" IsVisible=\"@IsNpc\" />" +
            "<TextWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"18\" Brush.FontColor=\"#8FB8D9FF\" Brush.TextHorizontalAlignment=\"Left\" Text=\"@Speaker\" IsVisible=\"@IsPlayer\" />" +
            "<TextWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" Brush=\"Popup.Title.Text\" Brush.FontSize=\"20\" Brush.FontColor=\"#F0E8D8FF\" Brush.TextHorizontalAlignment=\"Left\" Brush.TextVerticalAlignment=\"Top\" Text=\"@Text\" />" +
            "</Children>" +
            "</ListPanel>" +
            "</ItemTemplate>" +
            "</ListPanel>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</ScrollablePanel>" +
            "<Widget Id=\"DaiHistoryScrollbarHolder\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"20\" HorizontalAlignment=\"Right\" MarginRight=\"3\">" +
            "<Children>" +
            "<DiplomacyAIScrollbarWidget Id=\"DaiHistoryScrollbar\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" AlignmentAxis=\"Vertical\" Handle=\"DaiHistoryHandle\" MaxValue=\"100\" MinValue=\"0\" MarginTop=\"8\" MarginBottom=\"8\" ScrollVersion=\"@DaiScrollVersion\">" +
            "<Children>" +
            "<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"3\" HorizontalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" Color=\"#A37434FF\" AlphaFactor=\"0.6\" />" +
            "<Widget Id=\"DaiHistoryHandle\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"10\" SuggestedHeight=\"40\" MinHeight=\"20\" HorizontalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" Color=\"#C9B48AFF\" />" +
            "</Children>" +
            "</DiplomacyAIScrollbarWidget>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</Widget>" +
            "</Children>" +
            "</DimensionSyncWidget>";
    }
}
