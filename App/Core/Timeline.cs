namespace PokeDesk.Core;

internal sealed partial class History
{
    private (long At,long Id)? _lastIncoming;
    internal (long At,long Id) LatestIncoming()
    {
        lock(_guard)
        {
            if(_lastIncoming is not { } last)_lastIncoming=last=FindIncoming();
            return last;
        }
    }
    private (long At,long Id) FindIncoming()
    {
        for(int i=_items.Count-1;i>=0;i--)
        {
            var row=_items[i];
            if(!row.Mine&&!_hidden.Contains(row.Id))return (row.At,row.Id);
        }
        if(_earlier==0)return default;
        // 最近一页全是自己发的消息时，只读更早的时间戳与主键，不加载正文。
        using var q=_db.CreateCommand();
        q.CommandText="SELECT at,id FROM messages WHERE thread=$thread AND mine=0 ORDER BY at DESC,id DESC";
        q.Parameters.AddWithValue("$thread",_thread);
        using var reader=q.ExecuteReader();
        while(reader.Read())
            if(!_hidden.Contains(reader.GetInt64(1)))return (reader.GetInt64(0),reader.GetInt64(1));
        return default;
    }

    private int After(Stored boundary)
    {
        int index=LowerBound(boundary.At,boundary.Id);
        return index<_items.Count&&_items[index].Id==boundary.Id?index+1:index;
    }

    // 所有地址共享 messages 主键。以 (at,id) 对齐分页边界，只解密合并后真正展示的条目。
    internal readonly struct Timeline(History active,History[]? parts)
    {
        internal int Count=>parts?.Sum(h=>h.Count)??active.Count;
        internal string Draft=>active.Draft;
        private Stored? Find(long id)
        {
            if(id==0)return null;
            foreach(var h in parts!)
            {
                h.CoverId(id);
                if(h._byId.TryGetValue(id,out var row))return row;
            }
            return null;
        }
        internal long Advance(long through,int steps,out int added)
        {
            if(parts==null)return active.Advance(through,steps,out added);
            lock(active.Sync)
            {
                added=0;
                if(Find(through) is not { } boundary)return 0;
                var next=new List<Stored>();
                foreach(var h in parts)
                {
                    h.CoverFrom(boundary.At);
                    int remaining=steps+1;
                    for(int i=h.After(boundary);i<h._items.Count&&remaining>0;i++)
                    {
                        var row=h._items[i];
                        if(h._hidden.Contains(row.Id))continue;
                        next.Add(row);remaining--;
                    }
                }
                added=Math.Min(steps,next.Count);
                if(next.Count<=steps)return 0;
                if(steps==0)return through;
                return next.OrderBy(x=>x.At).ThenBy(x=>x.Id).ElementAt(steps-1).Id;
            }
        }
        internal void PrepareSearch(CancellationToken ct)
        {
            if(parts==null){active.PrepareSearch(ct);return;}
            foreach(var h in parts)h.PrepareSearch(ct);
        }
        internal List<Entry> RecentMatches(string query,int limit,CancellationToken ct)=>
            parts==null?active.RecentMatches(query,limit,ct):
            parts.SelectMany(h=>h.RecentMatches(query,limit,ct)).OrderBy(e=>e.At).ThenBy(e=>e.Id).TakeLast(limit).ToList();
        internal IReadOnlyList<Entry> Get(string query,int limit,out int total,CancellationToken ct=default)=>
            GetPage(query,limit,0,out total,out _,ct);
        internal IReadOnlyList<Entry> GetPage(string query,int limit,long through,out int total,out int newer,CancellationToken ct=default)
        {
            if(parts==null)return active.GetPage(query,limit,through,out total,out newer,ct);
            ct.ThrowIfCancellationRequested();
            limit=Math.Max(1,limit);
            total=newer=0;
            if(!string.IsNullOrWhiteSpace(query))
            {
                var matches=new List<Entry>();
                foreach(var h in parts)
                {
                    matches.AddRange(h.Get(query,limit,out int count,ct));total+=count;
                }
                return matches.OrderBy(x=>x.At).ThenBy(x=>x.Id).TakeLast(limit).ToArray();
            }
            var page=new List<(Stored Row,Dictionary<long,Tapback> Marks)>();
            lock(active.Sync)
            {
                var boundary=Find(through);
                foreach(var h in parts)
                {
                    var rows=h.Slice(0,limit,out int count,out int after,boundary);
                    total+=count;newer+=after;
                    foreach(var row in rows)page.Add((row,h._marks));
                }
            }
            page.Sort((a,b)=>a.Row.At==b.Row.At?a.Row.Id.CompareTo(b.Row.Id):a.Row.At.CompareTo(b.Row.At));
            int size=Math.Min(limit,page.Count);
            var entries=new Entry[size];
            if(size>=64&&!page[page.Count-size].Row.Value.IsValueCreated)Warm(page.TakeLast(size).Select(p=>p.Row).ToArray(),ct);
            for(int i=0;i<size;i++)
            {
                ct.ThrowIfCancellationRequested();
                var (row,marks)=page[page.Count-size+i];
                entries[i]=WithMark(row.Read(),marks);
            }
            return entries;
        }
    }
}
