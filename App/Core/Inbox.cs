using PokeDesk.Bluetooth;

namespace PokeDesk.Core;

// 会话编号在本机生成，与号码和手机句柄无关。目录、联系人、草稿与正文分别加密。
internal sealed record Dialog(int Id,string Device,string Number,string Name="",long At=0,string Preview="",bool Mine=false,
    int Pinned=0,bool Muted=false,bool ManualUnread=false,long[]? Unseen=null,bool HasDraft=false,
    bool HasPhoto=false,long LastId=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? Link=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool FixedReply=false)
{
    [System.Text.Json.Serialization.JsonIgnore] internal int Unread=>Math.Max(ManualUnread?1:0,Unseen?.Length??0);
    [System.Text.Json.Serialization.JsonIgnore] internal string Label=>Name.Length>0?Name:Address.Display(Number);
}
internal sealed record InboxIndex(int Active,List<Dialog> Rows);
internal sealed record CurrentDialog(int Id,string Device);
internal sealed record SearchHit(int Thread,long Id,long At,string Body);
internal sealed partial class Inbox
{
    private long _keepFrom=long.MinValue;
    private readonly History _root;
    private object Sync=>_root.Sync;
    private readonly Dictionary<int,Dialog> _items=[];
    private readonly Dictionary<int,string> _photos=[];
    private string _device;
    private int _active=-1;
    private int _next=1;
    private int _savedActive=-1;
    private Dialog[]? _ordered;
    private readonly Dictionary<string,int> _byNumber=new(StringComparer.Ordinal);
    private readonly Dictionary<int,int> _photoVersions=[];
    private void MapNumbers()
    {
        _byNumber.Clear();
        foreach(var item in _items.Values)
            if(item.Device==_device)_byNumber.TryAdd(Address.Key(item.Number),item.Id);
        RebuildLinks();
    }
    private void RememberActive()
    {
        if(_savedActive==_active)return;
        _root.SaveConfig("current-dialog",new CurrentDialog(_active,_device));_savedActive=_active;
    }
    internal bool FirstRun {get;}
    internal Inbox(History root,string device)
    {
        _root=root;
        _device=device;
        var index=root.Dialogs;
        FirstRun=index==null;
        if(index==null)
        {
            var cached=root.LegacyContact(device);
            if(root.Count!=0||root.Draft.Length!=0||cached!=null)
            {
                // 早期单会话数据库没有索引。没有原号码时保留只读记录，避免发给错误的联系人。
                var contact=cached?.Card;
                var last=root.Get("",1,out _).LastOrDefault();
                _items.Add(0,new(0,device,cached?.Number??"旧版会话",contact?.Name??"",last?.At??0,
                    MessageAlert.Line(last?.Body??"",160),last?.Mine??false,HasDraft:root.Draft.Length>0,
                    HasPhoto:contact?.Photo.Length>0,LastId:last?.Id??0));
                _active=0;
                if(contact?.Photo.Length>0)_photos[0]=contact.Photo;
            }
            Save();
        }
        else
        {
            foreach(var row in index.Rows)
            {
                if(row.Id<0||Address.Incoming(row.Number)!=row.Number)throw new InvalidDataException("本地会话地址无效。");
                _items.Add(row.Id,row);
                _next=Math.Max(_next,checked(row.Id+1));
            }
            var saved=root.ReadConfig<CurrentDialog>("current-dialog");
            _active=saved?.Device==device?saved.Id:index.Active;
            _savedActive=_active;
            if(Active==null)_active=Rows().FirstOrDefault()?.Id??-1;
            if(Active is { } restored)Refresh(restored.Id,true);
            // 旧版本可能把带姓名的点回存成未打开会话的最后一条预览。
            foreach(var row in index.Rows)
                if(row.Id!=_active&&row.Device==device&&!row.Mine&&TapbackNotice.Parse(row.Preview,row.Label) is {Named:true})
                    Refresh(row.Id);
        }
        MapNumbers();
    }
    private void Save()
    {
        _ordered=null;
        _root.SaveDialogs(new InboxIndex(_active,_items.Values.ToList()));
        RememberActive();
    }
    internal string Device {get{lock(Sync)return _device;}}
    internal int ActiveId {get{lock(Sync)return _active;}}
    internal Dialog? Active {get{lock(Sync)return Get(_active);}}
    internal History Current {get{lock(Sync)return _active>=0?_root.For(_active):_root;}}
    internal History Store(int id)
    {
        lock(Sync)return Get(id)!=null?_root.For(id):throw new InvalidOperationException("会话已切换。");
    }
    internal Dialog? Get(int id)
    {
        lock(Sync)return _items.TryGetValue(id,out var x)&&x.Device==_device?x:null;
    }
    internal Dialog[] Rows()
    {
        lock(Sync)return _ordered??=_items.Values.Where(d=>d.Device==_device)
            .OrderBy(x=>x.Pinned==0?int.MaxValue:x.Pinned).ThenByDescending(x=>x.At).ThenByDescending(x=>x.Id).ToArray();
    }
    internal void Bind(string device,Func<bool>? current=null)
    {
        lock(Sync)
        {
            if(device==_device||current?.Invoke()==false)return;
            if(_device.Length==0&&device.Length>0)
                foreach(var d in Rows())_items[d.Id]=d with{Device=device};
            _device=device;_ordered=null;_photos.Clear();_contacts=null;_lastImport=null;MapNumbers();
            if(Active==null)_active=Rows().FirstOrDefault()?.Id??-1;
            Save();
        }
    }
    private Dialog Register(string number,string name)
    {
        string key=Address.Key(number);
        if(_byNumber.TryGetValue(key,out var existing))return _items[existing];
        var item=new Dialog(_next++,_device,number,ContactCard.CleanName(name));
        _byNumber[key]=item.Id;
        _items[item.Id]=item;_ordered=null;
        return item;
    }
    internal Dialog Ensure(string address,string name="")
    {
        string number=Address.Incoming(address)??throw new ArgumentException("收件人无效。");
        lock(Sync)
        {
            int previous=_items.Count;
            var item=Register(number,name);
            if(_items.Count!=previous){LinkContacts();Save();}
            return _items[item.Id];
        }
    }
    internal void PersistSelection()
    {
        lock(Sync)RememberActive();
    }
    internal int ReleaseIdlePages()
    {
        lock(Sync)
        {
            _photos.Clear();
            return _root.ReleaseIdlePages();
        }
    }
    internal bool Select(int id,bool deferSelection=false)
    {
        lock(Sync)
        {
            if(Get(id) is not { } d)return false;
            _active=id;
            bool changed=false;
            foreach(int member in Members(id))
                if(_items[member] is {ManualUnread:true} marked)
                {_items[member]=marked with{ManualUnread=false};changed=true;}
            Refresh(id,false);
            if(changed||!ReferenceEquals(d,_items[id]))Save();
            else if(!deferSelection)RememberActive();
            return true;
        }
    }
    internal string DraftLine(Dialog d)
    {
        lock(Sync)
        {
            if(!d.HasDraft||d.Device!=_device)return "";
            int id=_items[d.Id].HasDraft?d.Id:Members(d.Id).FirstOrDefault(i=>_items[i].HasDraft,d.Id);
            return _root.DraftLine(id);
        }
    }
    internal void Draft(int id,string body)
    {
        lock(Sync)
        {
            if(Get(id) is not { } d)return;
            var store=_root.For(id);
            if(store.Draft==body&&d.HasDraft==(body.Length>0))return;
            store.Draft=body;
            // 更新摘要的引用，切走时只重发这一行。草稿正文只在独立的加密配置中保存。
            _items[id]=d with{HasDraft=body.Length>0};
            _ordered=null;
            if(d.HasDraft!=(body.Length>0))Save();
        }
    }
    internal bool Modify(int id,string action,int before=-1)
    {
        lock(Sync)
        {
            if(Get(id) is not { } d)return false;
            if(action is "pin" or "unpin" or "move")
            {
                var pinned=VisibleRows().Where(x=>x.Pinned>0&&!Related(x.Id,id)).ToList();
                foreach(int member in Members(id))_items[member]=_items[member] with{Pinned=0};
                if(action!="unpin")
                {
                    int pos=pinned.FindIndex(x=>Related(x.Id,before));
                    pinned.Insert(pos<0?pinned.Count:pos,d);
                }
                for(int i=0;i<pinned.Count;i++)
                    foreach(int member in Members(pinned[i].Id))_items[member]=_items[member] with{Pinned=i+1};
            }
            else
            {
                if(action=="mute")
                {
                    bool muted=!Muted(id);
                    foreach(int member in Members(id))_items[member]=_items[member] with{Muted=muted};
                }
                else if(action=="unread")_items[id]=d with{ManualUnread=true};
                else return false;
            }
            Save();return true;
        }
    }
    internal bool Seen(int id,IReadOnlySet<long>? visible)=>Seen(id,visible,out _);
    internal bool Seen(int id,IReadOnlySet<long>? visible,out int[] targets)
    {
        lock(Sync)
        {
            if(Get(id)==null){targets=[];return false;}
            // 打开会话一次清除所有地址的本地未读。通知快捷回复只确认该通知列出的消息。
            targets=visible==null?Members(id):[id];
            bool changed=false;
            foreach(int member in targets)
            {
                var d=_items[member];
                if(d.Unread==0)continue;
                long[] remaining=visible==null?[]:(d.Unseen??[]).Where(x=>!visible.Contains(x)).ToArray();
                if(remaining.Length==(d.Unseen?.Length??0)&&(!d.ManualUnread||visible!=null))continue;
                _items[member]=d with{Unseen=remaining,ManualUnread=visible!=null&&d.ManualUnread};
                changed=true;
            }
            if(changed)Save();
            return changed;
        }
    }
    internal void RefreshSent(int editor,int target)
    {
        lock(Sync)
        {
            if(editor==target){Refresh(target);return;}
            // 即使新发件排在已同步的消息之前，仍须保存编辑器清空后的草稿标记。
            Refresh(editor,false);
            Refresh(target,false);
            Save();
        }
    }
    internal void Refresh(int id,bool save=true)
    {
        lock(Sync)
        {
            if(Get(id) is not { } d)return;
            var store=_root.For(id);
            var last=store.Get("",1,out _).LastOrDefault();
            var unseen=d.Unseen;
            if(unseen?.Any(store.IsTapbackRow)==true)unseen=unseen.Where(id=>!store.IsTapbackRow(id)).ToArray();
            var update=d with{At=last?.At??0,Preview=MessageAlert.Line(last?.Body??"",160),Unseen=unseen,
                Mine=last?.Mine??false,LastId=last?.Id??0,HasDraft=store.Draft.Length>0};
            if(d==update)return;
            _items[id]=update;_ordered=null;
            if(save)Save();
        }
    }
    // 只向前端传递当前设备的本地资源路径，照片由可见的 img 按需读取。
    internal string PhotoSource(Dialog? row)
    {
        lock(Sync)
        {
            if(row==null||row.Device!=_device||Get(row.Id) is not { } saved)return "";
            int id=saved.HasPhoto?row.Id:saved.Link!=null?Members(row.Id).FirstOrDefault(i=>_items[i].HasPhoto,-1):-1;
            return id<0?"":$"/avatar/{id}/{_photoVersions.GetValueOrDefault(id)}";
        }
    }
    internal (byte[] Bytes,string Mime)? PhotoFile(string path)
    {
        var parts=path.Split('/');
        if(parts.Length!=4||parts[0]!=""||parts[1]!="avatar"||!int.TryParse(parts[2],out int id))return null;
        string data;
        lock(Sync)
        {
            if(path!=PhotoSource(Get(id)))return null;
            data=Photo(id);
        }
        return DecodePhoto(data);
    }
    internal static (byte[] Bytes,string Mime)? DecodePhoto(string data)
    {
        string mime=data.StartsWith("data:image/png;base64,",StringComparison.Ordinal)?"image/png":
            data.StartsWith("data:image/jpeg;base64,",StringComparison.Ordinal)?"image/jpeg":"";
        if(mime==""||data.Length>2050000)return null;
        try
        {
            var bytes=Convert.FromBase64String(data[(data.IndexOf(',')+1)..]);
            return (bytes,mime);
        }
        catch(FormatException){return null;}
    }
    internal string Photo(int id)
    {
        lock(Sync)
        {
            if(Get(id) is not {HasPhoto:true} d)return "";
            if(_photos.TryGetValue(id,out var hit))return hit;
            return _photos[id]=id==0?_root.Contact(_device)?.Photo??"":_root.ReadConfig<string>("photo:"+id)??"";
        }
    }
    internal bool SetName(int id,string device,string name)
    {
        name=ContactCard.CleanName(name);
        lock(Sync)
        {
            if(name.Length==0||device!=_device||Get(id) is not { } d||d.Name==name)return false;
            return SetContact(id,device,new(name,Photo(id)));
        }
    }
    internal bool SetContact(int id,string device,ContactCard contact)
        =>SetContacts(device,[(id,contact)]);
    internal bool SetContacts(string device,IEnumerable<(int Id,ContactCard Card)> contacts)
    {
        lock(Sync)
        {
            if(device!=_device)return false;
            bool changed=false;
            foreach(var (id,card) in contacts)
                if(Get(id) is { } d)changed|=UpdateContact(d,device,card);
            if(changed)Save();
            return changed;
        }
    }
    private bool UpdateContact(Dialog d,string device,ContactCard contact)
    {
        int id=d.Id;
        bool imageChanged=Photo(id)!=contact.Photo;
        if(d.Name==contact.Name&&!imageChanged)return false;
        if(id==0)_root.SaveContact(device,contact,d.Number);
        else if(imageChanged)_root.SaveConfig("photo:"+id,contact.Photo);
        if(imageChanged)
        {
            _photos[id]=contact.Photo;
            _photoVersions[id]=_photoVersions.GetValueOrDefault(id)+1;
        }
        _items[id]=d with{Name=contact.Name,HasPhoto=contact.Photo.Length>0};
        return true;
    }

