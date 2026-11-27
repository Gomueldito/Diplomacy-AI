using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DiplomacyAI.Core;
using DiplomacyAI.Memory;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;

namespace DiplomacyAI.Prompt
{
    /// <summary>
    /// Editable prompt template. The default text lives in code. When a campaign loads it gets copied to
    /// save_data\[campaign]\prompts\[folder]\[file].txt, and from then on the file wins.
    /// Placeholders go in braces: {npc_name}, {language}...
    /// </summary>
    internal class Tpl
    {
        public readonly string Key;       // e.g. "rules/dialogue_rules.txt"
        public readonly string Default;
        private string _cached;
        private string _cachedPath;
        private DateTime _cachedStamp;
        private DateTime _nextCheck;

        public Tpl(string key, string defaultText)
        {
            Key = key.Replace('\\', '/');
            Default = (defaultText ?? "").Replace("\r\n", "\n").Trim('\n');
            Templates.Register(this);
        }

        /// <summary>Current text: the campaign file if it exists, otherwise the default. The file is re-checked every 2 seconds.</summary>
        public string Text
        {
            get
            {
                try
                {
                    var path = Templates.PathFor(Key);
                    if (path == null) return Default;
                    var now = DateTime.UtcNow;
                    if (_cached != null && _cachedPath == path && now < _nextCheck) return _cached;
                    _nextCheck = now.AddSeconds(2);
                    if (!File.Exists(path)) { _cached = Default; _cachedPath = path; return Default; }
                    var stamp = File.GetLastWriteTimeUtc(path);
                    if (_cached == null || _cachedPath != path || stamp != _cachedStamp)
                    {
                        var text = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Trim('\n', ' ', '﻿');
                        _cached = text.Length == 0 ? Default : text;   // empty file means use the default
                        _cachedPath = path; _cachedStamp = stamp;
                    }
                    return _cached;
                }
                catch { return Default; }
            }
        }

        /// <summary>Fills placeholders from name/value pairs: Format("npc_name", "Rhagaea", "language", "Spanish").</summary>
        public string Format(params object[] pairs)
        {
            var sb = new StringBuilder(Text);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                sb.Replace("{" + pairs[i] + "}", pairs[i + 1]?.ToString() ?? "");
            return sb.ToString();
        }

        public override string ToString() => Text;
    }

    internal static class Templates
    {
        private static readonly Dictionary<string, Tpl> All = new Dictionary<string, Tpl>(StringComparer.OrdinalIgnoreCase);
        private static string _campaignDir;   // ...\save_data\<id>\prompts
        private const string ManifestName = "_defaults.json";

        public static void Register(Tpl t) { lock (All) All[t.Key] = t; }

        public static Tpl Get(string key) { lock (All) return All.TryGetValue(key.Replace('\\', '/'), out var t) ? t : null; }

        public static List<Tpl> AllTemplates() { lock (All) return All.Values.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).ToList(); }

        /// <summary>For templates created at runtime (actions).</summary>
        public static Tpl GetOrAdd(string key, string defaultText) => Get(key) ?? new Tpl(key, defaultText);

        public static string PathFor(string key) => _campaignDir == null ? null : Path.Combine(_campaignDir, key.Replace('/', Path.DirectorySeparatorChar));

        private static string Hash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in s.Replace("\r\n", "\n").Trim('\n', ' ', '﻿')) { h ^= c; h *= 16777619; }
                return h.ToString("x8");
            }
        }

        /// <summary>
        /// Sets up the campaign's prompts folder. Creates missing files and, when a new version changes a default, updates
        /// the files the user never touched. Hand-edited files are left alone.
        /// </summary>
        public static void UseCampaign(string campaignId)
        {
            try
            {
                if (string.IsNullOrEmpty(campaignId)) { _campaignDir = null; return; }
                var dir = Path.Combine(SaveFiles.DirFor(campaignId), "prompts");
                Directory.CreateDirectory(dir);
                var manifestPath = Path.Combine(dir, ManifestName);
                Dictionary<string, string> manifest = null;
                try { if (File.Exists(manifestPath)) manifest = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(manifestPath)); } catch { }
                manifest = manifest ?? new Dictionary<string, string>();

                List<Tpl> all;
                lock (All) all = All.Values.ToList();
                int created = 0, updated = 0, custom = 0;
                foreach (var t in all)
                {
                    var path = Path.Combine(dir, t.Key.Replace('/', Path.DirectorySeparatorChar));
                    string defHash = Hash(t.Default);
                    if (!File.Exists(path))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllText(path, t.Default.Replace("\n", "\r\n"), new UTF8Encoding(false));
                        manifest[t.Key] = defHash; created++;
                        continue;
                    }
                    string fileHash = Hash(File.ReadAllText(path, Encoding.UTF8));
                    manifest.TryGetValue(t.Key, out var writtenHash);
                    if (fileHash == defHash) { manifest[t.Key] = defHash; continue; }
                    if (writtenHash != null && fileHash == writtenHash)
                    {
                        // untouched since we wrote it, but the default changed: update it
                        File.WriteAllText(path, t.Default.Replace("\n", "\r\n"), new UTF8Encoding(false));
                        manifest[t.Key] = defHash; updated++;
                    }
                    else custom++;
                }
                File.WriteAllText(manifestPath, JsonConvert.SerializeObject(manifest, Formatting.Indented));

                var readme = Path.Combine(dir, "README.txt");
                try { var old = Path.Combine(dir, "LEEME.txt"); if (File.Exists(old)) File.Delete(old); } catch { }
                if (!File.Exists(readme))
                    File.WriteAllText(readme,
                        L.T("DAI_089c5db1", "Plantillas de instrucciones de Diplomacy AI para ESTA campaña.\r\n\r\n") +
                        L.T("DAI_33265d9a", "Cada archivo es un trozo de lo que se le manda a la IA. Puedes editarlos con el juego abierto: se releen solos.\r\n") +
                        L.T("DAI_13527f3f", "Lo que va entre llaves, como {npc_name} o {language}, lo rellena el mod: no lo traduzcas ni lo borres.\r\n") +
                        L.T("DAI_3f0d143a", "Escríbelos en inglés (los modelos lo siguen mejor); los NPC contestan en el idioma de los ajustes.\r\n\r\n") +
                        L.T("DAI_b1624bd9", "Para volver al texto de fábrica de un archivo: bórralo (o déjalo vacío) y carga la partida.\r\n") +
                        L.T("DAI_2bf0193d", "Los archivos que no hayas tocado se actualizan solos cuando una versión nueva del mod mejora el texto.\r\n") +
                        L.T("DAI_94c21a0a", "Los que hayas editado no se tocan nunca.\r\n"), new UTF8Encoding(false));

                _campaignDir = dir;
                Log.Info($"Templates: {all.Count} in {dir} ({created} created, {updated} updated, {custom} edited by you)");
            }
            catch (Exception ex) { Log.Error("Could not prepare the templates folder", ex); _campaignDir = null; }
        }
    }
}
