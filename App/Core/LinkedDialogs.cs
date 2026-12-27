using PokeDesk.Bluetooth;

namespace PokeDesk.Core;

// Card 只在一次完整 PBAP 快照中有效。重复出现在不同名片上的地址不参与归并。
internal sealed class ContactIndex
{
    private readonly Dictionary<string,(int Card,string Name)> _owners=new(StringComparer.Ordinal);
    private readonly Dictionary<int,string> _phones=[];
    internal ContactIndex(IEnumerable<DirectoryEntry> rows)
    {
        var entries=rows as IReadOnlyList<DirectoryEntry>??rows.ToArray();
        foreach(var row in entries)
        {
            if(row.Card<=0||Address.Recipient(row.Number) is not { } address)continue;
            string key=Address.Key(address);
            if(!_owners.TryAdd(key,(row.Card,row.Name))&&_owners[key].Card!=row.Card)_owners[key]=(0,"");
        }
        foreach(var row in entries)
            if(!row.Number.Contains('@')&&row.Card>0&&Find(row.Number).Card==row.Card)
                _phones.TryAdd(row.Card,row.Number);
    }
    internal (int Card,string Name) Find(string address)=>_owners.GetValueOrDefault(Address.Key(address));
    // PBAP 的 Number 搜索不支持邮箱。仅用同名片的唯一归属号码读取头像，绝不用于发信。
    internal string? PhotoLookup(string address)=>_phones.GetValueOrDefault(Find(address).Card);
}

