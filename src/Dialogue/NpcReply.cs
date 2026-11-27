using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DiplomacyAI.Memory;
using Newtonsoft.Json.Linq;

namespace DiplomacyAI.Dialogue
{
    internal class NpcReply
    {
        public string Reply = "";
        public int RelationChange;
        public int TrustChange;
        public int RomanceChange;
        public int TensionChange;
        public World.QuestRequest Quest;
        public string SignificantEvent = "";
        public string Remember = "";
        public bool EndConversation;
        public string PlayerIntroducedAs = "";
        public string PlayerClaims = "";
        public List<string> Actions = new List<string>();
        public CharacterProfile Profile;
        public string RumorText = "";
        public string RumorTitleLocal = "";
        public string RumorTextLocal = "";
        public int RumorImportance;
        public string Thoughts = "";
        public string Mood = "";
        public string MoodReason = "";
        public string MoodShown = "";
        /// <summary>How they look while saying this line (one of Gestures.Emotions), and what they do with their body (Gestures.GestureNames).</summary>
        public string Emotion = "";
        public string Gesture = "";
        /// <summary>How the line is said aloud (tts_instructions), for the voice.</summary>
        public string TtsInstructions = "";

        // An action written inside the spoken line instead of in the "actions" array: [swear_fealty], <make_peace:they_pay=500>,
        // [action: set_free]. Group 1 is the explicit "action:" prefix, 2 the identifier, 3 the argument.
        private static readonly Regex InlineTag = new Regex(
            @"[\[<]\s*/?\s*(actions?\s*[:=]\s*)?([A-Za-z]+(?:_[A-Za-z]+)*)\s*(?:[:=]\s*([^\]\[<>]{0,200}))?\s*/?\s*[\]>]", RegexOptions.CultureInvariant);

        /// <summary>The action name of a command as the executor reads it: what comes before the colon, lowercased, with underscores.</summary>
        internal static string ActionName(string command)
        {
            string c = (command ?? "").Trim();
            int colon = c.IndexOf(':');
            return (colon >= 0 ? c.Substring(0, colon) : c).Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        }

        /// <summary>
        /// Takes action tags out of the spoken line. The game's dialogue box drops everything from a "[" to the next "]"
        /// (it reads them as animation tags), and to the end of the text when the bracket is never closed, so a tag
        /// left in the line would cut the reply short. Only a tag that names a real action, or that says "action:"
        /// itself, is touched: the real one is moved to the actions, a made-up "action: x" is removed. Any other
        /// bracketed text ([sighs], [to_the_guard], <i>) stays in the line as it is.
        /// </summary>
        internal static void LiftInlineActions(NpcReply r)
        {
            if (r == null || string.IsNullOrEmpty(r.Reply) || r.Reply.IndexOfAny(new[] { '[', '<' }) < 0) return;
            try
            {
                string text = InlineTag.Replace(r.Reply, m =>
                {
                    string name = m.Groups[2].Value.ToLowerInvariant();
                    bool prefixed = m.Groups[1].Success;
                    bool known = NpcActions.Knows(name);
                    // a single word is only an action when it says so: [leave] or [wait] can be a gesture
                    if (!prefixed && (!known || name.IndexOf('_') < 0)) return m.Value;
                    string arg = m.Groups[3].Success ? m.Groups[3].Value.Trim() : "";
                    // "[swear_fealty: I, X, swear to you...]": what follows is the spoken oath, not an argument. It stays in the line.
                    bool spoken = arg.IndexOf('|') < 0 && arg.IndexOf('=') < 0 && arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length >= 4;
                    // whole names, so a "grant" already asked for does not hide "grant_fief"
                    if (known && !r.Actions.Any(a => ActionName(a) == name))
                        r.Actions.Add(arg.Length > 0 && !spoken ? name + ":" + arg : name);
                    return spoken ? " " + arg + " " : " ";
                });
                if (text == r.Reply) return;
                text = Regex.Replace(text, @"[ 	]{2,}", " ");
                text = Regex.Replace(text, @" +([,.;:!?])", "$1").Trim();
                DiplomacyAI.Core.Log.Warn("Action written inside the sentence: moved out of the text so it does not get cut");
                r.Reply = text;
            }
            catch { }
        }

        /// <summary>Parses the model's JSON reply. If it isn't valid JSON, the raw text is used as the reply.</summary>
        public static NpcReply Parse(string raw)
        {
            var r = ParseCore(raw);
            LiftInlineActions(r);
            return r;
        }

