using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace DailyEasy.Tests;

public class HubTests
{
    internal static Task Serve(TcpListener listener,string key,CancellationToken token,string[] replies) =>
        Task.Run(async()=>
        {
          foreach (var content in replies)
          {
            using var client=await listener.AcceptTcpClientAsync(token);
            var stream=client.GetStream();
            using var reader=new StreamReader(stream);
            Assert.StartsWith("POST /v1/chat/completions ",(await reader.ReadLineAsync(token))!);
            var headers=new List<string>();
            while(await reader.ReadLineAsync(token) is {Length:>0} h) headers.Add(h);
            Assert.Contains("Authorization: Bearer "+key,headers);
            var length=int.Parse(headers.Single(h=>h.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
            var body=new char[length];
            Assert.Equal(length,await reader.ReadBlockAsync(body,token));
            Assert.Contains("messages",new string(body));
            var response=JsonSerializer.Serialize(new { choices=new[]{new {message=new {content}}}});
            var bytes=Encoding.UTF8.GetBytes(response);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"),token);
            await stream.WriteAsync(bytes,token);
          }
        });

    [Fact]
    public void ChatPayloadHasRecentTurnsAndCurrentQuestionOnce()
    {
        var account=AiAccount.Create("https://example.com","fake","");
        var turns=Enumerable.Range(0,16).Select(i=>new ChatTurn(i%2==0,i.ToString())).ToArray();
        var messages=JsonSerializer.SerializeToElement(SettingsAi.Payload(account,"rules","follow-up",false,turns)).GetProperty("messages");
        Assert.Equal(14,messages.GetArrayLength());
        Assert.Equal("4",messages[1].GetProperty("content").GetString());
        Assert.Equal("assistant",messages[12].GetProperty("role").GetString());
        Assert.Equal("follow-up",messages[13].GetProperty("content").GetString());
    }

    [Fact]
    public void SearchOnlyEnabledForOfficialFlashWhenAllowed()
    {
        var account=AiAccount.Create("https://api.deepseek.com/chat/completions","deepseek-flash","");
        var json=JsonSerializer.SerializeToElement(SettingsAi.Payload(account,"","",true));
        Assert.Equal("deepseek_web_search",json.GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.False(SettingsAi.Payload(account,"","",false).ContainsKey("tools"));
        Assert.False(SettingsAi.Payload(account with {Model="another"},"","",true).ContainsKey("tools"));
        Assert.False(SettingsAi.Payload(account with {Address="https://api.deepseek.com.example.org"},"","",true).ContainsKey("tools"));
        using var result=JsonDocument.Parse("""
        {"annotations":[{"url_citation":{"url":"https://example.org/item"}}],
        "server_tool_calls":[{"calls":[{"type":"deepseek_web_search","status":"completed",
        "sources":[{"url":"https://example.org/item","snippet":"冰风迷途的勇士"},{"url":"file:///invalid","snippet":"bad"}]}]}]}
        """);
        var (data,links)=SettingsAi.SearchResults(result.RootElement);
        Assert.Equal("https://example.org/item",links);
        Assert.Contains("冰风迷途的勇士",data);
        Assert.DoesNotContain("bad",data);
    }

    [Fact]
    public void AutomaticRoutingAndPresetEndpoints()
    {
        Assert.Equal(Game.Genshin,SettingsAi.Detect("给冰神刷圣遗物"));
        Assert.Equal(Game.Endfield,SettingsAi.Detect("关闭基建任务"));
        Assert.Equal(Game.Zenless,SettingsAi.Detect("开启喝咖啡"));
        Assert.Null(SettingsAi.Detect("领取邮件"));
        Assert.Throws<InvalidDataException>(()=>SettingsAi.Detect("原神和绝区零"));
        foreach (var provider in AiProvider.All[..^1])
        {
            Assert.Equal(provider,AiProvider.Match(provider.Address));
            Assert.EndsWith("/chat/completions",AiAccount.Create(provider.Address,provider.Model,"").Endpoint().AbsolutePath);
        }
    }

    [Fact]
    public void PackageMustHaveItsOwnSha256()
    {
        var asset="<li><a href=\"/MaaEnd/MaaEnd/releases/download/v3.5.0/MaaEnd-win-x86_64-v3.5.0.zip\">";
        var hash = new string('a',64);
        Assert.Equal(hash,ToolUpdates.ParsePackage("v3.5.0",asset+"sha256:"+hash).Digest);
        Assert.Throws<InvalidDataException>(()=>ToolUpdates.ParsePackage("v3.5.0",asset+"<li>sha256:"+hash));
        Assert.Throws<InvalidDataException>(()=>ToolUpdates.ParsePackage("../",asset));
    }

    [Fact]
    public async Task LocalChatRoundtripAndEncryptedKey()
    {
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token=limit.Token;
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            Assert.Throws<InvalidDataException>(()=>AiAccount.Create("http://example.org","test",""));
            var host="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port;
            var key="test-"+Guid.NewGuid().ToString("N");
            AiAccount.Save(temp.FullName,host,"fake-chat",key);
            Assert.DoesNotContain(key,File.ReadAllText(Path.Combine(temp.FullName,"assistant.json")));
            var account=AiAccount.Load(temp.FullName);
            Assert.Equal(key,account.Key());
            var server=Serve(listener,key,token,new[]{"""{"summary":"调整","changes":[{"id":"s0","value":"false"}]}""","周末可以去公园散步。","@settings GI","@settings GI",
                  "@inspect ZZZ","需核实登录。","@settings PLAN","""{"summary":"提前执行","changes":[{"id":"time","value":"06:15"}]}"""});
            var text=await SettingsAi.Chat(account,"规则","关闭邮件",token);
            var chat=await SettingsAi.Converse(account,"周末去哪","自动选择",[],false,token);
            Assert.Null(chat.target);
            Assert.Contains("公园",chat.answer);
            var routed=await SettingsAi.Converse(account,"关闭原神自动秘境","自动选择",[],false,token);
            Assert.Equal(Game.Genshin,routed.target);
            var plain=await SettingsAi.Converse(account,"关闭原神自动秘境","仅聊天",[],false,token);
            Assert.Null(plain.target);
            var calls=0;
            var diagnosis=await SettingsAi.Converse(account,"绝区零怎么了","自动选择",[],false,token,
                game=>{ Assert.Equal(Game.Zenless,game); calls++; return "登录未完成"; });
            Assert.Equal(1,calls);
            Assert.Null(diagnosis.target);
            Assert.Contains("核实",diagnosis.answer);
            var plan=await SettingsAi.Converse(account,"每天六点十五运行","自动选择",[],false,token);
            Assert.True(plan.Plan);
            var (_,draft)=await SettingsAi.Plan(account,new(),"每天六点十五运行",[],token);
            Assert.Equal(new TimeOnly(6,15),draft.Proposed.Time);
            await server;
            Assert.Equal(new AiChange("s0","false"),SettingsAi.Parse(text).Changes.Single());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void DomainSelectionRequiresEvidenceAndLocalDrops()
    {
        var reply=SettingsAi.Parse("""{"summary":"建议","changes":[],"artifact":"冰风迷途的勇士"}""");
        Assert.Null(SettingsAi.ValidateTarget(reply,"给冰神刷圣遗物",null).Artifact);
        Assert.Equal(reply,SettingsAi.ValidateTarget(reply,"神里绫华","推荐冰风迷途的勇士"));
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            var game=new GameSettings(Game.Genshin,Path.Combine(temp.FullName,"BetterGI.exe"),"");
            var dir=temp.CreateSubdirectory("User/OneDragon");
            var path=Path.Combine(dir.FullName,"测试.json");
            File.WriteAllText(path,"""
            {
              "Name":"测试","TaskOrder":["a","b"],"TaskDefinitions":{"a":"自动秘境","b":"领取邮件"},
              "TaskEnabledList":{"a":false,"b":true},"WeeklyDomainEnabled":true,"DomainName":"缘觉塔"
            }
            """);
            var map=temp.CreateSubdirectory("GameTask/AutoTrackPath/Assets");
            File.WriteAllText(Path.Combine(map.FullName,"tp.json"),"""
            { "data":[{"points":[{"type":"BlessDomain","name":"芬德尼尔之顶","rewards":["冰风迷途的勇士","沉沦之心"]}]}] }
            """);
            var edit=new ToolEdits(game,new("classic:测试","测试"));
            Assert.Null(edit.ExactTarget("不要刷沉沦之心"));
            Assert.Equal(reply.Artifact,edit.ExactTarget("我要刷冰风迷途的勇士"));
            Assert.Throws<InvalidDataException>(()=>edit.Preview([],"未知秘境"));
            Assert.Throws<InvalidDataException>(()=>edit.Preview([new("s1","false")],reply.Artifact));
            var text=edit.Preview([],reply.Artifact);
            Assert.Contains("缘觉塔 → 芬德尼尔之顶",text);
            Assert.Contains("关闭",text);
            Assert.Contains("开启",text);
            Assert.Contains("缘觉塔",File.ReadAllText(path));
            Assert.True(edit.HasChanges);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task OptionalInstalledConfigCopyCheck()
    {
        if (Environment.GetEnvironmentVariable("DAILY_EASY_HUB_PROBE")!="1") return;
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            foreach(var game in LocalStore.Default().LoadSettings())
            {
                var dir=temp.CreateSubdirectory(game.Game.ToString()).FullName;
                var tool=Path.Combine(dir,Path.GetFileName(game.ToolPath));
                File.WriteAllText(tool,"");
                string[] files=game.Game switch
                {
                    Game.Genshin=>["User/OneDragon/默认配置.json","GameTask/AutoTrackPath/Assets/tp.json"],
                    Game.Endfield=>["config/mxu-MaaEnd.json","locales/interface/zh_cn.json"],
                    _=>["config/one_dragon.yml","config/01/game_account.yml","config/01/one_dragon/_group.yml","config/01/one_dragon/charge_plan.yml"]
                };
                foreach (var file in files)
                {
                    var copy=Path.Combine(dir,file);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(Path.Combine(game.Directory,file),copy);
                }
                var trial=game with { ToolPath=tool };
                var edit=new ToolEdits(trial,Tools.Inspect(trial).Selected!);
                Assert.True(edit.Options.Count>=5);
                if (game.Game==Game.Genshin)
                {
                    foreach (var (name,rewards) in edit.Domains)
                    {
                        Assert.Equal(name,edit.ExactTarget("把自动秘境换成"+name));
                        foreach (var reward in rewards)
                            Assert.Equal(reward,edit.ExactTarget("日常改刷"+reward));
                    }
                    var alias=edit.ExactTarget("把原神每日任务的圣遗物遗迹改成千岩套");
                    Assert.Equal("千岩牢固",alias);
                    edit.Preview([],alias);
                    Assert.Equal("山脊守望",edit.Target);
                    if (edit.HasChanges) edit.Apply(temp.FullName);
                    edit=new ToolEdits(trial,Tools.Inspect(trial).Selected!);
                    Assert.Equal("山脊守望",edit.CurrentDomain);
                    var domain=edit.ExactTarget("刷冰风迷途的勇士");
                    Assert.NotNull(domain);
                    edit.Preview([],domain);
                    Assert.Equal("芬德尼尔之顶",edit.Target);
                    if (edit.HasChanges) edit.Apply(temp.FullName);
                    edit=new ToolEdits(trial,Tools.Inspect(trial).Selected!);
                    Assert.Equal("芬德尼尔之顶",edit.CurrentDomain);
                    var guide=await SettingsAi.Search(Game.Genshin,"角色:神里绫华",CancellationToken.None);
                    Assert.Contains(domain,guide.data);
                }
                var toggle=edit.Options.First(o=>o.Value=="true");
                edit.Preview([new(toggle.Id,"false")]);
                edit.Apply(temp.FullName);
                var check=Tools.Inspect(trial);
                Assert.True(check.Ready);
                Assert.Equal("false",new ToolEdits(trial,check.Selected!).Options.Single(o=>o.Id==toggle.Id).Value);
            }
            var package=await ToolUpdates.Latest(CancellationToken.None);
            Assert.Equal(64,package.Digest.Length);
            var lookup=await SettingsAi.Search(Game.Zenless,"咖啡",CancellationToken.None);
            Assert.Contains("咖啡",lookup.data);
            Assert.StartsWith("https://",lookup.sources);
        }
        finally { temp.Delete(true); }
    }
}
