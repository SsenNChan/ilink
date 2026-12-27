using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using PokeDesk.Bluetooth;

namespace PokeDesk;

// 卡片没有通知标题、推送正文或短信正文的字段。
internal record RecentItem(string Label,long At,int Thread=-1,int Unread=0,string App="",string? Photo=null)
{
    internal string Summary=>Unread>0?$"{Unread} 条未读":DateTimeOffset.FromUnixTimeMilliseconds(At).ToLocalTime().ToString("M月d日 HH:mm");
    internal static List<RecentItem> Merge(IEnumerable<Dialog> threads,PhoneFeed feed,Preferences p,Func<Dialog,string> photo)
    {
        bool hidden=p.Preview=="hidden";
        var sms=threads.Where(d=>p.Notify&&!d.Muted&&d.LastId!=0)
            .Select(d=>(d.At,Thread:(Dialog?)d,App:(AppRule?)null));
        var apps=feed.VisibleApps().Where(_=>p.Forward)
            .Select(x=>(x.At,Thread:(Dialog?)null,App:(AppRule?)x.Rule));
        return sms.Concat(apps).OrderByDescending(x=>x.At).Take(3)
            .Select(x=>x.Thread is { } d?
                new RecentItem(hidden?"短信":d.Label,d.At,d.Id,d.Unread,Photo:hidden?null:photo(d)):
                new RecentItem(hidden?"通知":x.App!.Name,x.At,App:hidden?"":x.App!.App)).ToList();
    }
}
internal record PanelModel(string Phone,bool Connected,int? Battery,int Unread,List<RecentItem> Recent);

