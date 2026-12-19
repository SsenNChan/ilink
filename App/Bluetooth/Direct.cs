namespace PokeDesk.Bluetooth;

internal sealed class Direct(Func<string> bound, Action<string> bind, Action wake) : ITransport
{
    public string Via => "bt";
    internal bool PushActive => _notifier?.Live == true;
    internal int EventCount => _notifier?.Events ?? 0;
    internal string Diagnostic { get; private set; } = "initial";
    private Radio? _radio;
    private Notifications? _notifier;
    private readonly MessageBatch _batch=new();
    private bool _basic,_noSent,_noRead;
    private long _lastSentScan;
    private Dictionary<string,Observed> Current=>_batch.Current;
    private readonly HashSet<(string Handle,string Peer,string Identity)> _marked=[];

    private LinkState Status(string code,string name,string detail,bool ready=false) =>
        new(code,name,detail,ready,"bt");
    private async Task<LinkState?> Open(CancellationToken ct)
    {
        var all=await DeviceCatalog.Find(ct);
        string saved=bound();
        if (all.Count==0) return Status("pair","未发现已配对的 iPhone","请打开两端的蓝牙，确认这台电脑已与 iPhone 配对并允许显示信息通知。");
        var device=string.IsNullOrEmpty(saved) ? all.Count==1 ? all[0] : null : all.FirstOrDefault(x=>x.Key==saved);
        if (device==null) return Status("device","需要确认设备",all.Count>1 ? "发现多个蓝牙消息服务。请在设置中选择要使用的 iPhone。" : "之前绑定的 iPhone 不在列表里，请检查配对或在设置中重新选择。");
        if (!device.Allowed) return Status("permission","蓝牙访问受限","请确认 Windows 允许此设备访问蓝牙消息服务。");
        _radio=new Radio();
        await _radio.Open(device,ct);
        if (string.IsNullOrEmpty(saved)) bind(device.Key);
        _notifier=new Notifications(_radio.Address,wake);
        try
        {
            await _notifier.Start(ct);
            await _radio.Protocol.Notify(ct);
            Diagnostic="mns-requested";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Diagnostic="poll-only:"+e.GetType().Name+"/"+e.HResult.ToString("X8");
            _notifier.Dispose(); _notifier=null;
        }
        return null;
    }

    public async Task<Snapshot> ReadAsync(CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(_radio==null ? 25 : 13));
        var token=budget.Token;
        try
        {
            if (_radio is null && await Open(token) is LinkState state) return Snapshot.Empty(state);
            var map=_radio!.Protocol;
            byte[] xml;
            try { xml=await map.List(token,_basic); }
            catch(ObexException ex) when (!_basic && ex.Code is 0xc0 or 0xc6 or 0xd1)
            {
                _basic=true;
                xml=await map.List(token,true);
            }
            var selected=MapText.Filter(xml);
            bool scanSent=!_noSent&&(_lastSentScan==0||Environment.TickCount64-_lastSentScan>=12000);
            if(scanSent)
            {
                try
                {
                    selected.AddRange(MapText.Filter(await map.List(token,_basic,"sent"),true));
                    _lastSentScan=Environment.TickCount64;
                }
                catch(ObexException){_noSent=true;}
            }
            var (fresh,more,moreSent)=await _batch.Read(selected,scanSent,map.ReadBody,token);
            if(moreSent)_lastSentScan=0;
            if(more)wake();
            _marked.RemoveWhere(key=>!Current.TryGetValue(key.Handle,out var now)||now.Identity!=key.Identity||now.Peer!=key.Peer||now.Read==true);
            var detail=PushActive ? "iPhone 已连接，正在接收蓝牙消息通知。" : "iPhone 已连接，正在定时刷新消息。";
            return new Snapshot(Status("ready","蓝牙直连",detail,true),fresh);
        }
        catch(Exception ex) when (!ct.IsCancellationRequested)
        {
            string stage=_radio?.Stage ?? "device";
            Diagnostic=stage+"/"+ex.GetType().Name+"/"+ex.HResult.ToString("X8")+(ex is ObexException oe ? "/"+oe.Code.ToString("X2") : "");
            Release();
            return Snapshot.Empty(ex switch
            {
                ObexException { Code:0xc3 or 0xc1 } => Status("denied","iPhone 未授权","在 iPhone「设置 → 蓝牙」中轻点这台电脑旁的信息按钮，打开「显示通知」或「显示信息通知」。"),
                _ when (ex.HResult & 0xffff) is 10048 or 10064 or 10061 => Status("occupied","蓝牙通道被占用","请退出占用蓝牙消息通道的应用后重连。"),
                UnauthorizedAccessException => Status("permission","蓝牙权限受限","请检查 iPhone 的蓝牙信息通知权限和电脑配对状态。"),
                _ when ex is OperationCanceledException or TimeoutException => Status("timeout","等待 iPhone 响应","请将 iPhone 靠近电脑，并检查两端的蓝牙。稍后将自动重试。"),
                _ => Status("offline","正在等待 iPhone","请确认 iPhone 在附近且已打开蓝牙。草稿已留在此电脑，恢复后请手动发送。")
            });
        }
    }
    public async Task<bool> SetReadAsync(Observed item,CancellationToken ct)
    {
        if(_noRead||_radio==null||item.Mine||!Current.TryGetValue(item.Handle,out var now)||
            item.Peer!=now.Peer||item.Identity!=now.Identity)return false;
        var key=(item.Handle,item.Peer,item.Identity);
        if(now.Read==true||_marked.Contains(key))return true;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(4500);
        try
        {
            await _radio.Protocol.MarkRead(item.Handle,budget.Token);
            _marked.Add(key);
            return true;
        }
        catch(ObexException ex)
        {
            if(ex.Code is 0xc1 or 0xc3 or 0xc5 or 0xd1)_noRead=true;
            return false;
        }
        catch{Release();wake();return false;}
    }
    public async Task<Result> SendAsync(string number,string body,CancellationToken ct)
    {
        byte[] message=MapText.Compose(body,number);
        var map=_radio?.Protocol;
        if (map is null) return Result.No("iPhone 未连接，没有发送。");
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        ct.ThrowIfCancellationRequested();
        try
        {
            await map.Push(message,budget.Token);
            return new Result("submitted","iPhone 已接受该消息，尚未确认对方收到。");
        }
        catch(ObexException ex)
        {
            Diagnostic=$"push/OBEX/{ex.Code:X2}";
            Release();
            return Result.No($"iPhone 拒绝了请求（{ex.Code:X2}），请核对手机后再决定是否重发。");
        }
        catch(Exception e)
        {
            Diagnostic=$"push/{e.GetType().Name}/{e.HResult:X8}";
            Release();
            return Result.Unknown;
        }
    }
    private void Release()
    {
        _notifier?.Dispose(); _notifier=null;
        _radio?.Dispose(); _radio=null;
        _batch.Clear();_marked.Clear();_lastSentScan=0;_basic=_noRead=_noSent=false;
    }
    public async ValueTask DisposeAsync()
    {
        if (_radio?.Stage=="ready")
        {
            using var stop=new CancellationTokenSource(900);
            try { await _radio.Protocol.Disconnect(stop.Token); } catch { }
        }
        Release();
    }
}