internal sealed partial class Inbox
{
    private ContactIndex? _contacts;
    private readonly Dictionary<int,int[]> _members=[];
    private Dialog[]? _viewSource,_view;
    private int _viewActive=-1;
    private void RebuildLinks()
    {
        _members.Clear();
        foreach(var group in _items.Values.Where(x=>x.Device==_device&&x.Link.HasValue).GroupBy(x=>x.Link!.Value))
        {
            var ids=group.Select(x=>x.Id).Order().ToArray();
            if(ids.Length>1)foreach(var id in ids)_members[id]=ids;
        }
        _viewSource=null;
    }
    // 只存本地会话之间的关联。正文、草稿、手机句柄和每个地址的去重索引保持原样。
    internal bool ApplyContacts(string device,ContactIndex index)
    {
        lock(Sync)
        {
            if(_device!=device)return false;
            _contacts=index;
            if(!LinkContacts())return false;
            Save();
            return true;
        }
    }
    private bool LinkContacts()
    {
        if(_contacts==null)return false;
        var rows=Rows();
        var cards=new Dictionary<int,List<Dialog>>();
        bool changed=false;
        foreach(var row in rows)
        {
            var (card,name)=_contacts.Find(row.Number);
            if(card==0)
            {
                if(row.Link.HasValue){_items[row.Id]=row with{Link=null,FixedReply=false};changed=true;}
                continue;
            }
            if(!cards.TryGetValue(card,out var list))cards[card]=list=[];
            list.Add(name.Length==0||row.Name==name?row:row with{Name=name});
        }
        foreach(var card in cards.Values)
        {
            int? anchor=card.Count>1&&card.Any(x=>x.Number.Contains('@'))?card.Min(x=>x.Id):null;
            bool keepFixed=anchor.HasValue&&card.Count(x=>x.FixedReply)==1;
            foreach(var row in card)
            {
                bool fixedReply=keepFixed&&row.FixedReply;
                if(row.Link==anchor&&row.FixedReply==fixedReply&&ReferenceEquals(row,_items[row.Id]))continue;
                _items[row.Id]=row with{Link=anchor,FixedReply=fixedReply};
                changed=true;
            }
        }
        if(changed){_ordered=null;RebuildLinks();}
        return changed;
    }
    internal int[] Members(int id)
    {
        lock(Sync)return _members.TryGetValue(id,out var ids)?ids:[id];
    }
    internal bool Related(int left,int right)
    {
        lock(Sync)return left>=0&&(left==right||_members.TryGetValue(left,out var ids)&&Array.IndexOf(ids,right)>=0);
    }
    internal bool Muted(int id)
    {
        lock(Sync)return _members.TryGetValue(id,out var ids)?Array.Exists(ids,i=>_items[i].Muted):Get(id)?.Muted==true;
    }
    // 编辑器和草稿保留原来的会话 ID。来信只改变实际回复目标，不重载聊天页。
    internal Dialog? ReplyAddress(int editor)
    {
        lock(Sync)
        {
            var target=Get(editor);
            if(!_members.TryGetValue(editor,out var ids))return target;
            foreach(int id in ids)if(_items[id].FixedReply)return _items[id];
            (long At,long Id) latest=default;
            foreach(int id in ids)
            {
                var row=_items[id];
                var received=row is {Mine:false,LastId:>0}?(row.At,row.LastId):_root.For(id).LatestIncoming();
                if(received.CompareTo(latest)<=0)continue;
                latest=received;
                target=row;
            }
            return target;
        }
    }
    internal bool SetReplyAddress(int editor,int? address)
    {
        lock(Sync)
        {
            if(!_members.TryGetValue(editor,out var ids)||address is int selected&&Array.IndexOf(ids,selected)<0)return false;
            bool changed=false;
            foreach(int id in ids)
            {
                var row=_items[id];
                if(row.FixedReply==(address==id))continue;
                _items[id]=row with{FixedReply=address==id};
                changed=true;
            }
            if(changed)Save();
            return true;
        }
    }
    internal sealed record Endpoint(int Id,string Number,bool HasDraft);
    internal Endpoint[]? Endpoints(int id)
    {
        lock(Sync)return _members.TryGetValue(id,out var ids)?
            Array.ConvertAll(ids,i=>new Endpoint(i,_items[i].Number,_items[i].HasDraft)):null;
    }
    internal Dialog[] VisibleRows()
    {
        lock(Sync)
        {
            var source=Rows();
            if(_members.Count==0)return source;
            int active=_members.ContainsKey(_active)?_active:-1;
            if(ReferenceEquals(_viewSource,source)&&_viewActive==active)return _view!;
            var result=new List<Dialog>(source.Length);
            foreach(var row in source)
            {
                if(!_members.TryGetValue(row.Id,out var ids)){result.Add(row);continue;}
                if(row.Id!=ids[0])continue;
                var group=ids.Select(i=>_items[i]).OrderByDescending(d=>d.At).ThenByDescending(d=>d.LastId).ToArray();
                var last=group[0];
                var editor=group.FirstOrDefault(x=>x.Id==_active)??group.FirstOrDefault(x=>x.FixedReply)
                    ??group.FirstOrDefault(x=>x.HasDraft)??last;
                result.Add(editor with{
                    At=last.At,Preview=last.Preview,Mine=last.Mine,LastId=last.LastId,
                    Pinned=group.Where(d=>d.Pinned>0).Select(d=>d.Pinned).DefaultIfEmpty().Min(),
                    Muted=group.Any(d=>d.Muted),ManualUnread=group.Any(d=>d.ManualUnread),
                    Unseen=group.SelectMany(d=>d.Unseen??[]).ToArray(),
                    HasDraft=group.Any(d=>d.HasDraft),HasPhoto=group.Any(d=>d.HasPhoto)
                });
            }
            _viewSource=source;_viewActive=active;
            return _view=result.OrderBy(x=>x.Pinned==0?int.MaxValue:x.Pinned)
                .ThenByDescending(x=>x.At).ThenByDescending(x=>x.Id).ToArray();
        }
    }
    internal History.Timeline Timeline
    {
        get
        {
            lock(Sync)
            {
                var current=Current;
                return new(current,_members.TryGetValue(_active,out var ids)?Array.ConvertAll(ids,_root.For):null);
            }
        }
    }
}
