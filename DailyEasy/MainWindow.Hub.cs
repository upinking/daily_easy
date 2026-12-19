using System.Net.Http;
using System.Diagnostics;
using System.Windows.Input;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace DailyEasy;

public partial class MainWindow
{
    CancellationTokenSource? hubOperation;
    ToolEdits? preview;
    PlanDraft? planPreview;
    bool apiLoaded, syncingProvider;

    void ProviderChanged(object sender,SelectionChangedEventArgs e)
    {
        if (syncingProvider || Provider.SelectedItem is not AiProvider provider) return;
        ApiKey.Clear();
        ApiAddress.Text=provider.Address;
        ApiModel.Text=provider.Model;
        ResetEdits();
    }

    void SyncProvider()
    {
        syncingProvider=true;
        try { Provider.SelectedItem=AiProvider.Match(ApiAddress.Text); }
        finally { syncingProvider=false; }
    }

    void LoadApi()
    {
        var account=AiAccount.Load(store.Root);
        if (account.Address.Length==0)
        {
            Provider.SelectedIndex=0;
            ApiAddress.Text=AiProvider.All[0].Address;
            ApiModel.Text=AiProvider.All[0].Model;
            ApiKey.Clear();
        }
        else
        {
            ApiAddress.Text=account.Address;
            SyncProvider();
            ApiModel.Text=account.Model;
            ApiKey.Password=account.Key();
        }
        apiLoaded=true;
        ModelLabel.Text=account.Model.Length==0 ? "请先设置 API" : account.Model;
    }

    void RefreshHub()
    {
        if (apiLoaded) return;
        try
        {
            LoadApi();
        }
        catch (Exception ex) { HubResult.Text="请重新填写 API 设置。"+ex.Message; }
    }

    void ResetEdits()
    {
        preview=null;
        planPreview=null;
        if (ConfirmEdits!=null) ConfirmEdits.Content="备份并应用";
        if (ApplyRun!=null) ApplyRun.Visibility=Visibility.Collapsed;
        if (ConfirmEdits!=null) ConfirmEdits.Visibility=Visibility.Collapsed;
    }

    readonly ObservableCollection<ChatTurn> turns = [];

    void AiTargetChanged(object sender,SelectionChangedEventArgs e)
    {
        ResetEdits();
        AiHint.Text=AiTarget.SelectedItem as string=="仅聊天"
            ? "随意提问、整理思路或写点东西。这个模式不会调整工具。"
            : "可以随便聊聊，也可以问攻略、调整三款游戏的日常。";
    }

