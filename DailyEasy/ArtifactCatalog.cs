using System.Text;
using System.Text.RegularExpressions;

namespace DailyEasy;

// Aliases name sets, never dungeons. Installed BetterGI data is authoritative for drops.
internal sealed class ArtifactCatalog
{
    static readonly Dictionary<string,string> Aliases = new()
    {
        ["翠绿之影"]="风套 翠绿", ["被怜爱的少女"]="少女套 少女",
        ["如雷的盛怒"]="如雷", ["平息鸣雷的尊者"]="平雷",
        ["渡过烈火的贤人"]="渡火", ["炽烈的炎之魔女"]="火套 魔女 火魔女",
        ["悠古的磐岩"]="磐岩 岩套", ["逆飞的流星"]="逆飞 流星套",
        ["昔日宗室之仪"]="宗室", ["染血的骑士道"]="染血 骑士套",
        ["冰风迷途的勇士"]="冰套 冰风", ["沉沦之心"]="沉沦 水套",
        ["千岩牢固"]="千岩", ["苍白之火"]="苍白",
        ["绝缘之旗印"]="绝缘", ["追忆之注连"]="追忆",
        ["华馆梦醒形骸记"]="华馆", ["海染砗磲"]="海染",
        ["深林的记忆"]="草套 深林 森林套", ["饰金之梦"]="饰金",
        ["来歆余响"]="余响", ["辰砂往生录"]="辰砂",
        ["乐园遗落之花"]="乐园", ["沙上楼阁史话"]="楼阁",
        ["水仙之梦"]="水仙", ["花海甘露之光"]="花海",
        ["逐影猎人"]="猎人 逐影", ["黄金剧团"]="剧团 黄金剧团",
        ["回声之林夜话"]="回声套 夜话", ["昔时之歌"]="昔时",
        ["未竟的遐思"]="遐思 燃烧套", ["谐律异想断章"]="谐律 断章 生命之契套",
        ["烬城勇者绘卷"]="绘卷 烬城", ["黑曜秘典"]="黑曜 黑耀套",
        ["深廊终曲"]="深廊 终曲", ["长夜之誓"]="长夜",
        ["穹境示现之夜"]="穹境", ["纺月的夜歌"]="纺月",
        ["晨星与月的晓歌"]="晨星 晓歌", ["风起之日"]="风起",
        ["天之美赐"]="美赐", ["影中沉凝的幻灭"]="幻灭",
        ["血红之证"]="血红", ["炉火融炼之心"]="炉火"
    };

    readonly Dictionary<string,HashSet<string>> index = new();
    readonly HashSet<string> names = [];
    internal Dictionary<string,string[]> Domains { get; }
    internal Dictionary<string,string> Nicknames => Aliases.Where(pair=>names.Contains(pair.Key)).ToDictionary();

    internal static bool RefusesChange(string text) =>
        Regex.IsMatch(text,@"先别|暂不|不要改|别改|不想改|不用改|不用刷|禁止|不许|只问|仅咨询|不修改|取消修改") ||
        (Regex.IsMatch(text,@"不要刷|不刷|别刷|停止刷|不想刷") && !Regex.IsMatch(text,@"换成|改成|换为|改为|改刷|换刷"));

    internal static bool RequiresBuildEvidence(string question,string phrase) =>
        Regex.IsMatch(phrase,@"冰神|火神|水神|风神|雷神|草神|岩神|角色|流派|配装|适合|推荐") ||
        Regex.IsMatch(question,@"适合谁|给.+刷(?:点|一套)?圣遗物|推荐.*套装|配装推荐|的圣遗物(?:套装)?[。！!]?$") &&
        !Regex.IsMatch(question,@"改成|换成|改为|换为|改刷|换刷");

    internal static ArtifactCatalog Load(string directory)
    {
        var map=Path.Combine(directory,"GameTask","AutoTrackPath","Assets","tp.json");
        var domains=new Dictionary<string,string[]>();
        if (File.Exists(map))
            foreach (var point in Tools.Read(map).ArrayOf("data").SelectMany(m=>m.ArrayOf("points")))
                if (point.Field("type")=="BlessDomain" && point.Field("name") is {Length:>0} name)
                    domains[name]=point.ArrayOf("rewards").Select(r=>r.ToString()).Where(r=>r.Length>0).Distinct().ToArray();
        return new(domains);
    }

    internal ArtifactCatalog(Dictionary<string,string[]> domains)
    {
        Domains=domains;
        foreach (var (domain,sets) in domains)
        {
            names.Add(domain);
            Add(domain,domain);
            foreach (var set in sets)
            {
                names.Add(set);
                Add(set,set);
                if (set.Length>=2) Add(set[..2]+"套",set);
                if (Aliases.TryGetValue(set,out var aliases))
                    foreach (var alias in aliases.Split(' ')) Add(alias,set);
            }
        }
    }

