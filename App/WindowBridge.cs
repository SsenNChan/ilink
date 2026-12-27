using Microsoft.Web.WebView2.Core;
using System.Windows;
using PokeDesk.Bluetooth;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    private string _query="";
    private int _limit=History.PageSize;
    private int _beforeSearch=History.PageSize;
    private long _through,_focus;
    private IReadOnlyList<Entry>? _liveRows;
    private CancellationTokenSource? _pageRequest;
    private CancellationTokenSource? _searchWork;
    private Task _prepared=Task.CompletedTask;
    private Task _oldTapbacks=Task.CompletedTask;
    private bool _handlingSend;
    private string? _lastNonce;
    private string? _draft;
    private sealed record DraftPosition(int Thread,int Cursor,int Scroll);
    private DraftPosition? _draftPosition;
    private bool? _reduced;
    private readonly HashSet<string> _deviceChoices=[];
    private readonly TextClipboard _clipboard=new();
    private void Tell(string type,object? value)
    {
        if (!_ready || _exiting) return;
        try { View.PostWebMessageAsJson(JsonSerializer.Serialize(new {type,value},Json)); }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }
    private void PublishState()
    {
        UpdateTray();
        TrackContact();
        if(!_ready||_parked){QueueCard();return;}
        Tell("connection",new { status=_connection.State,epoch=_connection.Epoch });
        if(_book.ActiveId!=_shown)ShowThread();
        PublishFeed();
    }
    private void PublishPrefs()
    {
        var p=_settings.Value;
        bool reduced=p.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        if(_ready && reduced!=_reduced)
        {
            _reduced=reduced;
            _=ApplyMotion(reduced);
        }
        Tell("settings",new {
            p.Transport,p.Theme,p.CtrlSend,p.Notify,p.Pin,p.Tray,p.AutoStart,p.Font,p.Acknowledged,p.ReduceMotion,p.ReduceGlass,p.Sidebar,p.SidebarHidden,p.Forward,p.Preview,p.SyncRead,p.StartPanel,p.Exclusive,
            wallpaper=_wallpaper,
            chatMinimum=Preferences.ChatMinimum,railWidth=Preferences.RailWidth,
            systemMotion=SystemParameters.ClientAreaAnimation, highContrast=SystemParameters.HighContrast,
            dark=IsDark()
        });
    }
    // 原版组件通过媒体查询读取动态偏好。只覆盖当前窗口，关闭时恢复系统偏好。
    private async Task ApplyMotion(bool reduce)
    {
        try
        {
            string payload=reduce
                ? """{"features":[{"name":"prefers-reduced-motion","value":"reduce"}]}"""
                : """{"features":[]}""";
            await View.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",payload);
        }
        catch (Exception) { _reduced=null; } // 旧版运行时仍应用 CSS 减动规则
    }
    private void PublishMessages()
    {
        if (!_ready) return;
        if(_parked){_messagesChanged=true;return;}
        _pageRequest?.Cancel();
        _pageRequest=null;
        if(_shown<0){Tell("messages",new{rows=Array.Empty<Entry>(),total=0,query="",focus=0,newer=0,rev=_revision});return;}
        if(_query.Length>0||_through!=0||_limit>History.PageSize||_focus!=0)
        {
            _liveRows=null;
            _=LoadPage(_query,_limit,_through,_focus);
            return;
        }
        var rows=_history.Get(_query,_limit,out int total);
        // 最新一页一般只追加一条，或更新最后一条的发送状态。复用仍然相同的连续区间。
        int drop=0,keep=0;
        if(_liveRows is {Count:>0} previous&&rows.Count>0)
        {
            while(drop<previous.Count&&previous[drop].Id!=rows[0].Id)drop++;
            while(keep<rows.Count&&drop+keep<previous.Count&&previous[drop+keep]==rows[keep])keep++;
        }
        _liveRows=rows;
        Tell("messages",new{rows=keep>0?rows.Skip(keep):rows,drop,keep,total,query="",focus=0,newer=0,rev=_revision});
    }
    private async Task LoadPage(string query,int limit,long through,long focus)
    {
        using var request=new CancellationTokenSource();
        _pageRequest=request;
        var store=_history;int rev=_revision;
        try
        {
            if(query.Length>0 && !_prepared.IsCompleted)
            {
                // 给出首批命中即可操作。较早的命中也无需等到所有历史记录处理完才显示。
                var preparation=_prepared;
                while(!preparation.IsCompleted)
                {
                    var recent=await Task.Run(()=>store.RecentMatches(query,limit,request.Token),request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if(recent.Count>0)
                    {
                        Tell("messages",new{rows=recent,total=recent.Count,query,focus,partial=true,rev});
                        break;
                    }
                    await Task.WhenAny(preparation,Task.Delay(65,request.Token));
                    request.Token.ThrowIfCancellationRequested();
                }
                await preparation.WaitAsync(request.Token);
            }
            await _oldTapbacks.WaitAsync(request.Token);
            var payload=await Task.Run(()=>{
                var rows=store.GetPage(query,limit,through,out int total,out int newer,request.Token);
                request.Token.ThrowIfCancellationRequested();
                return JsonSerializer.Serialize(new{type="messages",value=new{rows,total,newer,query,focus,rev}},Json);
            },request.Token);
            if(_pageRequest==request && _ready && !_exiting)
            {
                View.PostWebMessageAsJson(payload);
                _focus=0;
            }
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        catch(Exception) { if(_pageRequest==request)Tell("notice","无法读取这部分记录，原始记录已保留。"); }
        finally { if(_pageRequest==request)_pageRequest=null; }
    }
    private async Task IndexOldTapbacks()
    {
        try
        {
            if(await Task.Run(_session!.Store.FinishTapbackIndex) && !_exiting && _query.Length==0 && _through==0 && _limit==History.PageSize)
                PublishMessages();
        }
        catch(Exception) { /* 缓存可以在下次启动时从原始记录重建。 */ }
    }
    private async Task PrepareSearch()
    {
        if(_history.Count<=History.PageSize||_searchWork is {IsCancellationRequested:false})return;
        using var work=new CancellationTokenSource();
        _searchWork=work;
        var store=_history;
        try {await Task.Run(()=>store.PrepareSearch(work.Token),work.Token);}
        catch(Exception) { /* 取消不影响后续查找。实际查询会独立报告无法读取的记录。 */ }
        finally { if(_searchWork==work)_searchWork=null; }
    }
    private static string Str(JsonElement root,string key="value") =>
        root.TryGetProperty(key,out var x) && x.ValueKind==JsonValueKind.String ? x.GetString()! : "";
    private static int Num(JsonElement root,string key="value") =>
        root.TryGetProperty(key,out var x) && x.ValueKind==JsonValueKind.Number && x.TryGetInt32(out int n) ? n : -1;
    private static bool On(JsonElement root,string key="value") =>
        root.TryGetProperty(key,out var x) && x.ValueKind==JsonValueKind.True;

    private async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_exiting || e.Source!=Origin && e.Source!=Origin+"index.html") return;
        bool initializing=false;
        string type="";
        try
        {
            using var request=JsonDocument.Parse(e.WebMessageAsJson);
            var data=request.RootElement;
            if (data.ValueKind!=JsonValueKind.Object) return;
            type=Str(data,"type");
            if (!_ready && type!="init") return;
            if(type is "more" or "later" or "latest" or "search" or "prepareSearch" or "locate" or "draft" or "send" or "replyAddress" or "followIncoming")
                if(Num(data,"rev")!=_revision||Num(data,"thread")!=_shown||_shown<0)return;
            switch (type)
            {
                case "init":
                    initializing=true;
                    _routeSequence=0;
                    _ready=true;_publishedRows=null;
                    _sentPhone=null;_sentRules=null;
                    _shown=_book.ActiveId;
                    _reduced=null;
                    _searchWork?.Cancel();
                    _query="";_through=_focus=0;_beforeSearch=_limit=History.PageSize;
                    PublishPrefs();PublishState();ShowThread();
                    Tell("startup",new{draft=_draft??=_history.Draft,position=_draftPosition,maximized=WindowState==WindowState.Maximized});
                    _draftPosition=null;
                    break;
                case "ready":
                    if(_oldTapbacks.IsCompleted&&_session!.Store.HasOldTapbacksToCheck)_oldTapbacks=IndexOldTapbacks();
                    Tell("active",IsActive);
                    Tell("panelState",_panelState);
                    PageReady.TrySetResult();
                    if(_queuedRoute!=-1){int destination=_queuedRoute;_queuedRoute=-1;Route(destination);}
                    if(_pendingFailure!=null){Tell("notice",_pendingFailure);_pendingFailure=null;}
                    SetVisibility();
                    break;
                case "flushed":
                    if(_flush!=null&&Num(data)==_flushId)
                    {
                        _canRelease=On(data,"idle")&&Num(data,"rev")==_revision&&Num(data,"thread")==_shown
                            &&Str(data,"draft")==_draft;
                        _draftPosition=_canRelease&&_draft is {Length:>0}
                            ?new(_shown,Num(data,"cursor"),Num(data,"scroll")):null;
                        _flush.TrySetResult();
                    }
                    break;
                case "paste":
                    if (!_isolated && IsActive && !_handlingSend && Num(data)>0)
                    {
                        int id=Num(data);
                        string plain=await _clipboard.Read();
                        if(IsActive&&!_handlingSend)Tell("paste",new{id,text=plain});
                    }
                    break;
                case "max": WindowState=WindowState==WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;break;
                case "min": WindowState=WindowState.Minimized;break;
                case "dragWindow": MoveFromTitle(Num(data,"dx"),Num(data,"dy"),On(data,"start"));break;
                case "resize": BeginResize(Num(data));break;
                case "close": Close();break;
                case "quit": await Exit();break;
                case "more": _limit=Math.Min(100000,_limit+150);PublishMessages();break;
                case "later":
                    if(_through!=0 && _query.Length==0)
                    {
                        _through=_history.Advance(_through,150,out int added);
                        _limit+=added;
                        PublishMessages();
                    }
                    break;
                case "latest":
                    if(_query.Length==0)
                    {
                        _through=_focus=0;
                        _limit=History.PageSize;
                        PublishMessages();
                    }
                    break;
                case "prepareSearch":
                    if(_prepared.IsCompleted || _searchWork is {IsCancellationRequested:true})_prepared=PrepareSearch();
                    break;
                case "search":
                    var q=Str(data);
                    _focus=0;
                    if (_query.Length==0) _beforeSearch=_limit;
                    _query=q.Length>160?q[..160]:q;
                    // 清空关键词后可以继续输入。退出搜索或跳到命中位置才停止准备旧记录。
                    if(_query.Length==0 && On(data,"close"))_searchWork?.Cancel();
                    _limit=_query.Length==0?_beforeSearch:History.PageSize;
                    PublishMessages();break;
                case "locate":
                    _searchWork?.Cancel();
                    int focus=Num(data);
                    if (focus>0)
                    {
                        _query="";_focus=focus;
                        _limit=History.PageSize;
                        _through=_history.Advance(focus,History.PageSize/2,out _);
                        PublishMessages();
                    }
                    break;
                case "draft":
                    string text=Str(data);
                    if (text.Length<=Target.MaxChars && text!=_draft && !_handlingSend)
                    { bool changed=(_draft?.Length>0)!=(text.Length>0);_book.Draft(_shown,text); _draft=text;if(changed)PublishInbox(); }
                    break;
                case "wallpaper": await ChangeWallpaper(Str(data)=="reset");break;
                case "prefs": UpdateSetting(data);break;
                case "retry": if(!_connection.Sending){_connection.Reconnect();TrackNotifications(true);}break;
                case "retryNotifications": TrackNotifications(true);break;
                case "new": CreateThread(Str(data));break;
                case "replyAddress":
                    int address=Num(data);
                    if(_handlingSend||_connection.Sending||!_book.SetReplyAddress(_shown,address))break;
                    if(address!=_shown)OpenThread(address);else PublishInbox();
                    break;
                case "followIncoming":
                    if(!_handlingSend&&_book.SetReplyAddress(_shown,On(data)?null:Num(data,"address")))PublishInbox();
                    break;
                case "select": OpenThread(Num(data),Math.Max(0,Num(data,"message")),Math.Max(0,Num(data,"anchor")));break;
                case "action": ThreadAction(Num(data),Str(data,"action"),Num(data,"before"));break;
                case "chatVisible":
                    if(_queuedRoute!=-1||Num(data,"route")!=_routeSequence||Num(data,"rev")!=_revision||Num(data,"thread")!=_shown)break;
                    _chatVisible=On(data);
                    if(_chatVisible)ReadOpenConversation(_shown);
                    break;
                case "globalSearch": await SearchInbox(Str(data),Str(data,"filter"),Num(data,"size"),Num(data,"ticket"));break;
                case "directory": await Contacts();break;
                case "allowApp":
                    if(_feed.Toggle(Str(data,"app"),On(data)))
                    {
                        if(!On(data))
                        {
                            var group=DesktopAlerts.AppGroup(Str(data,"app"));
                            _alerts.Remove(group);
                            ForgetGroup(group);
                        }
                        PublishFeed();
                    }
                    break;
                case "devices": await EnumeratePhones();break;
                case "pick":
                    var key=Str(data);
                    if (!_connection.Sending && _deviceChoices.Contains(key))
                    {
                        _settings.Update(p=>p with {BoundDevice=key});
                        _connection.Reconnect();_book.Bind(key);ShowThread();TrackContact();await EnumeratePhones();
                    }
                    break;
                case "copy":
                    if(!_isolated&&IsActive)await _clipboard.Write(Handle,Str(data));
                    break;
                case "link":
                    if (!_isolated && Uri.TryCreate(Str(data),UriKind.Absolute,out var url) && url.Scheme is "http" or "https"
                        && string.IsNullOrEmpty(url.UserInfo) && url.AbsoluteUri.Length<=4096)
                        Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
                    break;
                case "send": await Submit(data); break;
            }
        }
        catch (Exception ex)
        {
            if(initializing)PageReady.TrySetException(ex);
            if(type is "copy" or "paste")return;
            Tell("notice","操作未完成，请检查本地记录和连接状态。");
        }
    }

    private async Task EnumeratePhones()
    {
        RefreshContactIfDue();
        if (_isolated) { Tell("devices",new[]{new{key="sample",name="iPhone",selected=true}}); return; }
        try
        {
            using var budget = new CancellationTokenSource(6000);
            var devices=await DeviceCatalog.Choices(budget.Token);
            _deviceChoices.Clear();
            foreach (var device in devices) _deviceChoices.Add(device.Key);
            string bound=_settings.Value.BoundDevice;
            Tell("devices",devices.Select(d=>new {key=d.Key,name=d.Name,selected=d.Key==bound}));
        }
        catch { Tell("devices",Array.Empty<object>()); }
    }
    private void UpdateSetting(JsonElement data)
    {
        string key=Str(data,"key");
        string str=Str(data);
        bool value=On(data);
        var old=_settings.Value;
        if (key=="transport" && _connection.Sending) { PublishPrefs();return; }
        if(key=="autoStart"&&!_isolated)LoginStart.Set(value);
        _settings.Update(p=>key switch
        {
            "pin"=>p with {Pin=value},
            "ctrlSend"=>p with {CtrlSend=value},
            "notify"=>p with {Notify=value},
            "forward"=>p with{Forward=value},
            "syncRead"=>p with{SyncRead=value},
            "startPanel"=>p with{StartPanel=value},
            "exclusive"=>p with{Exclusive=value},
            "preview" when str is "full" or "hidden" or "sender"=>p with{Preview=str},
            "sidebarHidden"=>p with{SidebarHidden=value},
            "sidebar" when Num(data) is >=96 and <=460=>p with{Sidebar=Num(data)},
            "autoStart"=>p with{AutoStart=value},
            "tray"=>p with {Tray=value},
            "theme" when str is "light" or "dark" or "system"=>p with {Theme=str},
            "font" when Num(data) is >=13 and <=28=>p with {Font=Num(data)},
            "reduceMotion"=>p with {ReduceMotion=value},
            "reduceGlass"=>p with {ReduceGlass=value},

            _=>p
        });
        var next=_settings.Value;
        if(old.SidebarHidden&&!next.SidebarHidden)MakeRoomForSidebar();
        if(!_isolated && old.Pin!=next.Pin) Topmost=next.Pin;
        if(old.Preview!=next.Preview||old.Forward!=next.Forward||old.Notify!=next.Notify)
        {
            if(old.Preview!=next.Preview)
            {
                _alerts.ClearPreviews();_noticeGroups.Clear();
            }
            if(old.Forward&&!next.Forward)
            {
                _alerts.ClearApps(true);_noticeGroups.Clear();
            }
            if(old.Notify&&!next.Notify)
            {
                _alerts.ClearMessages();ForgetGroup(DesktopAlerts.AppGroup(PhoneFeed.MessagesApp));
            }
            PublishFeed();
        }
        if(old.Exclusive!=next.Exclusive)_=SetExclusive(next.Exclusive);
        if(old.StartPanel!=next.StartPanel)QueueCard();
        if(!old.SyncRead&&next.SyncRead)ReadOpenConversation(_shown);
        if (key=="theme") UpdateFrame();
        PublishPrefs();
    }
    private async Task Submit(JsonElement data)
    {
        string body=Str(data);
        string nonce=Str(data,"nonce");
        string via=Str(data,"via");
        int epoch=Num(data,"epoch");int thread=_shown;
        if (nonce.Length is <8 or >96 || nonce==_lastNonce || _handlingSend) return;
        _lastNonce=nonce;
        _handlingSend=true;
        Result response=Result.Unknown;
        try
        {
            if (!On(data,"confirmed") && !_settings.Value.Acknowledged)
                response=Result.No("请确认 iPhone 的发送方式。");
            else
            {
                if (On(data,"confirmed")) _settings.Update(p=>p with {Acknowledged=true});
                var sendTask=Task.Run(()=>_connection.Send(body,via,epoch,thread));
                response=await sendTask;
            }
            if (response.State=="failed" && body.Length<=Target.MaxChars)
            { _book.Draft(thread,body);_draft=body; }
            else _draft=_history.Draft;
        }
        finally
        {
            _handlingSend=false;
            if(On(data,"confirmed"))PublishPrefs();
            Tell("result",new{nonce,response.State,response.Detail});PublishInbox();
        }
    }
}
