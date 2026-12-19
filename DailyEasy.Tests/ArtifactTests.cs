using Xunit;

namespace DailyEasy.Tests;

public class ArtifactTests
{
    static readonly ArtifactCatalog Catalog=new(new()
    {
        ["山脊守望"]=["千岩牢固","苍白之火"],
        ["芬德尼尔之顶"]=["冰风迷途的勇士","沉沦之心"],
        ["椛染之庭"]=["绝缘之旗印","追忆之注连"],
        ["罪祸的终末"]=["逐影猎人","黄金剧团"],
        ["无妄引咎密宫"]=["炽烈的炎之魔女","渡过烈火的贤人"]
    });

    [Theory]
    [InlineData("把原神每日任务的圣遗物遗迹改成千岩套","千岩牢固")]
    [InlineData("以后日常换成千岩那个本吧","千岩牢固")]
    [InlineData("帮我把原神的自动秘境从绝缘套改成「千岩牢固」！","千岩牢固")]
    [InlineData("刷千岩四件套","千岩牢固")]
    [InlineData("日常改刷 4 千岩","千岩牢固")]
    [InlineData("把刷本切换到 山脊守望","山脊守望")]
    [InlineData("原神，刷魔女套","炽烈的炎之魔女")]
    [InlineData("冰套","冰风迷途的勇士")]
    [InlineData("改成剧团套装","黄金剧团")]
    [InlineData("给我把原神日常换成猎人本","逐影猎人")]
    [InlineData("刷追忆套","追忆之注连")]
    public void RecognizesRequests(string text,string expected) => Assert.Equal(expected,Catalog.Resolve(text).target);

    [Theory]
    [InlineData("千岩套在哪里刷")]
    [InlineData("不要刷千岩套")]
    [InlineData("给冰神刷圣遗物")]
    [InlineData("不刷千岩了")]
    [InlineData("刷千岩套和追忆套")]
    [InlineData("改成千岩套，顺便关闭邮件")]
    [InlineData("帮我分析下千岩套适合谁")]
    [InlineData("绝区零改成千岩套")]
    public void NeverShortcutsAmbiguousOrOtherIntents(string text) => Assert.Null(Catalog.Resolve(text).target);

    [Fact]
    public void UsesOnlyUniqueLocalEvidence()
    {
        var reply=new AiReply("建议",[],Artifact:"山脊守望");
        Assert.Equal("千岩牢固",SettingsAi.ValidateTarget(reply,"就千岩套好了",null,Catalog).Artifact);
        Assert.Null(SettingsAi.ValidateTarget(reply,"不要刷千岩套",null,Catalog).Artifact);
        Assert.Equal("千岩牢固",Catalog.Resolve("那就刷它",[new(true,"千岩套在哪刷？")]).target);
        Assert.Null(Catalog.Resolve("那就刷它",[new(true,"对比千岩和追忆")]).target);
        Assert.Null(new ArtifactCatalog(new(){["甲"]=["千岩之甲"],["乙"]=["千岩之乙"]}).Canonical("千岩套"));
        Assert.Null(new ArtifactCatalog(new()).Canonical("千岩套"));
        var inferred=reply with {Intent="explicit",Phrase="千言那套",Artifact="千岩牢固"};
        Assert.Equal("千岩牢固",SettingsAi.ValidateTarget(inferred,"给我整千言那套",null,Catalog).Artifact);
        Assert.Null(SettingsAi.ValidateTarget(inferred,"给冰神刷圣遗物",null,Catalog).Artifact);
        Assert.Null(SettingsAi.ValidateTarget(inferred with {Artifact="不存在"}, "给我整千言那套",null,Catalog).Artifact);
    }
}
