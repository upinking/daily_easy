using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using YamlDotNet.RepresentationModel;

namespace DailyEasy;

internal sealed record AiChange(string Id, string Value);
internal sealed record AiReply(string Summary, AiChange[] Changes, string? Search = null, string? Artifact = null, string? Intent = null, string? Phrase = null);
internal sealed record OptionView(string Id, string Label, string Value, string Allowed);

internal sealed class ToolEdits
{
    readonly Dictionary<string, byte[]> originals = [];
    readonly Dictionary<string, Func<string>> render = [];
    readonly Dictionary<string, Action<string>> setters = [];
    readonly List<OptionView> options = [];
    readonly HashSet<string> tasks = [];
    readonly GameSettings game;
    static readonly UTF8Encoding Utf = new(false, true);
    internal IReadOnlyList<OptionView> Options => options;
    internal GameSettings GameConfig => game;
    readonly Dictionary<string, byte[]> pending = [];

    internal ToolEdits(GameSettings settings, Profile profile)
    {
        game = settings;
        switch (game.Game)
        {
            case Game.Genshin:
                if (!profile.Classic || profile.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("原神当前支持经典一条龙配置，请先选择经典方案。");
                Better(Path.Combine(game.Directory,"User","OneDragon",profile.Name+".json"));
                break;
            case Game.Endfield:
                Maa(Path.Combine(game.Directory,"config","mxu-MaaEnd.json"),profile.Id);
                break;
            default:
                if (!int.TryParse(profile.Id,out var id) || id <= 0) throw new InvalidDataException("一条龙实例无效");
                Dragon(Path.Combine(Tools.InstancePath(game.Directory,id.ToString()),"one_dragon"));
                break;
        }
        if (tasks.Count == 0) throw new InvalidDataException("该版本的任务格式暂不支持。");
    }

    string Read(string path)
    {
        var data = originals[path] = File.ReadAllBytes(path);
        return Utf.GetString(data).TrimStart('\uFEFF');
    }

    JsonObject Json(string path)
    {
        var root = JsonNode.Parse(Read(path),documentOptions:new() { MaxDepth = 256 })!.AsObject();
        render[path] = () => root.ToJsonString(new JsonSerializerOptions
            { WriteIndented = true, MaxDepth = 256, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return root;
    }

    void Add(string label, string current, Action<string> write, bool task = false, int max = 0)
    {
        var key = "s"+options.Count;
        if (task) tasks.Add(key);
        options.Add(new(key,label,current,max == 0 ? "true/false" : $"0..{max}"));
        setters[key] = value =>
        {
            if (max == 0 ? value is not ("true" or "false") : !int.TryParse(value,out var i) || i < 0 || i > max || i.ToString() != value)
                throw new InvalidDataException($"不允许的值 · {label}");
            write(value);
        };
    }

    internal ArtifactCatalog Catalog { get; private set; } = new(new());
    internal Dictionary<string,string[]> Domains => Catalog.Domains;
    internal string? Target { get; private set; }
    internal string? CurrentDomain { get; private set; }
    internal bool HasChanges => pending.Count > 0;
    Action<string>? setDomain;

    void Better(string path)
    {
        var root = Json(path);
        if (root["DomainName"] is JsonValue domain)
        {
            CurrentDomain = domain.GetValue<string>();
            setDomain = name => root["DomainName"] = name;
            Catalog = ArtifactCatalog.Load(game.Directory);
        }
        var flags = root["TaskEnabledList"]!.AsObject();
        foreach (var item in root["TaskOrder"]!.AsArray())
        {
            var id = item!.ToString();
            var label = root["TaskDefinitions"]![id]!.ToString();
            Add(label,flags[id]!.ToJsonString(),v=>flags[id]=bool.Parse(v),true);
        }
        foreach (var (key,label,max) in new (string,string,int)[]
        {
            ("MinResinToKeep","合成后保留原粹树脂",200), ("WeeklyDomainEnabled","每周秘境配置",0),
            ("AutoBossRunCount","首领挑战次数",99), ("LeyLineRunCount","地脉次数",99),
            ("LeyLineResinExhaustionMode","地脉耗尽树脂模式",0), ("LeyLineOneDragonMode","地脉一条龙模式",0)
        })
        {
            if (root[key] is not JsonValue val) continue;
            Add(label,val.ToJsonString(),v=>root[key]=JsonNode.Parse(v),max:max);
        }
    }

    void Maa(string path, string id)
    {
        var root = Json(path);
        var profile = root["instances"]!.AsArray().Single(r=>r!["id"]!.ToString()==id)!;
        var lang = Path.Combine(game.Directory,"locales","interface","zh_cn.json");
        var labels = File.Exists(lang) ? Tools.Read(lang) : default;
        string Label(string k,string fallback) => labels.Field(k) is {Length:>0} label ? label : fallback;
        foreach (var row in profile["tasks"]!.AsArray())
        {
            var name = row!["taskName"]!.ToString();
            if (name.StartsWith("__") || name is "CloseGamePC" or "AccountSwitch") continue;
            var label = Label($"task.{name}.label",name);
            var flags = row["enabledByController"] as JsonObject;
            var active = flags?["Win32-Front"] ?? row["enabled"];
            if (active == null) continue;
            Add(label,active.ToJsonString(),v=>
            {
                row["enabled"]=bool.Parse(v);
                if (flags != null) flags["Win32-Front"]=bool.Parse(v);
            },true);
            if (row["optionValues"] is not JsonObject opts) continue;
            foreach (var (key,option) in opts)
                if (option?["type"]?.ToString()=="switch" && option["value"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                    Add(label+" · "+Label($"option.{key}.label",key),option["value"]!.ToJsonString(),v=>option["value"]=bool.Parse(v));
        }
    }

    void Dragon(string dir)
    {
        foreach (var file in new[] {"_group.yml","charge_plan.yml"})
        {
            var path = Path.Combine(dir,file);
            if (file=="charge_plan.yml" && !File.Exists(path)) continue;
            var source = Read(path);
            var yaml = new YamlStream();
            yaml.Load(new StringReader(source));
            var root = (YamlMappingNode)yaml.Documents[0].RootNode;
            var replacements = new Dictionary<int,(int length,string value)>();
            render[path] = () => replacements.OrderByDescending(r=>r.Key).Aggregate(source,
                (s,r)=>s.Remove(r.Key,r.Value.length).Insert(r.Key,r.Value.value));
            void Scalar(YamlMappingNode obj,string key,string title,bool task=false,int max=0)
            {
                if (!obj.Children.TryGetValue(key,out var n) || n is not YamlScalarNode node) return;
                var index = (int)node.Start.Index;
                int length = (int)node.End.Index - index;
                if (source.Substring(index,length) != node.Value) return;
                Add(title,node.Value!,v=>replacements[index]=(length,v),task,max);
            }
            if (file=="_group.yml")
            {
                foreach(var app in root.Rows("app_list"))
                {
                    var id = app.Value("app_id");
                    Scalar(app,"enabled",id=="lost_void" ? "迷失之地" : Tools.DragonName(id),true);
                }
            }
            else
            {
                Scalar(root,"double_reward","体力 · 双倍奖励");
                Scalar(root,"loop","体力 · 循环计划");
                Scalar(root,"daily_reset_plan_times","体力 · 每日重置次数");
                int count = 0;
                foreach(var plan in root.Rows("plan_list"))
                    Scalar(plan,"plan_times",$"体力计划 {++count} · {plan.Value("mission_name")} 次数",max:99);
            }
        }
    }

    internal string? ExactTarget(string request) => Catalog.Resolve(request).target;

    internal string Preview(AiChange[] changes, string? artifact=null)
    {
        if (string.IsNullOrWhiteSpace(artifact)) return PreviewOptions(changes);
        artifact=Catalog.Canonical(artifact) ?? throw new InvalidDataException("未找到唯一的本机刷本目标，请核对套装或秘境名。");
        var matches=Domains.Where(d=>d.Key==artifact || d.Value.Contains(artifact)).ToArray();
        if (matches.Length!=1 || setDomain==null)
            throw new InvalidDataException("无法在当前 BetterGI 地图中唯一匹配该套装或秘境，请检查名称。");
        var task=options.SingleOrDefault(o=>tasks.Contains(o.Id) && o.Label=="自动秘境")
            ?? throw new InvalidDataException("请先在 BetterGI 当前一条龙方案中添加自动秘境。");
        var weekly=options.SingleOrDefault(o=>o.Label=="每周秘境配置");
        var forced=new List<AiChange>{new(task.Id,"true")};
        if (weekly!=null) forced.Add(new(weekly.Id,"false"));
        if (changes.Any(c=>!forced.Contains(c)))
            throw new InvalidDataException("刷本与其他配置修改请分开提交，以免改变树脂或其他日常设置。");
        var (name,rewards)=matches.Single();
        setDomain(name);
        var detail=PreviewOptions(forced.ToArray(),name!=CurrentDomain);
        Target=name;
        return $"目标秘境    {CurrentDomain} → {name}\n掉落    {string.Join(" / ",rewards)}\n"+detail+
            "\n将沿用当前一条龙的其他任务和树脂设置。运行会消耗树脂，本次不自动关机。";
    }

    internal string PreviewOptions(AiChange[] changes, bool domainChanged=false)
    {
        if (changes.Length > options.Count || changes.DistinctBy(c=>c.Id).Count()!=changes.Length)
            throw new InvalidDataException("修改项重复或过多。");
        var result = new List<string>();
        var enabled = options.Where(o=>tasks.Contains(o.Id) && o.Value=="true").Select(o=>o.Id).ToHashSet();
        foreach(var c in changes)
        {
            var option = options.Find(o=>o.Id==c.Id) ?? throw new InvalidDataException("AI 返回了未开放的配置项。");
            if (option.Value==c.Value) continue;
            setters[c.Id](c.Value);
            if (tasks.Contains(c.Id))
            {
                if(c.Value=="true") enabled.Add(c.Id); else enabled.Remove(c.Id);
            }
            result.Add($"{option.Label}    {Show(option.Value)} → {Show(c.Value)}");
        }
        if (enabled.Count==0 && result.Count>0) throw new InvalidDataException("至少保留一项日常任务。");
        if (result.Count>0 || domainChanged)
            foreach(var (path,make) in render)
            {
                var body = make();
                if (body==Utf.GetString(originals[path]).TrimStart('\uFEFF')) continue;
                pending[path]=Utf.GetBytes((originals[path].AsSpan().StartsWith(Encoding.UTF8.Preamble) ? "\uFEFF" : "")+body);
            }
        return string.Join("\n",result);
        static string Show(string s)=>s switch { "true"=>"开启","false"=>"关闭",_=>s };
    }

    internal void CheckCurrent()
    {
        foreach (var (path,data) in originals)
            if (!File.ReadAllBytes(path).SequenceEqual(data)) throw new IOException("配置已变化，请重新生成。");
    }

    internal string Apply(string backupRoot)
    {
        if (pending.Count==0) throw new InvalidOperationException("没有待保存的修改。");
        var folder = Path.Combine(backupRoot,$"{game.Game}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        foreach (var path in pending.Keys)
        {
            if (!File.ReadAllBytes(path).SequenceEqual(originals[path])) throw new IOException("配置已变化，请重新生成。");
            File.WriteAllBytes(Path.Combine(folder,Path.GetFileName(path)),originals[path]);
        }
        var written = new List<string>();
        try
        {
            foreach(var (path,bytes) in pending)
            {
                Replace(path,originals[path],bytes);
                written.Add(path);
            }
            if (!Tools.Inspect(game).Ready) throw new InvalidDataException("写入后未通过日常检查，已尝试恢复备份。");
        }
        catch
        {
            foreach(var path in written) Replace(path,pending[path],originals[path]);
            throw;
        }
        return folder;
    }

    static void Replace(string file,byte[] expected,byte[] data)
    {
        var tmp = file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(tmp,data);
            if (!File.ReadAllBytes(file).SequenceEqual(expected)) throw new IOException("配置已变化，停止覆盖。");
            File.Replace(tmp,file,null);
        }
        finally { File.Delete(tmp); }
    }
}
