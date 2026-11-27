using System;
using System.Collections.Generic;
using System.Linq;
using DiplomacyAI.Core;
using DiplomacyAI.Llm;
using DiplomacyAI.Prompt;
using DiplomacyAI.Settings;
using DiplomacyAI.World;
using Newtonsoft.Json.Linq;
using TaleWorlds.MountAndBlade;

namespace DiplomacyAI.Dialogue
{
    /// <summary>
    /// Unfinished business. When a talk in a scene ends (a group talk you were in, or a circle you could hear) one short
    /// request asks whether something was left undone that one of those still here would act on now: an order not carried
    /// out, a threat or accusation left hanging, an unanswered question, a promise to deal with someone. If so, that person
    /// goes to the other one now: to the player, they walk up and speak first; to someone else, they go and talk to them.
    /// At most twice for the same pair and once every 90 seconds for the same person in a scene.
    /// </summary>
    internal static class SceneMatters
    {
        private static readonly Tpl TMatter = new Tpl("scene/scene_matter.txt",
@"### Follow-up check ###
A conversation has finished in {place}. Read it and the list of people who are still present, then say whether one of them now gets up to settle something with somebody else in the room.
That happens only when the talk left a loose end that this person would not let drop: they were told to do something, they were insulted or threatened in front of others, they made an accusation, they asked something and got no answer, or they announced they would have a word with someone.
Usually nothing like that happens: people talk and move on. In that case the answer is {""who"": ""none""}.
The player is never the one who gets up (they decide for themselves), but someone may come to the player.
In the transcript, ""A (to B): ..."" means A said it to B. Lines are in the order they were spoken.

Transcript:
{transcript}

Still present:
{people}

Reply with JSON and nothing else: {""who"": ""<id of the person who gets up>"", ""to"": ""<id of the person they approach>"", ""reason"": ""short, as they would put it""} or {""who"": ""none""}.");

        private static readonly Tpl TUnfinished = new Tpl("scene/unfinished_business.txt",
@"### Loose end ###
The conversation is over, but you are not done: {matter}. So you have walked over to {target}. Say what you came to say, in your own way.");

        public static void Touch() { var _ = TMatter.Key + TUnfinished.Key; }

        private const float Reach = 30f, Cooldown = 90f;
        private const int PerPair = 2, Lines = 12;

        private static Mission _mission;
        private static readonly Dictionary<string, int> Pairs = new Dictionary<string, int>();
        private static readonly Dictionary<Agent, float> LastAt = new Dictionary<Agent, float>();
        private static volatile bool _asking;

        public static void ResetSession() { _mission = null; Pairs.Clear(); LastAt.Clear(); _asking = false; }

        /// <summary>
        /// A talk in a scene ended. <paramref name="people"/>: who took part; <paramref name="said"/>: its lines, "Name (to X): line".
        /// <paramref name="playerIn"/>: the player was one of them; otherwise one of them must have been within earshot.
        /// </summary>
        public static void After(string what, string place, IList<(Agent agent, Speaker who, string desc)> people, IList<string> said, bool playerIn)
        {
            try
            {
                var m = Mission.Current;
                var me = Agent.Main;
                if (m == null || me == null || !me.IsActive() || people == null || said == null) return;
                if (m != _mission) { _mission = m; Pairs.Clear(); LastAt.Clear(); }
                var lines = said.Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("(")).ToList();
                if (lines.Count < 3 || _asking) return;
                var here = people.Where(p => p.agent != null && p.who != null && p.agent.IsActive() && p.agent != me && p.agent.Position.Distance(me.Position) <= Reach)
                                 .GroupBy(p => p.agent).Select(g => g.First()).ToList();
                if (here.Count == 0) return;
                if (!playerIn && !here.Any(p => p.agent.Position.Distance(me.Position) <= Math.Max(1, S.Get.OverhearRadius))) return;

                var ids = new Dictionary<string, (Agent agent, Speaker who, string desc)>(StringComparer.OrdinalIgnoreCase);
                var sb = new System.Text.StringBuilder();
                int n = 0;
                foreach (var p in here)
                {
                    string id = "p" + (++n);
                    ids[id] = p;
                    sb.AppendLine($"- {id}: {p.who.Name}" + (string.IsNullOrWhiteSpace(p.desc) ? "" : ", " + p.desc.Trim()));
                }
                string player = TaleWorlds.CampaignSystem.Hero.MainHero?.Name?.ToString() ?? "the player";
                sb.AppendLine($"- player: {player}, the player");
                string transcript = string.Join("\n", lines.Skip(Math.Max(0, lines.Count - Lines)).Select(l => "- " + l));
                string ask = TMatter.Format("place", place ?? "here", "transcript", transcript, "people", sb.ToString().TrimEnd());
                int session = WorldSim.Session;
                _asking = true;
                LlmClient.CompleteAsync(new List<ChatMessage> { new ChatMessage("user", ask) }, wantJson: true, maxTokensOverride: 200, task: "scene_matter")
                    .ContinueWith(t =>
                    {
                        var r = t.IsFaulted ? null : t.Result;
                        _asking = false;        // here, not on the main thread, so a scene that ends meanwhile cannot leave it stuck
                        MainThread.Post(() =>
                        {
                            if (session != WorldSim.Session || Mission.Current != m) return;
                            Take(what, r, ids, m);
                        });
                    });
            }
            catch (Exception ex) { _asking = false; Log.Error("Unfinished business: question", ex); }
        }

        private static void Take(string what, LlmResult r, Dictionary<string, (Agent agent, Speaker who, string desc)> ids, Mission m)
        {
            try
            {
                if (r == null || !r.Ok) { Log.Warn($"[scene] follow-up after {what}: no answer ({r?.Error})"); return; }
                int a = r.Text.IndexOf('{'), b = r.Text.LastIndexOf('}');
                if (a < 0 || b <= a) { Log.Info($"[scene] follow-up after {what}: the answer is not JSON"); return; }
                var j = JObject.Parse(r.Text.Substring(a, b - a + 1));
                string actorId = ((string)j["who"] ?? "").Trim(), targetId = ((string)j["to"] ?? "").Trim();
                string matter = ((string)j["reason"] ?? "").Trim();
                if (actorId.Length == 0 || actorId.Equals("none", StringComparison.OrdinalIgnoreCase) || actorId.Equals("nobody", StringComparison.OrdinalIgnoreCase)) { Log.Info($"[scene] after {what}: no follow-up"); return; }
                if (matter.Length == 0) matter = "something was left unsettled";
                if (!ids.TryGetValue(actorId, out var actor) || actor.agent == null || !actor.agent.IsActive())
                { Log.Info($"[scene] after {what}: unusable follow-up ({actorId} -> {targetId})"); return; }
                bool toPlayer = targetId.Equals("player", StringComparison.OrdinalIgnoreCase);
                Agent target = toPlayer ? Agent.Main : ids.TryGetValue(targetId, out var t) ? t.agent : null;
                if (target == null || !target.IsActive() || target == actor.agent)
                { Log.Info($"[scene] after {what}: unusable follow-up ({actorId} -> {targetId})"); return; }

                string pair = actor.who.Key + ">" + (toPlayer ? "player" : ids[targetId].who.Key);
                float now = m.CurrentTime;
                Pairs.TryGetValue(pair, out int times);
                if (times >= PerPair || (LastAt.TryGetValue(actor.agent, out float last) && now - last < Cooldown))
                { Log.Info($"[scene] after {what}: {actor.who.Name} has already dealt with this once, skipped"); return; }

                string targetName = toPlayer ? (TaleWorlds.CampaignSystem.Hero.MainHero?.Name?.ToString() ?? "the player") : ids[targetId].who.Name;
                bool went;
                if (toPlayer)
                {
                    var s = actor.who;
                    s.SituationKind = "initiative";
                    s.Situation = TUnfinished.Format("matter", matter, "target", targetName);
                    went = Initiative.Start(actor.agent, s, s.Situation + " Speak first.");
                }
                else
                {
                    went = !Ambient.ErrandBusy;
                    if (went) Ambient.SendTo(actor.agent, target, TUnfinished.Format("matter", matter, "target", targetName), false);
                }
                if (!went) { Log.Info($"[scene] after {what}: {actor.who.Name} could not go to {targetName}"); return; }
                Pairs[pair] = times + 1;
                LastAt[actor.agent] = now;
                Log.Info($"[scene] after {what}: {actor.who.Name} goes to {targetName} about unfinished business: {matter}");
            }
            catch (Exception ex) { Log.Error("Unfinished business: answer", ex); }
        }
    }
}
