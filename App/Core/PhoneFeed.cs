using PokeDesk.Bluetooth;

namespace PokeDesk.Core;

internal sealed record AppRule(string App,string Name,bool Enabled=true);
internal static class Previews
{
    internal static (string Title,string Body) Show(string mode,string name,string title,string message)
    {
        if(mode=="hidden")return ("iLink","收到一条新通知");
        if(mode=="sender")return (name,string.IsNullOrWhiteSpace(title)?"收到一条新通知":title);
        return (name,string.Join("\n",new[]{title,message}.Where(v=>!string.IsNullOrWhiteSpace(v))) is {Length:>0} s?s:"收到一条新通知");
    }
    internal static (string Title,string Body) Message(string mode,string sender,string message) =>
        mode switch{"hidden"=>("iLink","收到一条新信息"),"sender"=>(sender,"收到一条新信息"),_=>(sender,message)};
}

// 规则跟随配对设备，仅以 UID 和摘要去重，不保留通知内容。
internal sealed class PhoneFeed(History store)
{
    private string _device="";
    private readonly Dictionary<string,AppRule> _rules=new(StringComparer.OrdinalIgnoreCase);
    private AppRule[]? _sorted;
    // 仅跟踪手机当前仍在展示的通知，不留存标题、正文或验证码。
    private readonly Dictionary<uint,(string App,long At)> _seen=[];
    internal IEnumerable<(AppRule Rule,long At)> VisibleApps()
    {
        return _seen.Values.Where(x=>!IsMessages(x.App)&&_rules[x.App].Enabled)
            .GroupBy(x=>x.App,StringComparer.OrdinalIgnoreCase)
            .Select(g=>(_rules[g.Key],g.Max(x=>x.At)));
    }
    private readonly HashSet<string> _announced=[];
    private readonly Queue<string> _order=[];
    private string Config=>"forward-v1-"+_device;
    private long _since;
    internal const string MessagesApp="com.apple.MobileSMS";
    internal static bool IsMessages(string app)=>app.Equals(MessagesApp,StringComparison.OrdinalIgnoreCase);
    internal bool Known(string app)=>_rules.ContainsKey(app);
    internal void Bind(string device)
    {
        Reset();_device=device;
        _rules.Clear();_sorted=null;_order.Clear();_announced.Clear();
        if(device.Length==0)return;
        foreach(var rule in store.ReadConfig<List<AppRule>>(Config)??[])_rules[rule.App]=rule;
    }
    internal void Reset()
    {
        _seen.Clear();
        _since=DateTimeOffset.Now.AddSeconds(-3).ToUnixTimeMilliseconds();
    }
    internal AppRule[] Rules()=>_sorted??=_rules.Values.Where(x=>!IsMessages(x.App)).OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    private void Save()
    {
        _sorted=null;
        store.SaveConfig(Config,_rules.Values.ToArray());
    }
    internal bool Toggle(string app,bool enabled)
    {
        if(!_rules.TryGetValue(app,out var rule)||IsMessages(app))return false;
        if(rule.Enabled==enabled)return true;
        _rules[app]=rule with{Enabled=enabled};
        Save();
        return true;
    }
    internal bool Accept(MobileNotice notice,Preferences p,bool smsConnected)
    {
        if(!AncsResponse.ValidApp(notice.App)||_device.Length==0)return false;
        if(!_rules.TryGetValue(notice.App,out var rule)||rule.Name!=notice.Name)
        {
            _rules[notice.App]=rule=new AppRule(notice.App,notice.Name,rule?.Enabled??true);
            Save();
        }
        bool known=_seen.ContainsKey(notice.Uid);
        _seen[notice.Uid]=(notice.App,notice.At);
        if(known||notice.Silent||notice.At<_since||!p.Forward||!rule.Enabled||
            IsMessages(notice.App)&&(!p.Notify||smsConnected))return false;
        string key=Hash.Of($"{notice.App}\n{notice.At}\n{notice.Title}\n{notice.Subtitle}\n{notice.Body}");
        if(!_announced.Add(key))return false;
        _order.Enqueue(key);
        if(_order.Count>512)_announced.Remove(_order.Dequeue());
        return true;
    }
    internal void Remove(uint uid)=>_seen.Remove(uid);
}
