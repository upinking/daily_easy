using System.IO;
using Xunit;

namespace DailyEasy.Tests;

public class AssistantGuideTests
{
    [Fact]
    public void PlanPreviewPreservesUnmentionedOptions()
    {
        var current=new DailyPlan { PowerOff=true, AtLogin=true };
        var draft=PlanDraft.Prepare(current,[new("games","GI,ZZZ"),new("enabled","true"),new("time","06:30")]);
        Assert.Equal(3,current.Games.Length);
        Assert.Equal(new[]{Game.Genshin,Game.Zenless},draft.Proposed.Games);
        Assert.True(draft.Proposed.AtLogin && draft.Proposed.PowerOff && draft.Proposed.Enabled);
        Assert.Contains("06:30",draft.Changes);
        Assert.Throws<InvalidDataException>(()=>PlanDraft.Prepare(current,[new("enabled","true"),new("enabled","false")]));
    }

    [Theory]
    [InlineData("time","24:01")]
    [InlineData("games","GI,GI")]
    [InlineData("games","")]
    [InlineData("powerOff","1")]
    [InlineData("bios","true")]
    public void PlanRejectsInvalidValues(string id,string value) =>
        Assert.Throws<InvalidDataException>(()=>PlanDraft.Prepare(new(),[new(id,value)]));

    [Fact]
    public void LoginEvidenceMustMatchRunAndKnownPath()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var game=new GameSettings(Game.Zenless,Path.Combine(dir.FullName,"test.exe"),"");
            var path=Path.Combine(dir.CreateSubdirectory(".log").FullName,"log.txt");
            var start=new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(13));
            var log=path+"."+start.ToString("yyyy-MM-dd");
            File.WriteAllText(log,"[13:00:05.123] 指令[ 一条龙 ] 执行失败 返回状态 未配置账号密码 secret");
            File.SetLastWriteTime(log,start.LocalDateTime.AddMinutes(3));
            var item=new RunItem(Game.Zenless,"secret",start,start.AddMinutes(1),new(Outcome.Failed,"secret",path));
            Assert.Contains("登录",AssistantGuide.Reason(item,game));
            Assert.DoesNotContain("登录",AssistantGuide.Reason(item with {Start=start.AddSeconds(10)},game));
            Assert.DoesNotContain("登录",AssistantGuide.Reason(item with {Result=new(Outcome.Failed,"secret")},game));
            var facts=AssistantGuide.Snapshot([game],new(),[new(start,[item])],null);
            Assert.Contains("登录状态",facts);
            Assert.DoesNotContain("secret",facts);
            Assert.DoesNotContain(dir.FullName,facts);
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public void ReportsSeparateLastRunFromFailure()
    {
        var now=DateTimeOffset.Now;
        var item=new RunItem(Game.Endfield,"profile",now,now,new(Outcome.Failed,"启动任务失败"));
        Batch[] runs=[new(now,[item with {Result=new(Outcome.Success,"")}]),new(now,[item])];
        Assert.Contains("成功",AssistantGuide.Report(runs,[]));
        Assert.Contains("预任务",AssistantGuide.Report(runs,[],Game.Endfield,true));
        Assert.Contains("还没有",AssistantGuide.Report(runs,[],Game.Genshin));
        Assert.Contains("密钥",AssistantGuide.ApiError(401));
        Assert.Contains("频率",AssistantGuide.ApiError(429));
    }
}