// 现有 Windows 面板由 Microsoft.YourPhone 注册。只借用它已生成的本地卡片，不更改注册、策略或应用程序文件。
internal sealed class StartPanel(string path,string backup,Func<string,(byte[] Bytes,string Mime)?>? readPhoto=null,
    Func<string,string?>? appIcon=null,Action? changed=null) : IDisposable
{
    internal static StartPanel Desktop(Inbox book,Action changed)=>new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages",PhoneLink.Family,"LocalState","StartMenu","StartMenuCompanion.json"),
        Storage.Current.Backup,book.PhotoFile,changed:changed);
    private const string Marker="iLink.local.v1";
    private static readonly byte[] Entropy=Encoding.UTF8.GetBytes(Marker);
    private static JsonObject Action(string label,string dest)=>new()
    {
        ["type"]="Action.OpenUrl",["title"]=label,["url"]=DesktopAlerts.Protocol+"://"+dest
    };
    private static bool SystemDark()=>Microsoft.Win32.Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",1) is int x&&x==0;
    private static string Symbol(string name,bool dark,int? level=null)
    {
        using var bitmap=new Bitmap(80,80,PixelFormat.Format32bppPArgb);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var ink=new SolidBrush(dark?Color.White:Color.FromArgb(36,36,36));
        if(name=="messages")
        {
            using var pen=new Pen(ink,5){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            using var bubble=new GraphicsPath();
            bubble.AddArc(7,6,66,65,159,313);bubble.AddLine(28,69,7,74);bubble.CloseFigure();
            g.DrawPath(pen,bubble);
            g.DrawLine(pen,27,32,53,32);g.DrawLine(pen,27,45,44,45);
        }
        else if(name=="battery")
        {
            using var pen=new Pen(ink,4){LineJoin=LineJoin.Round};
            g.DrawRectangle(pen,5,22,61,36);g.FillRectangle(ink,71,33,5,14);
            if(level is int power)g.FillRectangle(ink,10,27,51*Math.Clamp(power,0,100)/100f,26);
            else {g.DrawLine(pen,28,33,42,47);g.DrawLine(pen,28,47,42,33);}
        }
        else if(name=="offline")
        {
            using var pen=new Pen(ink,5){StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawEllipse(pen,10,10,60,60);g.DrawLine(pen,28,40,52,40);
        }
        else if(name=="ready")
        {
            g.FillEllipse(Brushes.ForestGreen,8,8,64,64);
            using var tick=new Pen(Color.White,5){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            g.DrawLines(tick,new Point[]{new(24,41),new(35,52),new(57,29)});
        }
        else
        {
            using var font=new Font("Segoe Fluent Icons",64,FontStyle.Regular,GraphicsUnit.Pixel);
            using var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
            g.DrawString(name switch{"compose"=>"\uE70F","notifications"=>"\uEA8F",_=>"\uE702"},font,ink,new RectangleF(0,0,80,80),fmt);
        }
        using var data=new MemoryStream();bitmap.Save(data,ImageFormat.Png);
        return "data:image/png;base64,"+Convert.ToBase64String(data.ToArray());
    }
    private static void Clean(JsonNode node)
    {
        if(node is JsonObject obj)
        {
            obj.Remove("tooltip");
            if(obj["selectAction"]!=null)obj.Remove("selectAction");
            foreach(var pair in obj)if(pair.Value!=null)Clean(pair.Value);
        }
        else if(node is JsonArray a)foreach(var entry in a)if(entry!=null)Clean(entry);
    }
    // 读取本机保留的原始布局。只改内容和跳转，沿用手机图层、分栏、弹性留白与列表样式。
    internal JsonObject Build(PanelModel model,JsonObject original,bool dark)
    {
        var card=original.DeepClone().AsObject();
        var body=card["body"]!.AsArray();
        var scroll=body.First(n=>n?["customStyle"]?.ToString()=="scroll")!["items"]!.AsArray();
        var tools=scroll.First(n=>n?["columns"] is JsonArray columns&&columns.Count>=2&&
            columns[1]?["items"]?[0]?["customStyle"]?.ToString()=="list")!;
        var rows=tools["columns"]![1]!["items"]![0]!["items"]!.AsArray();
        var source=rows[0]!.DeepClone();
        Clean(source);
        string device=string.IsNullOrWhiteSpace(model.Phone)?"iPhone":MessageAlert.Line(model.Phone,48);
        Clean(body);
        card["speak"]="iLink";
        card["companionProperties"]=new JsonObject{["tag"]=Marker,["correlationId"]=Guid.NewGuid().ToString()};
        body[0]!["columns"]![1]!["selectAction"]=Action(device,"messages");
        body.First(n=>n?["type"]?.ToString()=="TextBlock")!["text"]=device;
        var status=body.OfType<JsonObject>().First(n=>n["columns"] is JsonArray cols&&cols.Count==5)["columns"]!;
        for(int i=0;i<3;i++)
        {
            var cell=status[i+1]!["items"]![0]!["items"]![0]!;
            var image=cell["columns"]![0]!["items"]![0]!;
            string label=i==2?model.Battery is int power?$"电量 {power}%":"电量未知":
                (i==1?"蓝牙":"")+(model.Connected?"已连接":"未连接");
            image["url"]=Symbol(i switch{0=>model.Connected?"ready":"offline",1=>"bluetooth",_=>"battery"},dark,model.Battery);
            image["altText"]=label;
            cell["selectAction"]=Action(label,"settings");
        }
        string messages=Symbol("messages",dark),bell=Symbol("notifications",dark);
        JsonNode Row(string label,string route,string icon,string? detail=null)
        {
            var row=source.DeepClone();
            var columns=row["columns"]!;
            var image=columns[1]!["items"]![0]!;
            image["url"]=icon;image["altText"]=label;
            if(detail!=null)
            {
                image["width"]="30px";
                columns[2]!["width"]="12px";
            }
            var text=columns[3]!["items"]!.AsArray();
            while(text.Count>1)text.RemoveAt(text.Count-1);
            text[0]!["text"]=label;text[0]!["maxLines"]=1;
            if(detail!=null)text.Add(new JsonObject{["type"]="TextBlock",["text"]=detail,["spacing"]="none",["isSubtle"]=true,["size"]="Small",["maxLines"]=1});
            row["selectAction"]=Action(label,route);
            return row;
        }
        rows.Clear();
        rows.Add(Row(model.Unread>0?$"短信（{model.Unread}）":"短信","messages",messages));
        rows.Add(Row("新建信息","compose",Symbol("compose",dark)));
        rows.Add(Row("通知设置","notifications",bell));
        // 保留模板自带的最近活动区及弹性间距。
        var recentHost=scroll.Last()!["items"]![0]!;
        var content=recentHost["items"]!.AsArray();
        content.Clear();
        if(model.Recent.Count>0)
        {
            content.Add(new JsonObject{["type"]="Container",["spacing"]="Medium"});
            var recent=tools.DeepClone();
            var box=recent["columns"]![1]!["items"]![0]!;
            box["title"]="最近";
            var recentRows=box["items"]!.AsArray();recentRows.Clear();
            foreach(var item in model.Recent)
            {
                bool sms=item.Thread>=0;
                var icon=RecentImage(item)??(sms?messages:bell);
                recentRows.Add(Row(item.Label,sms?"conversation/"+item.Thread:"notifications",icon,item.Summary));
            }
            content.Add(recent);
        }
        var actions=new JsonArray();
        foreach(var (label,dest) in new[]{("打开 iLink","messages"),("iLink 设置","settings")})
        {
            var a=Action(label,dest);a["category"]="settings";a["fontFamily"]="Segoe Fluent Icons";a["glyph"]=dest=="messages"?"\uE8BD":"\uE713";actions.Add(a);
        }
        if(original["companionActions"] is JsonArray previous)
            foreach(var node in previous)
                if(node?["url"]?.GetValue<string>() is { } url&&url.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase))actions.Add(node.DeepClone());
        card["companionActions"]=actions;
        if(card.ToJsonString().Contains("ms-phone:",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("原始卡片含有未识别的手机连接操作。");
        return card;
    }
    private string? RecentImage(RecentItem item)
    {
        if(item.Photo==null&&item.App.Length==0)return null;
        try
        {
            byte[]? bytes=null;
            if(item.Photo is {Length:>0})bytes=readPhoto?.Invoke(item.Photo)?.Bytes;
            if(item.App.Length>0&&(appIcon??AlertImages.Application)(item.App) is { } file)bytes=File.ReadAllBytes(file);
            if(item.Thread<0&&bytes==null)return null;
            return AlertImages.Thumbnail(bytes,item.Thread>=0?item.Label:null,96);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException){return null;}
    }
    private Microsoft.Win32.SafeHandles.SafeFileHandle? _guard;
    private FileSystemWatcher? _watch;
    private void Watch()
    {
        if(_watch!=null||changed==null)return;
        FileSystemWatcher? watcher=null;
        try
        {
            watcher=new FileSystemWatcher(Path.GetDirectoryName(path)!,Path.GetFileName(path))
            {
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite
            };
            void Wake(object sender,FileSystemEventArgs e)=>changed();
            watcher.Changed+=Wake;watcher.Created+=Wake;watcher.Renamed+=Wake;watcher.Deleted+=Wake;
            watcher.EnableRaisingEvents=true;
            _watch=watcher;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {watcher?.Dispose();} // 目录变化期间仍有定时核对。
    }
    private void Unlock()
    {
        _guard?.Dispose();_guard=null;
    }
    public void Dispose()=>Release();
    private void Release()
    {
        Unlock();
        _watch?.Dispose();_watch=null;
    }
    // 仅持有自己刚写入并核对过的卡片。开始菜单仍可读，关闭开关或结束进程时自动解除写保护。
    private string Protect()
    {
        if(_guard!=null)return "ready";
        var handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(!File.ReadAllBytes(path).AsSpan().SequenceEqual(_lastCard))return "retry";
            _guard=handle;
            return "ready";
        }
        finally{if(_guard!=handle)handle.Dispose();}
    }
    private bool Atomic(string target,byte[] data,byte[]? expected=null)
    {
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,data);
            if(expected!=null)
            {
                if(!File.ReadAllBytes(target).AsSpan().SequenceEqual(expected))return false;
                // 图片与临时文件准备完毕后才放开旧卡片，原子替换时没有半写入的 JSON。
                Unlock();
            }
            try{File.Move(temp,target,true);}
            catch(UnauthorizedAccessException) when(expected!=null){return false;}
            return true;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    private static bool Ours(JsonObject source)=>source["companionProperties"]?["tag"]?.GetValue<string>()==Marker;
    private static bool IsOriginal(JsonObject source)=>source["type"]?.GetValue<string>()=="AdaptiveCard"&&
        source["body"] is JsonArray&&source["companionProperties"]!=null&&source.ToJsonString().Contains("ms-phone:",StringComparison.OrdinalIgnoreCase);
    private static JsonObject? Parse(byte[] data)
    {
        ReadOnlySpan<byte> bytes=data;
        if(bytes.StartsWith(new byte[]{0xef,0xbb,0xbf}))bytes=bytes[3..];
        return JsonNode.Parse(bytes) as JsonObject;
    }
    private JsonObject? _template;
    private string _written="";
    private byte[]? _lastCard;
    internal string Update(PanelModel? model)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length is <=0 or >4194304)return "unavailable";
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return "unavailable";
            if(model!=null)Watch();
            var current=File.ReadAllBytes(path);
            bool unchanged=_lastCard!=null&&current.AsSpan().SequenceEqual(_lastCard);
            if(!unchanged)Unlock();
            var card=unchanged?null:Parse(current);
            if(!unchanged&&card==null)return "unavailable";
            bool ours=unchanged||Ours(card!);
            if(model==null)
            {
                if(ours&&(_lastCard==null||unchanged)&&File.Exists(backup))
                {
                    var prior=ProtectedData.Unprotect(File.ReadAllBytes(backup),Entropy,DataProtectionScope.CurrentUser);
                    if(Parse(prior) is not JsonObject saved||!IsOriginal(saved))return "unavailable";
                    if(!Atomic(path,prior,current))return "retry";
                }
                return "off";
            }
            bool dark=SystemDark();
            var icons=model.Recent.Where(x=>x.App.Length!=0).Select(x=>File.Exists(AlertImages.IconPath(x.App)));
            string hash=Hash.Of(JsonSerializer.Serialize(new{model,dark,icons}));
            if(unchanged&&hash==_written)return Protect();
            // 收到新版微软模板后先验证布局，成功后再更新备份。内容相同也要重新接管被替换的卡片。
            JsonObject? template;
            if(!ours)
            {
                if(!IsOriginal(card!))return "unavailable";
                template=card;
            }
            else
            {
                if(!File.Exists(backup))return "unavailable";
                template=_template??Parse(ProtectedData.Unprotect(File.ReadAllBytes(backup),Entropy,DataProtectionScope.CurrentUser));
                if(template==null||!IsOriginal(template))return "unavailable";
            }
            var data=JsonSerializer.SerializeToUtf8Bytes(Build(model,template!,dark));
            if(!ours)Atomic(backup,ProtectedData.Protect(current,Entropy,DataProtectionScope.CurrentUser));
            if(!Atomic(path,data,current))return "retry";
            _template=template;_lastCard=data;_written=hash;
            return Protect();
        }
        catch(IOException e) when((e.HResult&0xffff) is 32 or 33){return "retry";}
        catch(Exception){return "unavailable";}
        finally
        {
            if(model==null)
            {
                Release();
                _template=null;_written="";_lastCard=null;
            }
        }
    }
}

