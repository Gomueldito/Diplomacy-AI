using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DiplomacyAI.Core;
using DiplomacyAI.Llm;
using DiplomacyAI.Prompt;
using DiplomacyAI.Settings;
using DiplomacyAI.UI;
using Newtonsoft.Json.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace DiplomacyAI.Battle
{
    /// <summary>
    /// Field battle tactics AI. Every so often, the leader of each side you don't command gets a snapshot of the
    /// battle (formations, casualties, distances) and gives real orders to their formations. While it decides, or if the AI fails,
    /// the game's own tactics keep running. Alt+B lets the player type orders to their troops in their own words.
    /// </summary>
    internal static class BattleAI
    {
        private static readonly Tpl TCommander = new Tpl("battle/commander_orders.txt",
@"You are {commander}, commanding one side of a field battle in Calradia, the medieval world of Mount & Blade II: Bannerlord. You fight against {enemy}.
Your temper as a commander: {temper}
Time since the lines were drawn: {time}. Your side: {own_total} fighting men left of {own_start}. The enemy: {enemy_total} left of {enemy_start}.

YOUR FORMATIONS (name — what it is — men — where it stands — what it is doing):
{own}

ENEMY FORMATIONS (name — what it is — men — where it stands):
{foe}

Ground: each formation shows how high it stands against your centre. Height matters: archers shoot further and charges hit harder downhill, and men climbing a slope arrive tired and in disorder.

Your recent orders (oldest first): {history}

Give orders for this moment, as this commander would, and think like a soldier: infantry holds the line and fixes the enemy; archers need a clear shot and someone between them and enemy horse; cavalry is for flanks, for enemy archers and for breaking men who are already engaged, not for charging fresh spearmen head-on; do not send formations in one by one; if you are much the stronger, close and finish it; if much the weaker, hold good ground and make them come to you. Do not change a sound order every moment: repeat it or leave that formation out. You may leave a formation to its captain's judgment by not listing it.
For each formation you order:
- ""move"": charge | advance | hold | fall_back | flank_left | flank_right | attack:<enemy formation name> | move:<forward|back|left|right> <meters> | retreat   (flank = swing wide around that side of the enemy's main body; move = walk that many meters from where they stand, forward being toward the enemy's main body, to take a hill, close a gap or get out of arrow range; retreat = leave the field, only when all is lost: outnumbered about three to one)
- ""shape"" (optional): line | shield_wall | loose | square | circle | scatter | wedge | column
- ""fire"" (optional): at_will | hold
- ""width"" (optional): wide | wider | deep   (how broad the formation stands: wide to outflank or thin out under arrows, deep to punch through or hold a gap)
- ""face"" (optional): enemy | hold_direction   (enemy = keep turning toward the nearest enemy; hold_direction = keep facing the way they face now)
- ""mount"" (optional): mount | dismount | free   (only for formations with horses: dismount to hold ground, a slope or a wall on foot)
""shout"": what you bellow to your men right now (under 90 characters, in {language}), in your own voice. ""plan"": your intent in ONE short English sentence.
Answer ONLY with JSON: { ""orders"": [ { ""formation"": ""<your formation name>"", ""move"": ""..."", ""shape"": """", ""fire"": """", ""width"": """", ""face"": """", ""mount"": """" } ], ""shout"": ""..."", ""plan"": ""..."" }");

        private static readonly Tpl TPlayerOrder = new Tpl("battle/player_orders.txt",
@"A commander in a field battle in Calradia (Mount & Blade II: Bannerlord) has just shouted an order to their troops in their own words. Turn it into orders for their formations. Do exactly what was asked, no more: formations not mentioned and not covered by words like ""everyone"" or ""all"" get no order.

THEIR FORMATIONS (name — what it is — men — where it stands — what it is doing):
{own}

ENEMY FORMATIONS (name — what it is — men — where it stands):
{foe}

The order as shouted: «{said}»

For each formation concerned:
- ""move"": charge | advance | hold | fall_back | flank_left | flank_right | attack:<enemy formation name> | move:<forward|back|left|right> <meters> | retreat
- ""shape"" (optional): line | shield_wall | loose | square | circle | scatter | wedge | column
- ""fire"" (optional): at_will | hold
- ""width"" (optional): wide | wider | deep   (how broad the formation stands: wide to outflank or thin out under arrows, deep to punch through or hold a gap)
- ""face"" (optional): enemy | hold_direction   (enemy = keep turning toward the nearest enemy; hold_direction = keep facing the way they face now)
- ""mount"" (optional): mount | dismount | free   (only for formations with horses: dismount to hold ground, a slope or a wall on foot)
Answer ONLY with JSON: { ""orders"": [ { ""formation"": ""<formation name>"", ""move"": ""..."", ""shape"": """", ""fire"": """", ""width"": """", ""face"": """", ""mount"": """" } ], ""understood"": ""what you understood, one short sentence in {language}"" }");

        public static void Touch() { var _ = TCommander.Key + TPlayerOrder.Key; }

        private class Side
        {
            public Team Team;
            public float NextAt, LastOkAt = -1f;
            public int Gen, StartMen, MenAtLastDecision;
            public bool Waiting;
            public readonly List<string> History = new List<string>();
            public readonly HashSet<Formation> Held = new HashSet<Formation>();      // formations we took control of from the game AI
            public readonly Dictionary<Formation, string> Doing = new Dictionary<Formation, string>();
        }

        private static Mission _mission;
        private static readonly List<Side> Sides = new List<Side>();
        private static int _requests;
        private static bool _playerWaiting;
        /// <summary>Orders arriving later than this (battle seconds) are dropped, the situation has changed.</summary>
        private const float MaxLateSeconds = 20f;
        /// <summary>An AI leader only leaves the field when badly outnumbered (their men &lt; 35% of the enemy's).</summary>
        private const float RetreatRatio = 0.35f;

        private static void Say(string msg, Color c) => InformationManager.DisplayMessage(new InformationMessage(msg, c));

        private static bool BattleOn(Mission m)
        {
            try
            {
                return m != null && Campaign.Current != null && MapEvent.PlayerMapEvent != null && m.IsFieldBattle && m.Mode == MissionMode.Battle
                       && Agent.Main != null && m.PlayerTeam != null;
            }
            catch { return false; }
        }

        private static int Men(Team t) => t.FormationsIncludingEmpty.Sum(f => f.CountOfUnits);

        private static IEnumerable<Team> EnemiesOf(Team t) =>
            _mission.Teams.Where(o => o != t && o.Side != BattleSideEnum.None && o.Side != t.Side && o.ActiveAgents.Count > 0);

        private static string Kind(Formation f)
        {
            try
            {
                var q = f.QuerySystem;
                if (q.IsRangedCavalryFormation) return "horse archers";
                if (q.IsCavalryFormation) return "cavalry";
                if (q.IsRangedFormation) return "archers/crossbowmen on foot";
                return "infantry";
            }
            catch { return "troops"; }
        }

        private static string Name(Formation f) => f.FormationIndex.ToString();

        /// <summary>Position relative to a point and facing direction, e.g. "120 m ahead, to the left".</summary>
        private static string Where(Vec2 from, Vec2 front, Vec2 what)
        {
            var d = what - from;
            float dist = d.Length;
            if (dist < 12f) return "right here";
            var left = new Vec2(-front.y, front.x);
            float ahead = Vec2.DotProduct(d, front), side = Vec2.DotProduct(d, left);
            string a = Math.Abs(ahead) < dist * 0.35f ? "" : ahead > 0 ? "ahead" : "behind";
            string s = Math.Abs(side) < dist * 0.35f ? "" : side > 0 ? "to the left" : "to the right";
            return $"{(int)(dist / 10f) * 10} m {a}{(a != "" && s != "" ? ", " : "")}{s}".TrimEnd();
        }

        private static void Snapshot(Team team, Side side, out string own, out string foe, out Vec2 centre, out Vec2 front, out Formation mainEnemy)
        {
            var mine = team.FormationsIncludingEmpty.Where(f => f.CountOfUnits > 0).ToList();
            var theirs = EnemiesOf(team).SelectMany(t => t.FormationsIncludingEmpty).Where(f => f.CountOfUnits > 0).ToList();
            centre = Vec2.Zero; int n = 0;
            foreach (var f in mine) { centre += f.CurrentPosition * f.CountOfUnits; n += f.CountOfUnits; }
            if (n > 0) centre = centre * (1f / n);
            mainEnemy = theirs.OrderByDescending(f => f.CountOfUnits).FirstOrDefault();
            front = mainEnemy != null ? (mainEnemy.CurrentPosition - centre) : new Vec2(0f, 1f);
            if (front.Length < 0.1f) front = new Vec2(0f, 1f);
            front = front.Normalized();

            // Ground height of each formation against the height of our own centre
            float baseZ = 0f; int zn = 0;
            foreach (var f in mine) { try { baseZ += f.CachedMedianPosition.GetGroundZ() * f.CountOfUnits; zn += f.CountOfUnits; } catch { } }
            if (zn > 0) baseZ /= zn;
            string Ground(Formation f)
            {
                try
                {
                    if (zn == 0) return "";
                    int dz = (int)Math.Round(f.CachedMedianPosition.GetGroundZ() - baseZ);
                    return dz >= 2 ? $"; {dz} m higher ground" : dz <= -2 ? $"; {-dz} m lower ground" : "; level ground";
                }
                catch { return ""; }
            }

            var sb = new StringBuilder();
            foreach (var f in mine)
            {
                var pos = f.CurrentPosition;
                float nearest = theirs.Count == 0 ? 999f : theirs.Min(e => e.CurrentPosition.Distance(pos));
                string doing = side != null && side.Held.Contains(f) && side.Doing.TryGetValue(f, out var d) ? "your last order: " + d : "acting on its captain's own judgment";
                if (f.PlayerOwner != null && f.PlayerOwner == Agent.Main && side != null) doing = "under another commander's direct orders (you cannot order it)";
                sb.AppendLine($"- {Name(f)} — {Kind(f)} — {f.CountOfUnits} men — {Where(centre, front, pos)} of your centre; nearest enemy {(int)nearest} m{(nearest < 18f ? " (IN MELEE)" : "")}{Ground(f)} — {doing}");
            }
            own = sb.Length == 0 ? "(none left)" : sb.ToString().TrimEnd();
            sb.Clear();
            foreach (var f in theirs)
                sb.AppendLine($"- {Name(f)}{(theirs.Count(x => Name(x) == Name(f)) > 1 ? "/" + f.Team.TeamIndex : "")} — {Kind(f)} — {f.CountOfUnits} men — {Where(centre, front, f.CurrentPosition)} of your centre{Ground(f)}");
            foe = sb.Length == 0 ? "(none in sight)" : sb.ToString().TrimEnd();
        }

        private static string Temper(Agent general)
        {
            var h = (general?.Character as CharacterObject)?.HeroObject;
            if (h == null) return "a seasoned captain, careful with his men.";
            int valor = h.GetTraitLevel(DefaultTraits.Valor), calc = h.GetTraitLevel(DefaultTraits.Calculating), mercy = h.GetTraitLevel(DefaultTraits.Mercy);
            int tactics = h.GetSkillValue(DefaultSkills.Tactics);
            return $"{(valor > 0 ? "bold, likes to strike first" : valor < 0 ? "cautious, hates to gamble" : "neither rash nor timid")}; "
                 + $"{(calc > 0 ? "cold and methodical" : calc < 0 ? "impulsive" : "practical")}; {(mercy < 0 ? "spends men freely" : "cares what his men pay")}; "
                 + $"{(tactics >= 150 ? "a master tactician" : tactics >= 80 ? "a competent tactician" : "no great tactician: plain, direct orders")}.";
        }

        // ============================================================ apply orders

        private static int Apply(Team team, Side side, JArray orders, Vec2 centre, Vec2 front, Formation mainEnemy, bool playerOrder, StringBuilder shown)
        {
            int done = 0;
            if (orders == null) return 0;
            var mine = team.FormationsIncludingEmpty.Where(f => f.CountOfUnits > 0).ToList();
            var theirs = EnemiesOf(team).SelectMany(t => t.FormationsIncludingEmpty).Where(f => f.CountOfUnits > 0).ToList();
            // Leave the field only if all is lost, otherwise fall back instead (player orders via Alt+B are left alone)
            bool mayRetreat = playerOrder || Men(team) < RetreatRatio * EnemiesOf(team).Sum(Men);
            foreach (var o in orders.OfType<JObject>())
            {
                string fname = ((string)o["formation"] ?? "").Trim();
                var f = mine.FirstOrDefault(x => string.Equals(Name(x), fname, StringComparison.OrdinalIgnoreCase));
                if (f == null) continue;
                bool players = f.PlayerOwner != null && f.PlayerOwner == Agent.Main;
                if (players != playerOrder && !(playerOrder && team.IsPlayerGeneral)) continue;      // each side only commands its own formations
                string move = ((string)o["move"] ?? "").Trim().ToLowerInvariant(), shape = ((string)o["shape"] ?? "").Trim().ToLowerInvariant(), fire = ((string)o["fire"] ?? "").Trim().ToLowerInvariant();
                string width = ((string)o["width"] ?? "").Trim().ToLowerInvariant(), face = ((string)o["face"] ?? "").Trim().ToLowerInvariant(), mount = ((string)o["mount"] ?? "").Trim().ToLowerInvariant();
                if (move == "retreat" && !mayRetreat) { Log.Info($"[battle] retreat of {Name(f)} rejected: not clearly outnumbered"); move = "fall_back"; }
                MovementOrder? mo = null;
                string label = move;
                if (move == "charge") mo = MovementOrder.MovementOrderCharge;
                else if (move == "advance") mo = MovementOrder.MovementOrderAdvance;
                else if (move == "fall_back") mo = MovementOrder.MovementOrderFallBack;
                else if (move == "retreat") mo = MovementOrder.MovementOrderRetreat;
                else if (move == "hold") { var wp = f.CreateNewOrderWorldPosition(WorldPosition.WorldPositionEnforcedCache.None); mo = MovementOrder.MovementOrderMove(wp); }
                else if ((move == "flank_left" || move == "flank_right") && mainEnemy != null)
                {
                    var left = new Vec2(-front.y, front.x);
                    var target = mainEnemy.CurrentPosition + left * (move == "flank_left" ? 55f : -55f);
                    var wp = mainEnemy.CreateNewOrderWorldPosition(WorldPosition.WorldPositionEnforcedCache.None);
                    wp.SetVec2(target);
                    mo = MovementOrder.MovementOrderMove(wp);
                }
                else if (move.StartsWith("attack:"))
                {
                    string en = move.Substring(7).Trim();
                    int slash = en.IndexOf('/');
                    if (slash > 0) en = en.Substring(0, slash);
                    var pos = f.CurrentPosition;
                    var target = theirs.Where(x => string.Equals(Name(x), en, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.CurrentPosition.Distance(pos)).FirstOrDefault();
                    if (target != null) mo = MovementOrder.MovementOrderChargeToTarget(target);      // unknown targets are ignored
                }
                else if (move.StartsWith("move:"))
                {
                    // "move:forward 40": that many meters from where they stand; forward is toward the enemy's main body
                    var bits = move.Substring(5).Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    float meters = 30f;
                    if (bits.Length > 1) float.TryParse(new string(bits[1].Where(c => char.IsDigit(c) || c == '.').ToArray()), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out meters);
                    meters = Math.Max(5f, Math.Min(200f, meters));
                    var left = new Vec2(-front.y, front.x);
                    Vec2? dir = bits.Length == 0 ? (Vec2?)null : bits[0] == "forward" ? front : bits[0] == "back" ? front * -1f : bits[0] == "left" ? left : bits[0] == "right" ? left * -1f : (Vec2?)null;
                    if (dir != null)
                    {
                        var wp = f.CreateNewOrderWorldPosition(WorldPosition.WorldPositionEnforcedCache.None);
                        wp.SetVec2(f.CurrentPosition + dir.Value * meters);
                        mo = MovementOrder.MovementOrderMove(wp);
                        label = $"move {bits[0]} {(int)meters} m";
                    }
                }
                if (mo == null && shape.Length == 0 && fire.Length == 0 && width.Length == 0 && face.Length == 0 && mount.Length == 0) continue;

                if (!playerOrder && f.IsAIControlled) { f.SetControlledByAI(false); side.Held.Add(f); }
                if (mo != null) f.SetMovementOrder(mo.Value);
                switch (shape)
                {
                    case "line": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderLine); break;
                    case "shield_wall": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderShieldWall); break;
                    case "loose": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderLoose); break;
                    case "square": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderSquare); break;
                    case "circle": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderCircle); break;
                    case "scatter": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderScatter); break;
                    case "wedge": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderSkein); break;
                    case "column": f.SetArrangementOrder(ArrangementOrder.ArrangementOrderColumn); break;
                    default: shape = ""; break;
                }
                if (fire == "at_will") f.SetFiringOrder(FiringOrder.FiringOrderFireAtWill);
                else if (fire == "hold") f.SetFiringOrder(FiringOrder.FiringOrderHoldYourFire);
                else fire = "";
                if (width == "wide") f.SetFormOrder(FormOrder.FormOrderWide);
                else if (width == "wider") f.SetFormOrder(FormOrder.FormOrderWider);
                else if (width == "deep") f.SetFormOrder(FormOrder.FormOrderDeep);
                else width = "";
                if (face == "enemy") f.SetFacingOrder(FacingOrder.FacingOrderLookAtEnemy);
                else if (face == "hold_direction") f.SetFacingOrder(FacingOrder.FacingOrderLookAtDirection(f.Direction));
                else face = "";
                // riding orders mean nothing to men without horses
                bool horses = false;
                try { horses = f.HasAnyMountedUnit || f.RidingOrder == RidingOrder.RidingOrderDismount; } catch { }
                if (!horses) mount = "";
                else if (mount == "mount") f.SetRidingOrder(RidingOrder.RidingOrderMount);
                else if (mount == "dismount") f.SetRidingOrder(RidingOrder.RidingOrderDismount);
                else if (mount == "free") f.SetRidingOrder(RidingOrder.RidingOrderFree);
                else mount = "";
                label = (mo != null ? label : "") + (shape != "" ? " " + shape : "") + (fire != "" ? " fire:" + fire : "")
                        + (width != "" ? " " + width : "") + (face != "" ? " face:" + face : "") + (mount != "" ? " " + mount : "");
                if (side != null) side.Doing[f] = label.Trim();
                shown?.Append($"{Name(f)}: {label.Trim()}; ");
                done++;
            }
            return done;
        }

        // ============================================================ what was shouted, into memory

        private static string _battleName;

        /// <summary>"Field battle: X against Y", once per battle, for the memory notes.</summary>
        private static string BattleName()
        {
            if (_battleName != null) return _battleName;
            string a = null, d = null;
            try
            {
                var e = MapEvent.PlayerMapEvent;
                a = e?.AttackerSide?.LeaderParty?.Name?.ToString();
                d = e?.DefenderSide?.LeaderParty?.Name?.ToString();
            }
            catch { }
            _battleName = a != null && d != null ? $"Field battle: {a} against {d}" : "Field battle";
            return _battleName;
        }

        /// <summary>
        /// A leader's shout or the player's order goes into the history of every hero fighting in the battle, on both
        /// sides, so they can bring it up later and the world events read it.
        /// </summary>
        private static void ToMemory(string line)
        {
            try
            {
                if (!S.Get.BattleAIToMemory || _mission == null || string.IsNullOrWhiteSpace(line)) return;
                string text = $"[Battle order][{BattleName()}] {line}";
                double day = CampaignTime.Now.ToDays;
                var done = new HashSet<string>();
                foreach (var team in _mission.Teams)
                {
                    if (team == null || team.Side == BattleSideEnum.None) continue;
                    foreach (var a in team.ActiveAgents)
                    {
                        var h = (a?.Character as CharacterObject)?.HeroObject;
                        if (h == null || h == Hero.MainHero || !done.Add(h.StringId)) continue;
                        Memory.MemoryStore.Get(h.StringId, h.Name.ToString()).Turns.Add(new Memory.ChatTurn { Role = "player", Day = day, Text = text });
                    }
                }
                if (done.Count > 0) Log.Info($"[battle] noted in the memory of {done.Count} hero(es): {line}");
            }
            catch (Exception ex) { Log.Error("Battle orders into memory", ex); }
        }

        private static void Release(Side s)
        {
            foreach (var f in s.Held) { try { if (f.CountOfUnits > 0 && !f.IsAIControlled && f.PlayerOwner == null) f.SetControlledByAI(true); } catch { } }
            s.Held.Clear(); s.Doing.Clear();
        }

        // ============================================================ a leader's decision

        private static void Decide(Side s, float now)
        {
            var cfg = S.Get;
            var team = s.Team;
            Snapshot(team, s, out string own, out string foe, out var centre, out var front, out var mainEnemy);
            if (mainEnemy == null) return;
            var general = team.GeneralAgent != null && team.GeneralAgent.IsActive() ? team.GeneralAgent : null;
            string commander = general?.Name ?? (team.IsPlayerAlly ? "the allied commander" : "the enemy commander");
            var enemies = EnemiesOf(team).ToList();
            string enemyName = enemies.Any(e => e.IsPlayerTeam || e.IsPlayerAlly) ? $"the host of {Hero.MainHero.Name}" + (Hero.MainHero.MapFaction != null ? $" ({Hero.MainHero.MapFaction.Name})" : "")
                             : enemies.Select(e => e.GeneralAgent?.Name).FirstOrDefault(x => x != null) ?? "the enemy host";
            int ownMen = Men(team), foeMen = enemies.Sum(Men);
            int foeStart = Sides.Where(x => enemies.Contains(x.Team)).Sum(x => x.StartMen);
            if (foeStart < foeMen) foeStart = foeMen;
            string prompt = TCommander.Format("commander", commander, "enemy", enemyName, "temper", Temper(general), "time", $"{(int)(now / 60f)} min {(int)(now % 60f)} s",
                "own_total", ownMen, "own_start", Math.Max(s.StartMen, ownMen), "enemy_total", foeMen, "enemy_start", foeStart, "own", own, "foe", foe,
                "history", s.History.Count == 0 ? "(none yet: this is your first order)" : string.Join(" → ", s.History), "language", cfg.Language);

            s.Waiting = true; _requests++;
            int gen = ++s.Gen;
            var m = _mission;
            int session = DiplomacyAI.World.WorldSim.Session;
            s.MenAtLastDecision = ownMen;
            LlmClient.CompleteAsync(new List<ChatMessage> { new ChatMessage("user", prompt) }, wantJson: true, task: "battle", maxTokensOverride: 500, preferredProvider: cfg.ProviderBattle).ContinueWith(t =>
            {
                var res = t.IsFaulted ? null : t.Result;
                MainThread.Post(() =>
                {
                    _requests = Math.Max(0, _requests - 1);
                    s.Waiting = false;
                    try
                    {
                        if (session != DiplomacyAI.World.WorldSim.Session || Mission.Current != m || _mission != m || gen != s.Gen || !BattleOn(m)) return;
                        if (res == null || !res.Ok) { Log.Warn("[battle] no orders from the AI: " + res?.Error); return; }
                        if (m.CurrentTime - now > MaxLateSeconds) { Log.Info($"[battle] late response ({(int)(m.CurrentTime - now)} s), discarded"); return; }
                        int a = res.Text.IndexOf('{'), b = res.Text.LastIndexOf('}');
                        if (a < 0 || b <= a) return;
                        var j = JObject.Parse(res.Text.Substring(a, b - a + 1));
                        // The snapshot is a few seconds old, so re-read positions for the flanks
                        Snapshot(team, s, out _, out _, out var c2, out var f2, out var me2);
                        var shown = new StringBuilder();
                        int done = Apply(team, s, j["orders"] as JArray, c2, f2, me2, false, shown);
                        s.LastOkAt = m.CurrentTime;
                        string plan = ((string)j["plan"] ?? "").Trim(), shout = ((string)j["shout"] ?? "").Trim();
                        if (plan.Length > 3) { s.History.Add(plan); while (s.History.Count > 4) s.History.RemoveAt(0); }
                        var color = team.IsPlayerAlly || team.IsPlayerTeam ? new Color(0.55f, 0.9f, 0.55f) : new Color(1f, 0.55f, 0.45f);
                        if (shout.Length > 1 && cfg.BattleAIShouts)
                        {
                            Say($"{commander}: {shout}", color);
                            try { if (general != null && general.IsActive()) Bubbles.Show(general, shout, 5f); } catch { }
                        }
                        if (shout.Length > 1) ToMemory($"{commander}: \"{shout}\"");
                        if (cfg.BattleAIShowOrders && done > 0) Say($"[{commander}] {shown.ToString().TrimEnd(' ', ';')}", new Color(0.7f, 0.7f, 0.7f));
                        Log.Info($"[battle] {commander} ({ownMen} vs {foeMen}): {shown}— {plan}");
                    }
                    catch (Exception ex) { Log.Error("Battle orders", ex); }
                });
            });
        }

        // ============================================================ player orders (Alt+B)

        private static void PlayerOrder()
        {
            var cfg = S.Get;
            if (!Config.ModConfig.Current.Providers.Any(p => p.IsUsable)) { Say("Diplomacy AI: no hay ninguna api_key configurada.", Colors.Red); return; }
            InformationManager.ShowTextInquiry(new TextInquiryData(L.T("DAI_56a85a72", "Órdenes a tus tropas"), L.T("DAI_33dbf353", "Escríbelas con tus palabras: «infantería en muro de escudos y aguantad», «la caballería por la izquierda contra sus arqueros», «todos a la carga»…") + DiplomacyAI.Voice.Listen.HintForBattle(),
                true, true, L.T("DAI_e5c9b3a8", "Ordenar"), L.T("DAI_e5c9b3a4", "Cancelar"), GiveOrder, null, false, t => new Tuple<bool, string>(!string.IsNullOrWhiteSpace(t), L.T("DAI_ca0dcdf4", "Escribe una orden"))), true);
        }

        /// <summary>Your order in your own words, typed (Alt+B) or said aloud: the captains turn it into real orders.</summary>
        internal static void GiveOrder(string text)
        {
            var cfg = S.Get;
            text = (text ?? "").Trim();
            var m = Mission.Current;
            if (text.Length == 0 || !BattleOn(m) || _playerWaiting) return;
            var team = m.PlayerTeam;
            Snapshot(team, null, out string own, out string foe, out _, out _, out _);
            string prompt = TPlayerOrder.Format("own", own, "foe", foe, "said", text.Replace("«", "\"").Replace("»", "\""), "language", cfg.Language);
            _playerWaiting = true;
            int session = DiplomacyAI.World.WorldSim.Session;
            Say(L.F("DAI_2bd4d43b", $"Ordenas: «{text}»"), new Color(0.55f, 0.9f, 0.55f));
            try { Bubbles.Show(Agent.Main, text, 4f); } catch { }
            LlmClient.CompleteAsync(new List<ChatMessage> { new ChatMessage("user", prompt) }, wantJson: true, task: "order", maxTokensOverride: 400, preferredProvider: cfg.ProviderBattle).ContinueWith(t =>
            {
                var res = t.IsFaulted ? null : t.Result;
                MainThread.Post(() =>
                {
                    _playerWaiting = false;
                    try
                    {
                        if (session != DiplomacyAI.World.WorldSim.Session || Mission.Current != m || !BattleOn(m)) return;
                        if (res == null || !res.Ok) { Say(L.T("DAI_ab14812d", "Tus hombres no han entendido la orden (la IA no ha respondido)."), Colors.Red); return; }
                        int a = res.Text.IndexOf('{'), b = res.Text.LastIndexOf('}');
                        if (a < 0 || b <= a) return;
                        var j = JObject.Parse(res.Text.Substring(a, b - a + 1));
                        Snapshot(team, null, out _, out _, out var c2, out var f2, out var me2);
                        var shown = new StringBuilder();
                        int done = Apply(team, null, j["orders"] as JArray, c2, f2, me2, true, shown);
                        string understood = ((string)j["understood"] ?? "").Trim();
                        Say(done > 0 ? L.F("DAI_6c53dc0f", $"Tus capitanes: {(understood.Length > 2 ? understood : shown.ToString())}") : L.T("DAI_7237f719", "Tus capitanes no saben qué hacer con esa orden."), done > 0 ? new Color(0.55f, 0.9f, 0.55f) : Colors.Gray);
                        Log.Info($"[battle] player order '{text}' -> {shown}");
                        if (done > 0) ToMemory($"{Hero.MainHero.Name}: \"{text}\"" + (understood.Length > 2 ? $" (ack: \"{understood}\")" : ""));
                    }
                    catch (Exception ex) { Log.Error("Player order in battle", ex); }
                });
            });
        }

        /// <summary>A field battle where you may give orders in your own words: voice input with no window open goes there.</summary>
        internal static bool TakesVoiceOrders
        {
            get { try { var m = Mission.Current; return S.Get.BattleAITextOrders && BattleOn(m) && Agent.Main != null && Agent.Main.IsActive() && !_playerWaiting; } catch { return false; } }
        }

        // ============================================================ tick

        public static void Tick(float dt)
        {
            try
            {
                var cfg = S.Get;
                var m = Mission.Current;
                if (!(cfg.EnableBattleAI || cfg.BattleAITextOrders) || !BattleOn(m))
                {
                    if (_mission != null) { _mission = null; Sides.Clear(); _requests = 0; _playerWaiting = false; _battleName = null; }
                    return;
                }
                if (_mission != m)
                {
                    _mission = m; Sides.Clear(); _requests = 0; _playerWaiting = false; _battleName = null;
                    Log.Info(cfg.EnableBattleAI ? "[battle] field battle starts: tactics AI active" : "[battle] field battle starts: only orders in your own words");
                }
                float now = m.CurrentTime;

                if (cfg.BattleAITextOrders && Hotkeys.Pressed(Hotkeys.Id.BattleOrders) && Agent.Main.IsActive() && !_playerWaiting)
                    PlayerOrder();

                if (!cfg.EnableBattleAI) return;        // leader AI is a separate toggle
                foreach (var team in m.Teams)
                {
                    if (team == null || team.Side == BattleSideEnum.None || team.ActiveAgents.Count == 0) continue;
                    bool friendly = team.IsPlayerTeam || team.IsPlayerAlly;
                    if (team.IsPlayerTeam && team.IsPlayerGeneral) continue;                 // player commands this team
                    if (friendly ? !cfg.BattleAIAllies : !cfg.BattleAIEnemy) continue;
                    var s = Sides.FirstOrDefault(x => x.Team == team);
                    if (s == null)
                    {
                        s = new Side { Team = team, StartMen = Men(team), NextAt = now + 6f + Sides.Count * 4f };
                        s.MenAtLastDecision = s.StartMen;
                        Sides.Add(s);
                    }
                    int men = Men(team);
                    if (men > s.StartMen) s.StartMen = men;      // reinforcements
                    if (men == 0) continue;

                    // If the AI hasn't given valid orders in a while, hand formations back to the game's tactics (with long intervals, at most 45 s of slack)
                    if (s.Held.Count > 0 && s.LastOkAt >= 0f && now - s.LastOkAt > Math.Min(cfg.BattleAIInterval * 2.5f, cfg.BattleAIInterval + 45f)) { Release(s); Log.Info("[battle] no recent decisions: command returned to the game's tactics"); }

                    if (s.Waiting || _requests >= 2) continue;
                    bool heavyLosses = s.MenAtLastDecision > 0 && men < s.MenAtLastDecision * 0.82f && now >= s.NextAt - cfg.BattleAIInterval + 12f;
                    if (now < s.NextAt && !heavyLosses) continue;
                    s.NextAt = now + cfg.BattleAIInterval;
                    Decide(s, now);
                }
            }
            catch (Exception ex) { Log.Error("Battle AI", ex); _mission = null; Sides.Clear(); }
        }
    }
}
