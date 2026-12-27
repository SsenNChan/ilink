using PokeDesk.Bluetooth;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    private readonly DesktopAlerts _alerts=new();
    private readonly DispatcherTimer _phoneDebounce=new(){Interval=TimeSpan.FromMilliseconds(110)};
    private PhoneFeed _feed=null!;
    private CancellationTokenSource? _watch;
    private Task _watchTask=Task.CompletedTask;
    private PhoneStatus _phone=new("connecting");
    private string _feedDevice="";
    private sealed record NoticeToken(string Group);
    private readonly Dictionary<uint,NoticeToken> _noticeGroups=[];
    private int _trayThread=-1;
    private int _queuedRoute=-1;
    private int _routeSequence;
    private string? _pendingFailure;
    private AppRule[]? _sentRules;
    private PhoneStatus? _sentPhone;
    private void PrepareNotifications()
    {
        _feed=new PhoneFeed(_session!.Store);
        _phoneDebounce.Tick+=(_,_)=>{_phoneDebounce.Stop();PublishFeed();};
        if(!_isolated)_alerts.Register((action,reply)=>Ui(()=>_=HandleAlert(action,reply)));
        TrackNotifications();
    }
    private void TrackNotifications(bool retry=false)
    {
        if(_exiting||_session==null||_feed==null)return;
        string key=_settings.Value.BoundDevice;
        if(!retry&&_feedDevice==key&&_watch!=null)return;
        _watch?.Cancel();
        _watch=null;
        if(key!=_feedDevice&&_feedDevice.Length>0)_alerts.ClearPreviews();
        _alerts.ClearApps();_noticeGroups.Clear();
        if(key!=_feedDevice||_isolated)_feed.Bind(key);else _feed.Reset();
        _feedDevice=key;
        _phone=new(key.Length>0?"connecting":"offline");
        PublishFeed();
        if(_isolated||key.Length==0)return;
        var known=_feed.Rules();
        if(known.Length>0)_=WarmIcons(known.Select(x=>x.App));
        _watch=new CancellationTokenSource();
        _watchTask=Watch(key,_watch,_watchTask);
    }
    private async Task WarmIcons(IEnumerable<string> apps)
    {
        await Task.Run(()=>StoreIcons.Warm(apps,()=>Ui(QueueCard)));
    }
    private async Task Watch(string device,CancellationTokenSource lifetime,Task previous)
    {
        var ct=lifetime.Token;
        bool Current()=>!_exiting&&_watch==lifetime&&!ct.IsCancellationRequested;
        try
        {
            try{await previous.WaitAsync(TimeSpan.FromSeconds(3),ct);}catch(TimeoutException){}
            int tries=0;
            while(Current())
            {
                var service=new Ancs();
                service.Status+=s=>Ui(()=>{if(Current()){_phone=s;PublishFeed();}});
                service.Received+=n=>Ui(()=>{if(Current())ReceiveNotice(n);});
                service.Removed+=uid=>Ui(()=>{if(Current())RemoveNotice(uid);});
                string status="offline";
                try{await Task.Run(()=>service.Run(device,ct),ct);}
                catch(UnauthorizedAccessException){status="permission";}
                catch(Exception){ }
                if(!Current())break;
                if(_phone.Code=="ready")tries=0;
                _feed.Reset();_alerts.ClearApps();_noticeGroups.Clear();
                _phone=new(status,_phone.Name);
                PublishFeed();
                await Task.Delay(Math.Min(35000,3000*(1<<Math.Min(4,tries++))),ct);
            }
        }
        catch(OperationCanceledException){}
        finally{if(_watch==lifetime)_watch=null;lifetime.Dispose();}
    }
    internal void ReceiveNotice(MobileNotice n)
    {
        var p=_settings.Value;
        bool fresh=!_feed.Known(n.App);
        bool show=_feed.Accept(n,p,_connection.State.Ready);
        string app=n.App;
        if(!_isolated&&fresh&&(!show||p.Preview=="hidden")&&_feed.Known(app)&&!PhoneFeed.IsMessages(app))
            _=WarmIcons([app]);
        if(show&&!_isolated)
        {
            var token=new NoticeToken(DesktopAlerts.AppGroup(app));
            _noticeGroups[n.Uid]=token;
            _=ShowNotice(n,p.Preview,token);
        }
        if(!_phoneDebounce.IsEnabled)_phoneDebounce.Start();
    }
    private async Task ShowNotice(MobileNotice n,string preview,NoticeToken token)
    {
        string? icon=null;
        if(preview!="hidden")
        {
            icon=await Task.Run(async ()=>{
                var file=AlertImages.Application(n.App);
                if(file==null)
                {
                    var fetch=FetchNoticeIcon(n.App);
                    try{file=await fetch.WaitAsync(TimeSpan.FromMilliseconds(800));}
                    catch(TimeoutException){} // 下载继续供开始菜单和后续通知使用。
                }
                return AlertImages.ToastIcon(n.App,n.Name,file);
            });
        }
        // 等图期间可能已经撤回、关闭转发、换设备或重新使用同一个 UID。
        if(_exiting||!ReferenceEquals(_noticeGroups.GetValueOrDefault(n.Uid),token))return;
        string detail=string.Join("\n",new[]{n.Subtitle,n.Body}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        var (title,body)=Previews.Show(preview,n.Name,n.Title,detail);
        var action=preview=="full"?AlertAction.ForApp(n.App,body):null;
        if(!_alerts.Show(title,body,"notifications",token.Group,n.Uid.ToString("x8"),icon,action))Balloon(title,body,-2);
    }
    private async Task<string?> FetchNoticeIcon(string app)
    {
        var file=await StoreIcons.Fetch(app);
        if(file!=null)Ui(QueueCard);
        return file;
    }
    private void RemoveNotice(uint uid)
    {
        if(_noticeGroups.Remove(uid,out var token))_alerts.Remove(token.Group,uid.ToString("x8"));
        _feed.Remove(uid);QueueCard();
    }
    private void ForgetGroup(string group)
    {
        foreach(var uid in _noticeGroups.Where(x=>x.Value.Group==group).Select(x=>x.Key).ToArray())_noticeGroups.Remove(uid);
    }
    private void PublishFeed()
    {
        if(_feed==null||_exiting)return;
        if(_ready&&!_parked)
        {
            var rules=_feed.Rules();
            if(_sentPhone!=_phone||!ReferenceEquals(_sentRules,rules))
            {
                var apps=ReferenceEquals(_sentRules,rules)?null:rules;
                Tell("phone",new{status=_phone,apps});
                _sentRules=rules;_sentPhone=_phone;
            }
        }
        QueueCard();
    }
    private void Balloon(string title,string body,int thread)
    {
        _trayThread=thread;
        try{_tray?.ShowBalloonTip(4000,MessageAlert.Line(title,50),MessageAlert.Line(body,220),Forms.ToolTipIcon.None);}catch{ }
    }
    private void Alert(MessageAlert incoming)
    {
        if(_isolated||InConversation(incoming.Thread)||_book.Get(incoming.Thread) is not { } d||_book.Muted(d.Id)||!_settings.Value.Notify)return;
        var p=_settings.Value;
        var (title,body)=Previews.Message(p.Preview,d.Label,incoming.Preview);
        var icon=p.Preview=="hidden"?null:AlertImages.Contact(_book.PhotoFile(_book.PhotoSource(d)),d.Label);
        var action=p.Preview=="full"?AlertAction.ForMessage(d,incoming,p.Acknowledged):null;
        if(!_alerts.Show(title,body,"conversation/"+d.Id,"m-"+d.Id,d.LastId.ToString("x"),icon,action))
            Balloon(title,body,d.Id);
    }
    private async Task HandleAlert(string key,string text)
    {
        if(_exiting)return;
        var (verb,action)=_alerts.Take(key);
        var prefs=_settings.Value;
        if(action==null||prefs.Preview!="full"){Route(-6);return;}
        if(action.Thread>=0)
        {
            if(!prefs.Notify||prefs.BoundDevice!=action.Device||_book.Get(action.Thread) is not { } d||_book.Muted(d.Id)||
                d.Number!=action.Number||d.Device!=action.Device)return;
        }
        else if(!prefs.Forward||!_feed.Rules().Any(r=>r.App==action.App&&r.Enabled))return;
        if(verb=="copy"&&action.Code!=null){await _clipboard.Write(Handle,action.Code);return;}
        if(verb!="reply"||!action.Reply||string.IsNullOrWhiteSpace(text))return;
        var epoch=_connection.Epoch;
        string via=_connection.State.Via;
        var result=await Task.Run(()=>_connection.Send(text,via,epoch,action.Thread,action.Number));
        if(_exiting)return;
        if(result.State=="submitted")await Acknowledge(action.Thread,action.Visible,epoch);
        else
        {
            Route(action.Thread);
            var detail=result.State=="unknown"?"无法确认这条回复是否已发出，请在 iPhone 上检查。":result.Detail;
            if(PageReady.Task.IsCompletedSuccessfully)Tell("notice",detail);
            else _pendingFailure=detail;
        }
    }
    internal void Route(int destination)
    {
        if(_exiting)return;
        if(_session==null||!_ready||!PageReady.Task.IsCompletedSuccessfully)
        {
            // 右侧手机卡片或通知可能在首屏加载期间再次被点开。保留最后一次明确的目的地。
            if(destination!=-1)_queuedRoute=destination;
            else if(_queuedRoute==-1)_queuedRoute=-6;
            EnsureView();
            return;
        }
        object? target=destination switch
        {
            >=0 when _book.Get(destination)!=null&&!_handlingSend&&!_connection.Sending=>destination,
            -6=>"messages",-2=>"notifications",-3=>"general",-4=>"compose",_=>null
        };
        // 恢复窗口时，旧页面的可见性消息可能比新页面先到。只接受本次跳转后的报告。
        if(target!=null){_chatVisible=false;_routeSequence++;}
        Reveal();
        if(target!=null)Tell("route",new{target,sequence=_routeSequence});
    }
    internal void RequestRoute(int destination)=>Ui(()=>Route(destination));
    internal void DemoPhone(PhoneStatus status){if(_isolated){_phone=status;PublishFeed();}}
}