        private static NpcReply ParseCore(string raw)
        {
            var r = new NpcReply();
            if (string.IsNullOrWhiteSpace(raw)) return r;

            var json = ExtractJson(raw);
            if (json != null)
            {
                try
                {
                    JObject j;
                    try { j = JObject.Parse(json); }
                    catch { j = JObject.Parse(Repair(json)); }   // almost valid JSON: missing value, trailing comma, unclosed braces
                    r.Reply = Str(j["reply"]) ?? Str(j["response"]) ?? Str(j["text"]) ?? "";
                    r.RelationChange = ToInt(j["relation_change"]);
                    r.TrustChange = ToInt(j["trust_change"]);
                    r.RomanceChange = ToInt(j["romance_change"]);
                    r.TensionChange = ToInt(j["tension_change"]);
                    r.Quest = World.QuestRequest.Parse(j["quest"] ?? j["quest_action"]);
                    r.SignificantEvent = j["significant_event"]?.Type == JTokenType.String ? (Str(j["significant_event"]) ?? "") : "";
                    r.Remember = Str(j["remember"]) ?? "";
                    r.EndConversation = ToBool(j["end_conversation"]);
                    r.PlayerIntroducedAs = Str(j["player_introduced_as"]) ?? "";
                    r.PlayerClaims = (Str(j["player_claims"]) ?? "").Trim();
                    r.Thoughts = Str(j["thoughts"]) ?? "";
                    r.Mood = Str(j["mood"]) ?? "";
                    r.MoodReason = Str(j["mood_reason"]) ?? "";
                    r.MoodShown = (Str(j["mood_shown"]) ?? "").Trim();
                    r.Emotion = (Str(j["emotion"]) ?? Str(j["expression"]) ?? "").Trim();
                    r.Gesture = (Str(j["gesture"]) ?? "").Trim();
                    r.TtsInstructions = (Str(j["tts_instructions"]) ?? "").Trim();

                    if (j["actions"] is JArray arr)
                        r.Actions = arr.Select(x => x?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                    else if (j["actions"]?.Type == JTokenType.String)
                        r.Actions = j["actions"].ToString().Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

                    if (j["profile"] is JObject p)
                    {
                        r.Profile = new CharacterProfile
                        {
                            GivenName = Str(p["given_name"]) ?? Str(p["name"]) ?? "",
                            Personality = Str(p["personality"]) ?? "",
                            Backstory = Str(p["backstory"]) ?? "",
                            SpeechStyle = Str(p["speech_style"]) ?? "",
                            Goals = Str(p["goals"]) ?? "",
                            Secret = Str(p["secret"]) ?? "",
                            Drives = Str(p["drives"]) ?? "",
                            Values = Str(p["values"]) ?? "",
                            SocialBehavior = Str(p["social_behavior"]) ?? "",
                            CognitiveStyle = Str(p["cognitive_style"]) ?? "",
                            Religion = Str(p["religion"]) ?? "",
                            Reputation = Str(p["reputation"]) ?? "",
                        };
                        if (p["naivety"] != null && double.TryParse(p["naivety"].ToString().Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                                                                    System.Globalization.CultureInfo.InvariantCulture, out double nv))
                            r.Profile.Naivety = Math.Max(0.0, Math.Min(1.0, nv));
                        if (p["sample_lines"] is JArray lines)
                            r.Profile.SampleLines = lines.Select(x => x?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).Take(8).ToList();
                        // a reply may bring only the fields that were missing: kept unless it brings nothing at all
                        if (!r.Profile.HasAny) r.Profile = null;
                        else World.Lore.Tidy(r.Profile);
                    }

                    if (j["rumor"] is JObject rumor)
                    {
                        r.RumorText = Str(rumor["text"]) ?? "";
                        r.RumorImportance = ToInt(rumor["importance"]);
                        r.RumorTitleLocal = Str(rumor["title_local"]) ?? "";
                        r.RumorTextLocal = Str(rumor["text_local"]) ?? "";
                    }
                    else if (j["rumor"]?.Type == JTokenType.String)
                    {
                        r.RumorText = Str(j["rumor"]) ?? "";
                        r.RumorImportance = 1;
                    }

                    if (r.Reply.Length > 0) return r;
                }
                catch { /* fall back to text mode */ }
            }

            // Broken JSON: salvage the spoken line at least. Raw JSON is never shown to the player.
            if (json != null)
            {
                raw = EscapeInnerQuotes(json);      // so an inner quote doesn't cut the salvaged text short
                var m = Regex.Match(raw, "\"(?:reply|response)\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Singleline);
                if (m.Success)
                {
                    try { r.Reply = (string)JToken.Parse("\"" + m.Groups[1].Value + "\""); } catch { r.Reply = m.Groups[1].Value; }
                    var acts = Regex.Match(raw, "\"actions\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                    if (acts.Success)
                        r.Actions = Regex.Matches(acts.Groups[1].Value, "\"((?:\\\\.|[^\"\\\\])*)\"").Cast<Match>().Select(x => x.Groups[1].Value).Where(x => x.Length > 0).ToList();
                    r.EndConversation = Regex.IsMatch(raw, "\"end_conversation\"\\s*:\\s*true");
                    var em = Regex.Match(raw, "\"emotion\"\\s*:\\s*\"([A-Za-z_ ]{1,30})\"");
                    if (em.Success) r.Emotion = em.Groups[1].Value.Trim();
                    var ge = Regex.Match(raw, "\"gesture\"\\s*:\\s*\"([A-Za-z_ ]{1,30})\"");
                    if (ge.Success) r.Gesture = ge.Groups[1].Value.Trim();
                    if (r.Reply.Length > 0) return r;
                }
                r.Reply = "";
                return r;   // ChatSession shows a neutral gesture instead, better than a JSON dump
            }

            // No JSON at all: the whole text is the reply
            r.Reply = Regex.Replace(raw, @"^```\w*|```$", "", RegexOptions.Multiline).Trim();
            return r;
        }

        /// <summary>Fixes the usual mistakes models make when writing JSON.</summary>
        private static string Repair(string json)
        {
            // unescaped quotes inside a string (he said "go away")
            json = EscapeInnerQuotes(json);
            // "key": followed by , } or ] becomes null
            json = Regex.Replace(json, "(\"[A-Za-z_]+\"\\s*:)\\s*(?=[,}\\]])", "$1 null");
            // trailing commas
            json = Regex.Replace(json, ",\\s*([}\\]])", "$1");
            // unclosed braces or brackets (reply got cut off)
            int braces = 0, brackets = 0; bool inStr = false, esc = false;
            foreach (char c in json)
            {
                if (esc) { esc = false; continue; }
                if (c == '\\') { esc = true; continue; }
                if (c == '"') { inStr = !inStr; continue; }
                if (inStr) continue;
                if (c == '{') braces++; else if (c == '}') braces--;
                else if (c == '[') brackets++; else if (c == ']') brackets--;
            }
            if (inStr) json += "\"";
            while (brackets-- > 0) json += "]";
            while (braces-- > 0) json += "}";
            return json;
        }

        /// <summary>
        /// Escapes quotes inside strings. Inside a string, a quote only closes it if what follows (after optional spaces)
        /// is , } ] : or the end. After a comma there has to be the start of a value or a key.
        /// Valid JSON comes out unchanged.
        /// </summary>
        internal static string EscapeInnerQuotes(string json)
        {
            if (string.IsNullOrEmpty(json) || json.IndexOf('"') < 0) return json;
            var sb = new StringBuilder(json.Length + 16);
            bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (!inStr)
                {
                    sb.Append(c);
                    if (c == '"') inStr = true;
                    continue;
                }
                if (c == '\\')
                {
                    sb.Append(c);
                    if (i + 1 < json.Length) sb.Append(json[++i]);
                    continue;
                }
                if (c != '"') { sb.Append(c); continue; }
                if (ClosesString(json, i)) { sb.Append(c); inStr = false; }
                else sb.Append("\\\"");
            }
            return sb.ToString();
        }

        private static bool ClosesString(string s, int quote)
        {
            int k = quote + 1; bool newline = false;
            while (k < s.Length && char.IsWhiteSpace(s[k])) { if (s[k] == '\n') newline = true; k++; }
            if (k >= s.Length) return true;
            char n = s[k];
            if (n == '}' || n == ']' || n == ':') return true;
            if (n == '"') return newline;       // missing comma between fields, closing is the safer guess
            if (n != ',') return false;
            // after the comma: another key, another element, or the closing bracket
            k++;
            while (k < s.Length && char.IsWhiteSpace(s[k])) k++;
            if (k >= s.Length) return true;
            n = s[k];
            return n == '"' || n == '{' || n == '[' || n == '}' || n == ']' || n == '-' || char.IsDigit(n)
                || string.CompareOrdinal(s, k, "true", 0, 4) == 0 || string.CompareOrdinal(s, k, "false", 0, 5) == 0 || string.CompareOrdinal(s, k, "null", 0, 4) == 0;
        }

        private static string Str(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return null;
            var s = t.ToString().Trim();
            return s.Length == 0 ? null : s;
        }

        private static string ExtractJson(string s)
        {
            int a = s.IndexOf('{');
            int b = s.LastIndexOf('}');
            if (a < 0) return null;
            // no closing brace means the reply was cut off: take it to the end and let Repair close it
            return b > a ? s.Substring(a, b - a + 1) : s.Substring(a);
        }

        private static int ToInt(JToken t)
        {
            if (t == null) return 0;
            if (t.Type == JTokenType.Integer) return (int)t;
            if (t.Type == JTokenType.Float) return (int)Math.Round((double)t);
            return int.TryParse(t.ToString().Replace("+", "").Trim(), out var v) ? v : 0;
        }

        private static bool ToBool(JToken t)
        {
            if (t == null) return false;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            var s = t.ToString().Trim().ToLowerInvariant();
            return s == "true" || s == "yes" || s == "1";
        }
    }
}
