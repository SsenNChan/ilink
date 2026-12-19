using Microsoft.Win32;
using System.Xml.Linq;
using Windows.UI.Notifications;

namespace PokeDesk;

// 仅注册当前用户的桌面通知身份。激活链接只支持打开页面，不能注入文字、收件人或发送命令。
internal sealed class DesktopAlerts : IDisposable
{
    internal const string AppId="iLink.Desktop";
    internal const string Protocol="ilink-desktop";
    private ToastNotifier? _notifier;
    internal bool Available=>_notifier!=null;
    private readonly Dictionary<string,HashSet<string>> _tags=[];
    private bool _hasHistory;
    private void Track(string group,string tag)
    {
        if(!_tags.TryGetValue(group,out var tags))_tags[group]=tags=[];
        tags.Add(tag);
    }
    private void IncludeHistory()
    {
        if(_notifier==null||_hasHistory)return;
        try
        {
            // 跨重启只取本应用的分组和标签，不读取正文。首次需要清除提醒时才查询。
            foreach(var alert in ToastNotificationManager.History.GetHistory(AppId))
                if(alert.Group.StartsWith("m-",StringComparison.Ordinal)||alert.Group.StartsWith("n-",StringComparison.Ordinal))
                    Track(alert.Group,alert.Tag);
            _hasHistory=true;
        }
        catch{ }
    }
    private static string IconFile()
    {
        string installed=Path.Combine(AppContext.BaseDirectory,"iLink.ico");
        if(File.Exists(installed))return installed;
        string path=Storage.Current.Icon;
        if(!File.Exists(path))
        {
            using var embedded=typeof(DeskWindow).Assembly.GetManifestResourceStream("PokeDesk.Web.App.ico")!;
            using var f=File.Create(path);embedded.CopyTo(f);
        }
        return path;
    }
    private ToastActivation? _activation;
    private readonly Dictionary<string,(string Group,string Tag,DateTimeOffset Until,AlertAction Action)> _pending=[];
    internal (string Verb,AlertAction? Action) Take(string key)
    {
        var parts=key.Split(':');
        if(parts.Length!=2||parts[0] is not ("reply" or "copy")||
            !_pending.Remove(parts[1],out var item)||item.Until<=DateTimeOffset.UtcNow)return ("",null);
        return (parts[0],item.Action);
    }
    private void Forget(string group,string? tag)
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var key in _pending.Where(x=>x.Value.Until<=now||x.Value.Group==group&&(tag==null||x.Value.Tag==tag))
            .Select(x=>x.Key).ToArray())_pending.Remove(key);
    }
    internal void ExpireActions()=>Forget("",null);
    public void Dispose()
    {
        if(_activation==null)return;
        _activation.Dispose();_pending.Clear();
        ClearPreviews();
    }
    // 卸载时只撤销仍指向本安装位置的当前用户注册。其他副本和用户数据不受影响。
    internal static void Unregister(string file)
    {
        LoginStart.RemoveIfOwned(file);
        using var classes=Registry.CurrentUser.OpenSubKey(@"Software\Classes",true);
        if(classes==null)return;
        bool Owned(string path,string command)
        {
            using var k=classes.OpenSubKey(path);
            return string.Equals(k?.GetValue("") as string,command,StringComparison.OrdinalIgnoreCase);
        }
        if(Owned(Protocol+@"\shell\open\command",$"\"{file}\" \"%1\""))
            classes.DeleteSubKeyTree(Protocol,false);
        string clsid=@"CLSID\"+ToastActivation.Id.ToString("B");
        if(Owned(clsid+@"\LocalServer32",LoginStart.Command(file)))
        {
            classes.DeleteSubKeyTree(clsid,false);
            classes.DeleteSubKeyTree(@"AppUserModelId\"+AppId,false);
        }
    }
    internal void Register(Action<string,string> dispatch)
    {
        try
        {
            var file=Environment.ProcessPath!;
            using var app=Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\"+AppId);
            app.SetValue("DisplayName","iLink");app.SetValue("IconUri",IconFile());
            app.SetValue("ShowInSettings",1,RegistryValueKind.DWord);
            using var protocol=Registry.CurrentUser.CreateSubKey(@"Software\Classes\"+Protocol);
            protocol.SetValue("","URL:iLink");protocol.SetValue("URL Protocol","");
            using var command=protocol.CreateSubKey(@"shell\open\command");
            command.SetValue("",$"\"{file}\" \"%1\"");
            _notifier=ToastNotificationManager.CreateToastNotifier(AppId);
            _activation=new ToastActivation(dispatch);
            try{_activation.Register(app,file);}
            catch{_activation.Dispose();_activation=null;}
        }
        catch{_notifier=null;}
    }
    internal static string Xml(string title,string body,string path,string? icon=null,AlertAction? action=null,string token="")
    {
        static string Plain(string raw)=>Regex.Replace(raw,@"[\x00-\x08\x0b\x0c\x0e-\x1f\ufffe\uffff]","").Trim();
        string preview=MessageAlert.Line(Plain(body),420);
        var binding=new XElement("binding",new XAttribute("template","ToastGeneric"),
            new XElement("text",MessageAlert.Line(Plain(title),80)),
            new XElement("text",new XAttribute("hint-maxLines","4"),preview));
        if(action?.Code is { } code&&!VerificationCode.HasPrompt(preview,code))
            binding.Add(new XElement("text",new XAttribute("placement","attribution"),"Verification code: "+code));
        if(icon!=null)binding.Add(new XElement("image",new XAttribute("placement","appLogoOverride"),
            new XAttribute("hint-crop",path.StartsWith("conversation/")?"circle":"none"),new XAttribute("src",new Uri(icon).AbsoluteUri)));
        var toast=new XElement("toast",new XAttribute("activationType","protocol"),new XAttribute("launch",Protocol+"://"+path),
            new XElement("visual",binding));
        if(action!=null)
        {
            var actions=new XElement("actions");
            XElement Button(string label,string verb)=>new("action",new XAttribute("content",label),
                new XAttribute("activationType","foreground"),new XAttribute("arguments",verb+":"+token));
            if(action.Reply)
            {
                actions.Add(new XElement("input",new XAttribute("type","text"),new XAttribute("id","reply"),new XAttribute("placeHolderContent","回复")));
                var send=Button("发送","reply");send.SetAttributeValue("hint-inputId","reply");actions.Add(send);
            }
            // 正面只保留系统的复制胶囊。系统未能识别时，可从通知的更多菜单手动复制。
            if(action.Code!=null)
            {
                var copy=Button("复制验证码","copy");
                copy.SetAttributeValue("placement","contextMenu");
                actions.Add(copy);
            }
            toast.Add(actions);
        }
        return toast.ToString(SaveOptions.DisableFormatting);
    }
    internal bool Show(string title,string body,string path,string group,string tag,string? icon=null,AlertAction? action=null)
    {
        if(_notifier==null)return false;
        try
        {
            var xml=new Windows.Data.Xml.Dom.XmlDocument();
            Forget(group,tag);
            if(_activation==null)action=null;
            string token=action==null?"":Guid.NewGuid().ToString("N");
            xml.LoadXml(Xml(title,body,path,icon,action,token));
            var until=DateTimeOffset.UtcNow.AddMinutes(action?.Code!=null?10:720);
            var toast=new ToastNotification(xml){Group=group,Tag=tag,ExpirationTime=until};
            _notifier.Show(toast);
            Track(group,tag);
            if(action!=null)_pending[token]=(group,tag,until,action);
            return true;
        }
        catch{return false;}
    }
    internal void Remove(string group,string? tag=null)
    {
        if(_notifier==null)return;
        Forget(group,tag);
        if(tag==null)IncludeHistory();
        _tags.TryGetValue(group,out var tags);
        try
        {
            if(tag==null)
            {
                if(_hasHistory&&tags==null)return;
                ToastNotificationManager.History.RemoveGroup(group,AppId);
                _tags.Remove(group);
            }
            else if(tags?.Contains(tag)==true)
            {
                ToastNotificationManager.History.Remove(tag,group,AppId);
                tags.Remove(tag);
                if(tags.Count==0)_tags.Remove(group);
            }
        }
        catch{ }
    }
    internal void ClearApps(bool previous=false)
    {
        if(previous)IncludeHistory();
        foreach(var key in _tags.Keys.Where(x=>x.StartsWith("n-",StringComparison.Ordinal)).ToArray())Remove(key);
    }
    internal void ClearMessages()
    {
        IncludeHistory();
        foreach(var key in _tags.Keys.Where(x=>x.StartsWith("m-",StringComparison.Ordinal)).ToArray())Remove(key);
        Remove(AppGroup(PhoneFeed.MessagesApp));
    }
    internal void ClearPreviews()
    {
        if(_notifier==null)return;
        try
        {
            ToastNotificationManager.History.Clear(AppId);
            _pending.Clear();_tags.Clear();_hasHistory=true;
        }
        catch{ClearApps(true);ClearMessages();}
    }
    internal static string AppGroup(string app)=>"n-"+Hash.Of(app)[..13];
}