    void Add(string alias,string name)
    {
        if (!index.TryGetValue(alias,out var values)) index[alias]=values=[];
        values.Add(name);
    }

    static string Clean(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormKC),
        @"[\s「」『』【】《》“”""'‘’]+","").TrimEnd('。','!','，',',','.');

    internal string? Canonical(string text)
    {
        var key=Clean(text).Replace("套装","套").Replace("那一个","").Replace("那个","").Replace("这个","");
        if (names.Contains(key)) return key;
        key=Regex.Replace(key,@"^(?:[24二两四]件套?|[24])|(?:圣遗物|套装|[24二两四]件套|副本|秘境|遗迹)$","");
        if (!index.TryGetValue(key,out var found))
        {
            if (key.EndsWith('本')) key=key[..^1];
            if (!index.TryGetValue(key,out found) && key.EndsWith('套')) index.TryGetValue(key[..^1],out found);
        }
        return found?.Count==1 ? found.Single() : null;
    }

    internal string? Mentioned(string request)
    {
        var text=Clean(request);
        var matches=index.Where(p=>p.Key.Length>=2 && text.Contains(p.Key))
            .SelectMany(p=>p.Value).Distinct().Take(2).ToArray();
        return matches.Length==1 ? matches[0] : null;
    }

    static readonly Regex Action = new(@"改成|改为|换成|换为|切换到|调整为|调整成|设置为|设置成|设为|设成|改刷|换刷|刷取|刷|切到|就选|改到|换到|换个|换|改",RegexOptions.Compiled);
    internal static bool NonCommand(string text) => Regex.IsMatch(text,
        @"[?？]|不要|不用|不想|不刷|别刷|别改|先别|取消|禁止|关闭|禁用|停止|如何|怎么|哪里|在哪|什么|推荐|适合|哪个好|是否|可以吗|吗[。！!]?$|为什么|如果|假如|解释|对比|比较|告诉我|查一下|查询|搜索|攻略|翻译");

    internal (string? target,string? clarification) Resolve(string request,IReadOnlyList<ChatTurn>? history=null)
    {
        var text=Clean(request);
        if (text.Length==0 || NonCommand(text) || RefusesChange(text) ||
            Regex.IsMatch(text,@"绝区零|终末地|咖啡|树脂|邮件|体力|同时|顺便|然后|并且|并开启|并关闭|分解|强化|锁定|保留|配队|穿上|装备给|给.+装备")) return default;
        var match=Action.Matches(text);
        var goal=match.Count==0 ? text : text[(match[^1].Index+match[^1].Length)..];
        goal=Regex.Replace(goal,@"^(?:一下|为|成|原神|圣遗物|秘境|副本|遗迹|的|去|个|一套|到|[:：])+|(?:吧|谢谢|就行|就好|即可|了|这个副本|的副本|的秘境|的圣遗物)+$","");
        if (Regex.IsMatch(text,@"或者|还是|以及|、|和|或|与|/|再刷|并刷") && !names.Contains(goal) &&
            (Canonical(goal)==null || Regex.IsMatch(text,@"再刷|并刷|或者刷|和刷")))
        {
            if (match.Count>0 && index.Keys.Any(k=>k.Length>=2 && text.Contains(k)))
                return (null,"请一次指定一个刷本目标，例如「改成千岩套」。");
            return default;
        }
        if (goal is "这个" or "那个" or "它" or "这套" or "那套" or "上面那个" or "刚才那个")
        {
            if (match.Count==0 || history==null) return default;
            var last=history.LastOrDefault(t=>t.IsUser)?.Text;
            if (last==null || RefusesChange(last)) return default;
            var targetInHistory=Mentioned(last);
            if (targetInHistory!=null && history.LastOrDefault() is {IsUser:false} answer &&
                Mentioned(answer.Text) is { } alternate && alternate!=targetInHistory) return default;
            return (targetInHistory,null);
        }
        var target=Canonical(goal);
        if (target!=null && (match.Count>0 || names.Contains(goal) || goal.EndsWith('套') || goal.EndsWith('本') ||
            Regex.IsMatch(goal,@"千岩|绝缘|追忆|魔女|逐影|海染|黑曜|饰金|宗室|如雷|平雷|华馆|辰砂|深林|绘卷")))
            return (target,null);
        if (match.Count>0 && index.TryGetValue(goal,out var choices) && choices.Count>1)
            return (null,"这个简称可能指 "+string.Join("、",choices)+"，请指定其中一个。");
        return default;
    }
}