internal sealed partial class DeskWindow
{
    private StartPanel? _panel;
    private readonly DispatcherTimer _cardTimer=new(){Interval=TimeSpan.FromMilliseconds(480)};
    private readonly DispatcherTimer _cardCheck=new(){Interval=TimeSpan.FromSeconds(30)};
    private string _panelState="";
    private Task<string> _cardWork=Task.FromResult("");
    private void QueueCard()
    {
        if(_isolated||_exiting||_feed==null||_session==null)return;
        if(_panel==null)
        {
            _panel=StartPanel.Desktop(_book,()=>Ui(QueueCard));
            _cardTimer.Tick+=(_,_)=>{_cardTimer.Stop();WriteCard();};
            _cardCheck.Tick+=(_,_)=>{_cardCheck.Stop();QueueCard();};
        }
        if(!_settings.Value.StartPanel&&_panelState=="off"&&_cardWork.IsCompleted)return;
        if(!_cardTimer.IsEnabled)_cardTimer.Start();
    }
    private void WriteCard()
    {
        if(_panel==null||_exiting)return;
        if(!_cardWork.IsCompleted){QueueCard();return;}
        var p=_settings.Value;
        var model=p.StartPanel?new PanelModel(_phone.Name,_phone.Code=="ready"||_connection.State.Ready,_phone.Battery,_badge,
            RecentItem.Merge(_book.VisibleRows(),_feed,p,_book.PhotoSource)):null;
        // 卡片解析、GDI 和磁盘写入放在后台串行完成。
        var panel=_panel;
        _cardWork=Task.Run(()=>panel.Update(model));
        _=ObserveCard(_cardWork);
    }
    private int _cardRetry;
    private async Task ObserveCard(Task<string> task)
    {
        string state=await task;
        if(_exiting||task!=_cardWork)return;
        _cardCheck.Stop();
        _cardRetry=state=="retry"?Math.Min(6,_cardRetry+1):0;
        if(_settings.Value.StartPanel||_cardRetry>0)
        {
            _cardCheck.Interval=TimeSpan.FromSeconds(_cardRetry==0?30:Math.Min(30,1<<(_cardRetry-1)));
            _cardCheck.Start();
        }
        if(_panelState!=state){_panelState=state;Tell("panelState",state);}
    }
    private async Task StopCard()
    {
        _cardTimer.Stop();_cardCheck.Stop();
        var panel=_panel;
        if(panel==null)return;
        await _cardWork.ConfigureAwait(false);
        await Task.Run(async ()=>{
            using(panel)
                for(int i=0;i<4;i++)
                {
                    if(panel.Update(null)!="retry"||i==3)break;
                    await Task.Delay(100*(1<<i)).ConfigureAwait(false);
                }
        }).ConfigureAwait(false);
    }
}