    void ChatKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || Keyboard.Modifiers!=ModifierKeys.None) return;
        e.Handled=true;
        AskAi(sender,e);
    }

    void Suggest(object sender,RoutedEventArgs e)
    {
        AiQuestion.Text=(string)((Button)sender).Tag;
        AiQuestion.CaretIndex=AiQuestion.Text.Length;
        AiQuestion.Focus();
    }

    void NewChat(object sender,RoutedEventArgs e)
    {
        if (!Idle) return;
        ResetEdits();
        turns.Clear();
        Welcome.Visibility=Visibility.Visible;
        ChatScroll.Visibility=Visibility.Collapsed;
        HubResult.Text="";
        AiQuestion.Clear();
        AiQuestion.Focus();
    }

    internal void AppendTurn(bool user,string text)
    {
        turns.Add(new(user,text));
        Welcome.Visibility=Visibility.Collapsed;
        ChatScroll.Visibility=Visibility.Visible;
        ChatScroll.ScrollToEnd();
    }

    GameCard? SelectedTool => games.FirstOrDefault(g=>g.Tool==AiTarget.SelectedItem as string);

    void QuestionChanged(object sender,TextChangedEventArgs e)
    {
        ChatPlaceholder.Visibility=AiQuestion.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        SendChat.IsEnabled=!string.IsNullOrWhiteSpace(AiQuestion.Text);
    }
    void ApiAddressChanged(object sender,TextChangedEventArgs e)
    {
        ApiKey.Clear();
        SyncProvider();
        ResetEdits();
    }
    void ConfigureApi(object sender,RoutedEventArgs e)
    {
        ResetEdits();
        HubResult.Text="";
        if (ApiBox.IsVisible)
        {
            ApiBox.Visibility=Visibility.Collapsed;
            ApiToggle.Content="API 设置";
            try { LoadApi(); } catch (Exception ex) { HubResult.Text=ex.Message; }
            return;
        }
        ApiBox.Visibility=Visibility.Visible;
        ApiToggle.Content="返回对话";
        if (ApiBox.IsVisible) ApiAddress.Focus();
    }

    void SaveApi(object sender,RoutedEventArgs e)
    {
        try
        {
            var previous=AiAccount.Load(store.Root);
            var account=AiAccount.Save(store.Root,ApiAddress.Text,ApiModel.Text,ApiKey.Password);
            apiLoaded=true;
            ResetEdits();
            ApiBox.Visibility=Visibility.Collapsed;
            ApiToggle.Content="API 设置";
            if (previous.Address!=account.Address && turns.Count>0)
            {
                var draft=AiQuestion.Text;
                NewChat(sender,e);
                AiQuestion.Text=draft;
            }
            ModelLabel.Text=account.Model;
            HubResult.Text="已保存 "+account.Model+" · "+account.Endpoint().Host;
        }
        catch(Exception ex) { HubResult.Text=ex.Message; }
    }

    void TestApi(object sender,RoutedEventArgs e) => BusyHub("正在测试连接…",async token=>
    {
        var trial = AiAccount.Create(ApiAddress.Text,ApiModel.Text,ApiKey.Password);
        var answer=await SettingsAi.Chat(trial,"请仅回答 OK。","连接测试",token);
        HubResult.Text=string.IsNullOrWhiteSpace(answer) ? "服务返回空内容。" : "模型连接正常。修改后请点击「保存 API 设置」。";
    });

    void CancelHub(object sender,RoutedEventArgs e) => hubOperation?.Cancel();

    string OperationText
    {
        set { if (ToolManager.IsVisible) ToolResult.Text=value; else HubResult.Text=value; }
    }

    async void BusyHub(string message,Func<CancellationToken,Task> action)
    {
        if (!Idle || HandingOver) return;
        using var cts=new CancellationTokenSource();
        hubOperation=cts;
        ResetEdits();
        OperationText=message;
        HomeTab.IsEnabled=HubTab.IsEnabled=ToolSwitch.IsEnabled=ToolTiles.IsEnabled=PlanTab.IsEnabled=SettingsTab.IsEnabled=HubBody.IsEnabled=false;
        AbortHub.Visibility=Visibility.Visible;
        try { await action(cts.Token); }
        catch(OperationCanceledException) { OperationText=cts.IsCancellationRequested ? "操作已取消。" : "请求超时，请检查网络后重试。"; }
        catch(System.Text.Json.JsonException) when (Hub.IsVisible)
        {
            OperationText="无法解析返回的数据。请检查模型能否输出有效 JSON，以及当前工具的配置文件是否完整。";
        }
        catch(HttpRequestException ex) when (Hub.IsVisible)
        {
            OperationText=ex.Message.StartsWith("API 请求失败") ? ex.Message : "连接失败，请检查 API 地址、网络和代理。"+ex.Message;
        }
        catch(Exception ex) { OperationText=ex.GetBaseException().Message; }
        finally
        {
            hubOperation=null;
            AbortHub.Visibility=Visibility.Collapsed;
            HomeTab.IsEnabled=HubTab.IsEnabled=ToolSwitch.IsEnabled=ToolTiles.IsEnabled=PlanTab.IsEnabled=SettingsTab.IsEnabled=HubBody.IsEnabled=true;
            if (Hub.IsVisible && !ApiBox.IsVisible)
            {
                if (turns.LastOrDefault() is {IsUser:true} question)
                {
                    if (AiQuestion.Text.Length==0) AiQuestion.Text=question.Text;
                    AiQuestion.CaretIndex=question.Text.Length;
                    turns.RemoveAt(turns.Count-1);
                    if (turns.Count==0)
                    {
                        ChatScroll.Visibility=Visibility.Collapsed;
                        Welcome.Visibility=Visibility.Visible;
                    }
                }
                AiQuestion.Focus();
            }
        }
    }

    IProgress<string> HubProgress()
    {
        var current=hubOperation;
        return new Progress<string>(text=> { if (current!=null && current==hubOperation) OperationText=text; });
    }

    string Snapshot(Game? filter) =>
        AssistantGuide.Snapshot(games.Select(g=>g.Settings).ToArray(),store.LoadPlan(),history,filter);

    void AnalyzeRecent(object sender,RoutedEventArgs e)
    {
        if (!Idle || hubOperation!=null) return;
        if (ApiBox.IsVisible) { HubResult.Text="请先关闭 API 设置。"; return; }
        SubmitQuestion(sender,e,"分析最近运行"+(SelectedTool==null ? "" : " · "+SelectedTool.Tool),true);
    }

    void AskAi(object sender,RoutedEventArgs e) => SubmitQuestion(sender,e,AiQuestion.Text.Trim(),false);

    void SubmitQuestion(object sender,RoutedEventArgs e,string question,bool analyze)
    {
        if (!Idle || hubOperation!=null || question.Length==0 || ApiBox.IsVisible) return;
        var mode=(string)AiTarget.SelectedItem;
        var search=AllowSearch.IsChecked==true;
        var history=turns.TakeLast(12).ToArray();
        var card=SelectedTool;
        AiAccount account;
        try { account=AiAccount.Load(store.Root); }
        catch(Exception ex) { HubResult.Text=ex.Message; return; }
        if (string.IsNullOrWhiteSpace(account.Model))
        {
            ConfigureApi(sender,e);
            HubResult.Text="请先保存 API 设置，再发送消息。";
            return;
        }
        AppendTurn(true,question);
        if (!analyze) AiQuestion.Clear();
        BusyHub("正在思考…",async token=>
        {
            var route=analyze
                ? await SettingsAi.Inspect(account,question,history,search,token,card?.Game,Snapshot)
                : await SettingsAi.Converse(account,question,mode,history,search,token,Snapshot);
            token.ThrowIfCancellationRequested();
            if (route.Plan)
            {
                if (card!=null) throw new InvalidDataException("修改 Daily Easy 计划请切换到自动选择。");
                HubResult.Text="正在核对本机自动化计划…";
                var (summary,draft)=await SettingsAi.Plan(account,store.LoadPlan(),question,history,token);
                token.ThrowIfCancellationRequested();
                var p=draft.Proposed;
                var details=draft.Changes.Length==0 ? "\n未修改计划。" :
                    $"\n\n修改预览 · 尚未写入\n{draft.Changes}\n\n保存后 · 每日计划{(p.Enabled ? "开启":"关闭")} · {p.Time:HH:mm} · "+
                    string.Join("、",games.Where(g=>p.Games.Contains(g.Game)).Select(g=>g.Game.Title()))+
                    (p.PowerOff ? "\n注意：计划全部成功后将倒计时关机。" : "\n完成后不关机。")+
                    "\n保存需要管理员授权，不会更改 BIOS。";
                AppendTurn(false,"Daily Easy · 自动化\n"+summary+details);
                HubResult.Text="";
                if (draft.Changes.Length>0)
                {
                    planPreview=draft;
                    ConfirmEdits.Content="确认保存计划";
                    ConfirmEdits.Visibility=Visibility.Visible;
                }
                return;
            }
            if (route.target==null)
            {
                AppendTurn(false,route.answer);
                HubResult.Text="";
                return;
            }
            if (card!=null && card.Game!=route.target)
                throw new InvalidOperationException("需求与指定工具不一致，请切换到自动选择后重试。");
            card=games.Single(g=>g.Game==route.target);
            var selected=card!;
            HubResult.Text="正在读取 "+selected.Tool+" 的当前配置…";
            var check=Tools.Inspect(selected.Settings);
            if (!check.Ready) throw new InvalidDataException(selected.Tool+" · "+check.Issue+"。"+selected.Game.Guide());
            var edits=new ToolEdits(selected.Settings,check.Selected!);
            var (reply,sources)=await SettingsAi.Ask(account,edits,question,search,HubProgress(),token,history,Snapshot(selected.Game));
            token.ThrowIfCancellationRequested();
            var changes=edits.Preview(reply.Changes,reply.Artifact);
            AppendTurn(false,$"{selected.Tool} · {check.Selected!.Name}\n{reply.Summary}"+
                (changes.Length==0 ? "" : "\n\n修改预览 · 尚未写入\n"+changes)+
                (sources.Length==0 ? "" : "\n\n参考来源\n"+sources));
            HubResult.Text="";
            if(changes.Length>0)
            {
                preview=edits;
                if (edits.HasChanges) ConfirmEdits.Visibility=Visibility.Visible;
                if (edits.Target!=null)
                {
                    ApplyRun.Content=edits.HasChanges ? "应用并运行原神" : "运行原神";
                    ApplyRun.Visibility=Visibility.Visible;
                }
            }
        });
    }

    void ApplyEdits(object sender,RoutedEventArgs e)
    {
        if (Idle && planPreview is { } draft && sender==ConfirmEdits)
        {
            try
            {
                if (store.LoadPlan().Encode()!=draft.Original.Encode())
                {
                    ResetEdits();
                    HubResult.Text="计划在预览后已更改。请重新描述需求，避免覆盖新设置。";
                    return;
                }
                SavePlanCore(draft.Proposed);
                ResetEdits();
                AppendTurn(false,"已保存 Daily Easy 自动化计划。可在「自动化」页核对，BIOS 开机时间需单独设置。");
                HubResult.Text="";
            }
            catch(Exception ex) { HubResult.Text="无法确认计划保存成功，请检查自动化设置。"+ex.Message; }
            return;
        }
        if (!Idle || preview==null || !games.Any(g=>g.Settings==preview.GameConfig)) return;
        try
        {
            ToolUpdates.RequireIdle();
            var gameName=preview.GameConfig.Game.Tool();
            var run=sender==ApplyRun;
            if (run && preview.Target==null) return;
            preview.CheckCurrent();
            var folder=preview.HasChanges ? preview.Apply(Path.Combine(store.Root,"backups","AI")) : null;
            ResetEdits();
            InspectAll();
            DisplayChecks();
            AppendTurn(false,folder==null ? "沿用当前配置。" : "已备份并应用 "+gameName+" 的配置。");
            if (run) { Begin([Game.Genshin],powerOff:false); return; }
            HubResult.Text="修改已应用，下次启动工具时生效。原配置备份于\n"+folder;
        }
        catch(Exception ex) { HubResult.Text=ex.GetBaseException().Message; ResetEdits(); }
    }

    static GameCard Tile(object sender) => (GameCard)((Button)sender).DataContext;
    void LaunchHome(object sender,RoutedEventArgs e)
    {
        try
        {
            ResetEdits();
            var card=Tile(sender);
            ToolUpdates.Open(card.Settings);
            ToolResult.Text="已请求打开 "+card.Tool+" 主界面。";
        }
        catch(Exception ex) { ToolResult.Text=ex.Message; }
    }

    void OpenSite(object sender,RoutedEventArgs e)
    {
        ResetEdits();
        try { Process.Start(new ProcessStartInfo(ToolUpdates.Homepage(Tile(sender).Game)) { UseShellExecute=true }); }
        catch(Exception ex) { ToolResult.Text=ex.Message; }
    }

    void UpdateTool(object sender,RoutedEventArgs e)
    {
        var card=Tile(sender);
        BusyHub("正在检查 "+card.Tool+"…",async token=>
        {
            ToolUpdates.RequireIdle();
            var game=card.Settings;
            if (card.Game!=Game.Endfield)
            {
                var detail=card.Game==Game.Genshin
                    ? "将启动 BetterGI 官方更新器，使用 GitHub 更新源。"
                    : "将启动一条龙集成启动器，按原设置同步代码并打开主界面。若有自改代码，请先自行备份。此操作不更换启动器。";
                if (!ConfirmUpdate(detail)) return;
                ToolUpdates.Open(game,true);
                ToolResult.Text="已启动官方更新流程，请在原工具中查看结果。返回此页可刷新版本。";
                return;
            }
            var package=await ToolUpdates.Latest(token);
            if (!Version.TryParse(card.ToolVersion.TrimStart('v'),out var current))
                throw new InvalidDataException("无法确认本地 MaaEnd 版本。");
            if (current>=Version.Parse(package.Tag[1..]))
            { ToolResult.Text=$"MaaEnd {card.ToolVersion} 无需更新。官方稳定版为 {package.Tag}。"; return; }
            if (!ConfirmUpdate($"MaaEnd {card.ToolVersion} → {package.Tag}\n下载官方 Windows x64 包，验证 SHA-256，并复制配置到新目录。旧目录保留，Daily Easy 将切换到新版。")) return;
            var updated=await ToolUpdates.Install(game,package,HubProgress(),token);
            card.Apply(updated,Tools.Inspect(updated));
            if (!SaveSettings())
            {
                card.Apply(game,Tools.Inspect(game));
                throw new IOException("新版已安装，路径未保存，仍使用旧版本。");
            }
            DisplayChecks();
            ToolResult.Text="MaaEnd 已切换至 "+package.Tag+"，旧版保留在 "+game.Directory;
        });
    }

    bool ConfirmUpdate(string text)
    {
        if(MessageBox.Show(this,text,"确认更新",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK) return true;
        ToolResult.Text="更新已取消。";
        return false;
    }
}
