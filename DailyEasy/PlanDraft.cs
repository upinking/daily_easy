using System.Globalization;

namespace DailyEasy;

internal sealed record PlanDraft(DailyPlan Original,DailyPlan Proposed,string Changes)
{
    internal static PlanDraft Prepare(DailyPlan plan,AiChange[] changes)
    {
        var next=plan;
        var lines=new List<string>();
        var seen=new HashSet<string>();
        static string State(bool b)=>b ? "开启" : "关闭";
        static string Games(Game[] games)=>string.Join("、",games.Select(g=>g.Title()));
        void Diff(string label,string before,string after)
        {
            if (before!=after) lines.Add($"{label}    {before} → {after}");
        }

        foreach(var change in changes)
        {
            if (!seen.Add(change.Id)) throw new InvalidDataException("计划项重复，未保存。");
            var value=change.Value;
            bool Flag()=>value switch { "true"=>true,"false"=>false,_=>throw new InvalidDataException("计划开关值无效。") };
            next=change.Id switch
            {
                "enabled"=>next with {Enabled=Flag()},
                "atLogin"=>next with {AtLogin=Flag()},
                "remind"=>next with {Remind=Flag()},
                "powerOff"=>next with {PowerOff=Flag()},
                "time" when TimeOnly.TryParseExact(value,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
                    =>next with {Time=time},
                "games"=>next with { Games=value.Split(',',StringSplitOptions.TrimEntries).Select(id=>id switch
                {
                    "GI"=>Game.Genshin,"END"=>Game.Endfield,"ZZZ"=>Game.Zenless,
                    _=>throw new InvalidDataException("计划游戏不明确，请指定原神、终末地或绝区零。")
                }).ToArray() },
                _=>throw new InvalidDataException("不支持此计划选项或时间格式，请使用 24 小时制 HH:mm。")
            };
        }
        next.Validate();
        Diff("每天执行",State(plan.Enabled),State(next.Enabled));
        Diff("本机时间",plan.Time.ToString("HH:mm"),next.Time.ToString("HH:mm"));
        Diff("计划游戏",Games(plan.Games),Games(next.Games));
        Diff("错过提醒",State(plan.Remind),State(next.Remind));
        Diff("登录后启动",State(plan.AtLogin),State(next.AtLogin));
        Diff("计划全部成功后关机",State(plan.PowerOff),State(next.PowerOff));
        return new(plan,next,string.Join("\n",lines));
    }
}
