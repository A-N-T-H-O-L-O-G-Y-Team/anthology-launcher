using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Anthology.Mo2.Core;

/// <summary>Read-only names from the installed game, not a fixed vanilla faction list.</summary>
public sealed class RelayGameNames
{
    private readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _levels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _legacyLevels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _factions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stalker"]="Одиночки", ["bandit"]="Бандиты", ["csky"]="Чистое небо", ["dolg"]="Долг",
        ["ecolog"]="Учёные", ["freedom"]="Свобода", ["killer"]="Наёмники", ["army"]="Военные",
        ["monolith"]="Монолит", ["renegade"]="Ренегаты", ["zombied"]="Зомбированные"
    };
    public RelayGameNames() { foreach (var code in Defaults.Keys) _factions.Add("actor_"+code); }
    public IReadOnlyList<string> Factions => _factions.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public int LevelCount => _levels.Count;
    public int StringCount => _strings.Count;
    public IReadOnlyList<string> UnresolvedLevels => _levels.Where(p => !_strings.ContainsKey(p.Value) && !_strings.ContainsKey(p.Key) && !_legacyLevels.ContainsKey(p.Key)).Select(p=>p.Key).ToArray();
    public List<string> Warnings { get; } = [];

    public static string NormalizeFaction(string? value)
    {
        var code = (value ?? "").Trim().ToLowerInvariant();
        return Regex.IsMatch(code, @"\Aactor_[a-z][a-z0-9_]{0,39}\z", RegexOptions.CultureInvariant) ? code : "actor_stalker";
    }

    public string Faction(string? value)
    {
        if (value == "system") return "Система";
        var code = NormalizeFaction(value)[6..];
        foreach (var key in new[] { code, "actor_"+code, "community_"+code, "st_faction_"+code })
            if (_strings.TryGetValue(key, out var label) && !label.Equals(key,StringComparison.OrdinalIgnoreCase)) return label;
        if (_strings.TryGetValue("faction-name-"+code,out var name)) return name;
        return Defaults.GetValueOrDefault(code) ?? Humanize(code);
    }

    public string Level(string value)
    {
        var caption = _levels.GetValueOrDefault(value) ?? value;
        return _strings.GetValueOrDefault(caption) ?? _strings.GetValueOrDefault(value)
            ?? _legacyLevels.GetValueOrDefault(value) ?? Humanize(value);
    }

    public string Death(string name, string level, string classId, string section)
    {
        var cause = _sections.GetValueOrDefault(section) ?? _classes.GetValueOrDefault(classId) ?? "не установлена";
        return $"Игрок: {name}. Локация: {Level(level).TrimEnd('.')}. Причина гибели: {cause.TrimEnd('.')}.";
    }
    public bool IsLevelCode(string value) => _levels.ContainsKey(value) || _legacyLevels.ContainsKey(value);
    public string IncomingDeath(string name, string body)
    {
        var parts=body.Split('/',3);
        return parts.Length==3 && IsLevelCode(parts[0]) ? Death(name,parts[0],parts[1],parts[2]) : body;
    }

    public static RelayGameNames Load(string gameRoot)
    {
        var result = new RelayGameNames();
        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var database = Path.Combine(gameRoot, "db", "configs");
        if (Directory.Exists(database))
            foreach (var path in Directory.EnumerateFiles(database, "*").Where(p => Regex.IsMatch(Path.GetFileName(p), @"^configs.*\.(?:xdb|db)\d*$", RegexOptions.IgnoreCase))
                         .OrderBy(p => Path.GetFileName(p).StartsWith("configs.xdb",StringComparison.OrdinalIgnoreCase) ? 0 : Path.GetFileName(p).Contains("anthology",StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                         .ThenBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var reader = new XRayDatabaseReader(path);
                    foreach (var entry in reader.Entries.Where(e => Wanted(e.Name)))
                        if (entry.Size <= 8*1024*1024) assets[entry.Name.Replace('\\','/')] = reader.Read(entry);
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
                { result.Warnings.Add(Path.GetFileName(path)+": "+e.GetType().Name); }
            }
        var loose = Path.Combine(gameRoot,"gamedata","configs");
        if (Directory.Exists(loose))
        {
            foreach(var relative in new[]{"game_levels.ltx","creatures/game_relations.ltx"})
            {
                var path=Path.Combine(loose,relative);
                if(File.Exists(path)) ReadLoose(path,"configs/"+relative);
            }
            foreach(var lang in new[]{"eng","rus"})
            {
                var textRoot=Path.Combine(loose,"text",lang);
                if(Directory.Exists(textRoot)) foreach(var path in Directory.EnumerateFiles(textRoot,"*.xml",SearchOption.AllDirectories))
                    ReadLoose(path,"configs/text/"+lang+"/"+Path.GetRelativePath(textRoot,path).Replace('\\','/'));
            }
        }
        void ReadLoose(string path,string key)
        {
            try { if(new FileInfo(path).Length<=8*1024*1024) assets[key]=File.ReadAllBytes(path); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { result.Warnings.Add(key+": "+e.GetType().Name); }
        }
        foreach(var (name,bytes) in assets.Where(p=>p.Key.EndsWith(".ltx",StringComparison.OrdinalIgnoreCase))) result.ReadConfig(name,Decode(bytes));
        foreach(var lang in new[]{"eng","rus"})
            foreach(var (name,bytes) in assets.Where(p=>p.Key.StartsWith("configs/text/"+lang+"/",StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase))
                try { result.ReadStrings(Decode(bytes)); }
                catch(RegexMatchTimeoutException) { result.Warnings.Add(name+": parse-timeout"); }
        result.ReadLegacy(Path.Combine(gameRoot,"res","death_levels.xml"), result._legacyLevels);
        result.ReadLegacy(Path.Combine(gameRoot,"res","death_classes.xml"), result._classes);
        result.ReadLegacy(Path.Combine(gameRoot,"res","death_sections.xml"), result._sections);
        return result;
    }

    private static bool Wanted(string name)
    {
        name=name.Replace('\\','/');
        return name.Equals("configs/game_levels.ltx",StringComparison.OrdinalIgnoreCase)
            || name.Equals("configs/creatures/game_relations.ltx",StringComparison.OrdinalIgnoreCase)
            || ((name.StartsWith("configs/text/eng/",StringComparison.OrdinalIgnoreCase)||name.StartsWith("configs/text/rus/",StringComparison.OrdinalIgnoreCase))&&name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase));
    }
    private void ReadConfig(string name,string text)
    {
        text=Regex.Replace(text,@";[^\r\n]*","");
        if(name.EndsWith("game_relations.ltx",StringComparison.OrdinalIgnoreCase))
        {
            var list=Regex.Match(text,@"(?m)^\s*communities\s*=([^\r\n]*)");
            foreach(Match match in Regex.Matches(list.Groups[1].Value,@"\bactor_[a-z][a-z0-9_]*\b")) _factions.Add(NormalizeFaction(match.Value));
        }
        else
        {
            foreach(var section in Regex.Split(text,@"(?m)^\s*\[[^\]]+\]"))
            {
                var code=Regex.Match(section,@"(?m)^\s*name\s*=\s*([^\s\r\n]+)").Groups[1].Value.Trim('"');
                var caption=Regex.Match(section,@"(?m)^\s*caption\s*=\s*([^\r\n]+)").Groups[1].Value.Trim().Trim('"');
                if(code.Length>0) _levels[code]=caption.Length>0?caption:code;
            }
        }
    }
    private void ReadStrings(string text)
    {
        // XRay tables can contain XML-invalid divider comments. Only extract
        // string/text records; never resolve external entities or execute content.
        foreach(Match m in Regex.Matches(text,"<string\\s+id\\s*=\\s*\"(?<id>[^\"]+)\"[^>]*>\\s*<text[^>]*>(?<value>.*?)</text>\\s*</string>",RegexOptions.Singleline,TimeSpan.FromSeconds(2)))
        {
            var id=m.Groups["id"].Value;
            // SGM supplies some faction names only in its faction-information
            // dialogue, rather than as standalone community string IDs.
            if(id.StartsWith("zat_shram_informator_about_zone_about_groups_type_",StringComparison.OrdinalIgnoreCase))
                foreach(var faction in _factions)
                    if(id.EndsWith("_"+faction[6..]+"_name",StringComparison.OrdinalIgnoreCase))
                    {
                        var quoted=Regex.Match(WebUtility.HtmlDecode(m.Groups["value"].Value),"[\"«](?<name>[^\"»]+)[\"»]");
                        if(quoted.Success) _strings["faction-name-"+faction[6..]]=quoted.Groups["name"].Value.Trim();
                    }
            if(_levels.ContainsKey(id)||_levels.ContainsValue(id)||_factions.Contains(id)||_factions.Contains("actor_"+id)
                ||_factions.Any(f=>id=="community_"+f[6..]||id=="st_faction_"+f[6..]))
            {
                var value=WebUtility.HtmlDecode(Regex.Replace(m.Groups["value"].Value,"<[^>]+>","")).Trim();
                if(value.Length>0 && value.Length<200) _strings[id]=value;
            }
        }
    }
    private void ReadLegacy(string path,Dictionary<string,string> target)
    {
        if(!File.Exists(path))return;
        try
        {
            using var reader=XmlReader.Create(path,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8*1024*1024});
            var root=XDocument.Load(reader).Root;
            foreach(var lang in new[]{"eng","rus"})
            {
                var entries=root?.Element(lang)?.Elements().ToDictionary(e=>e.Name.LocalName,StringComparer.OrdinalIgnoreCase);
                if(entries is null)continue;
                foreach(var (id,element) in entries)
                {
                    var current=element;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while(current.Attribute("clone") is { } clone && seen.Add(clone.Value) && entries.TryGetValue(clone.Value,out var other)) current=other;
                    var value=current.Element("string")?.Value.Trim();
                    if(!string.IsNullOrWhiteSpace(value))target[id]=value;
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or XmlException or ArgumentException) { Warnings.Add(Path.GetFileName(path)+": "+e.GetType().Name); }
    }
    private static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF'); }
        catch(DecoderFallbackException) { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(1251).GetString(bytes); }
    }
    private static string Humanize(string value) => value.Replace('_',' ').Trim();
}