    internal sealed record Batch(int Thread,List<Entry> Added,bool Changed,Dictionary<long,List<Observed>> Handles,bool ContentChanged);
    private sealed record Imported(MapListing Listing,Batch[] Replay);
    private Imported? _lastImport;
    internal IReadOnlyList<Batch> Import(IEnumerable<Observed> rows,string? sourceDevice=null,Func<bool>? current=null)
    {
        // 手机可能在同一批清单中混用 +86 与国内号码。每个会话只合并一次并保留全部已读句柄。
        string device=sourceDevice??Device;
        long keepFrom;
        lock(Sync)
        {
            if(_device!=device||current?.Invoke()==false)return [];
            if(_lastImport is { } last&&ReferenceEquals(rows,last.Listing))return last.Replay;
            _lastImport=null;
            keepFrom=_keepFrom;
        }
        var groups=rows.Where(row=>row.At>=keepFrom).Select(row=>(row,number:Address.Incoming(row.Peer)))
            .Where(x=>x.number!=null).GroupBy(x=>Address.Key(x.number!))
            .Select(g=>(Number:g.First().number!,Name:g.LastOrDefault(x=>x.row.Name.Length>0).row?.Name??"",
                Items:g.Select(x=>x.row).ToArray())).ToArray();
        if(groups.Length==0)return [];
        var result=new List<Batch>(groups.Length);
        bool dirty=false;
        lock(Sync)
        {
            if(_device!=device||_keepFrom!=keepFrom||current?.Invoke()==false)return [];
            int previous=_items.Count;
            foreach(var group in groups)Register(group.Number,group.Name);
            // 整批地址在任何正文之前落库。即使中途断开，号码与会话也能一一对应。
            if(_items.Count!=previous){LinkContacts();Save();}
        }
        try
        {
            foreach(var group in groups)
            {
                lock(Sync)
                {
                    if(_device!=device||_keepFrom!=keepFrom||current?.Invoke()==false)break;
                    var d=_items[_byNumber[Address.Key(group.Number)]];
                    var history=_root.For(d.Id);
                    var added=history.Import(group.Items,out bool timelineChanged);
                    bool content=timelineChanged||added.Count!=0,changed=content;
                    var pending=new Dictionary<long,List<Observed>>();
                    var unread=new HashSet<long>(d.Unseen??[]);
                    var newRows=added.Where(x=>!x.Mine).Select(x=>x.Id).ToHashSet();
                    foreach(var row in group.Items)
                    {
                        if(row.Mine)continue;
                        long local=history.LocalId(row);
                        if(local==0)continue;
                        if(row.Read==true)changed|=unread.Remove(local);
                        else
                        {
                            if(newRows.Contains(local))changed|=unread.Add(local);
                            if(row.Handle.Length>0)
                            {
                                if(!pending.TryGetValue(local,out var list))pending[local]=list=[];
                                list.Add(row);
                            }
                        }
                    }
                    var title=d.Name.Length==0?ContactCard.CleanName(group.Name):d.Name;
                    changed|=title!=d.Name;
                    if(changed)
                    {
                        dirty=true;_ordered=null;
                        _items[d.Id]=d with{Unseen=unread.ToArray(),Name=title};
                        if(content)Refresh(d.Id,false);
                    }
                    result.Add(new(d.Id,added,changed,pending,content));
                }
            }
        }
        finally
        {
            if(dirty)lock(Sync)Save();
        }
        if(rows is MapListing listing&&result.Count==groups.Length)
        {
            lock(Sync)
                if(device==_device&&_keepFrom==keepFrom&&current?.Invoke()!=false)
                    _lastImport=new(listing,result.Select(b=>new Batch(b.Thread,[],false,b.Handles,false)).ToArray());
        }
        return result;
    }
    internal SearchHit[] Search(string term,CancellationToken ct,string filter="all",int limit=120,
        Action<SearchHit[]>? preview=null)
    {
        if(string.IsNullOrWhiteSpace(term)||limit<1)return [];
        var recent=new PriorityQueue<SearchHit,(long At,long Id)>();
        SearchHit[] Sorted()=>recent.UnorderedItems.Select(r=>r.Element)
            .OrderByDescending(r=>r.At).ThenByDescending(r=>r.Id).ToArray();
        long start=Environment.TickCount64;
        var candidates=Rows().Where(d=>filter!="unread"||d.Unread>0||d.Link!=null&&Members(d.Id).Any(i=>Get(i)?.Unread>0))
            .OrderByDescending(d=>d.At);
        foreach(var d in candidates)
        {
            ct.ThrowIfCancellationRequested();
            long cutoff=recent.Count>=limit?recent.Peek().At:long.MinValue;
            if(d.At<cutoff)break;
            History store;
            lock(Sync)
            {
                if(_device!=d.Device)return [];
                store=_root.For(d.Id);
            }
            foreach(var x in store.LatestMatches(term,limit,cutoff,ct))
            {
                int at=Math.Max(0,x.Body.IndexOf(term,StringComparison.OrdinalIgnoreCase)-24);
                if(at>0&&char.IsLowSurrogate(x.Body[at]))at--;
                var hit=new SearchHit(d.Id,x.Id,x.At,(at>0?"…":"")+MessageAlert.Line(x.Body[at..],Math.Max(126,term.Length+32)));
                recent.Enqueue(hit,(x.At,x.Id));
                if(recent.Count>limit)recent.Dequeue();
                if(preview!=null&&Environment.TickCount64-start>=35)
                {
                    preview(Sorted().Take(24).ToArray());preview=null;
                }
            }
            if(preview!=null&&recent.Count>0&&Environment.TickCount64-start>=25)
            {
                preview(Sorted().Take(24).ToArray());preview=null;
            }
        }
        ct.ThrowIfCancellationRequested();
        return Sorted();
    }

}
