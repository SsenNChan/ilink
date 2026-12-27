namespace PokeDesk.Core;

// 只给界面传当前有效的点回，正文始终为原消息。手机返回的兼容文本仍原样加密保存。
internal sealed record Tapback(string Kind,long At);
internal readonly record struct TapbackNotice(string Kind,bool Removed,string Quote,bool Named=false)
{
    private static readonly (string Kind,string Add,string Remove)[] Forms=
    [
        ("heart","Loved","Removed a heart from"),
        ("like","Liked","Removed a like from"),
        ("dislike","Disliked","Removed a dislike from"),
        ("laugh","Laughed at","Removed a laugh from"),
        ("emphasis","Emphasized","Removed an exclamation from"),
        ("question","Questioned","Removed a question mark from")
    ];

    // 整条消息必须符合一个完整模板。不在正文中搜索关键词，也不拆开引号内的换行和嵌套引号。
    internal static TapbackNotice? Parse(string body,string sender="")
    {
        var s=body.AsSpan().Trim();
        if(s.Length<9 || s[^1] is not ('”' or '"'))return null;
        // 重新连接后 MAP 会把 Liked 改写为「联系人名 liked」。仅接受本会话的完整名称。
        if(ParseForm(s,false) is { } plain)return plain;
        if(sender.Length==0||s.Length<=sender.Length||!s.StartsWith(sender,StringComparison.Ordinal)||
            s[sender.Length] is not (' ' or '\u00a0' or '\u202f'))return null;
        return ParseForm(s[sender.Length..].TrimStart(),true);
    }

    private static TapbackNotice? ParseForm(ReadOnlySpan<char> s,bool named)
    {
        if(s.Length<9)return null;
        var comparison=named?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        char open=s[^1]=='”'?'“':'"';
        foreach(var (kind,add,remove) in Forms)
        {
            bool removed=s.StartsWith(remove,comparison);
            string prefix=removed?remove:add;
            if(!removed&&!s.StartsWith(add,comparison))continue;
            int n=prefix.Length;
            if(s.Length<=n+3 || s[n] is not (' ' or '\u00a0' or '\u202f') || s[n+1]!=open)continue;
            var quote=s[(n+2)..^1];
            if(quote.IsWhiteSpace())return null;
            return new(kind,removed,quote.ToString().ReplaceLineEndings("\n"),named);
        }
        return null;
    }
}

internal sealed partial class History
{
    // 稀疏索引只存点回和它指向的消息编号。索引与正文分别加密，丢失时可从原记录重建。
    // Target=0 表示原文未同步，此时兼容文本依然是一条可见、可搜索的普通来信。
    private sealed record TapEvent(long Id,long At,long Target,string Kind,bool Removed,bool Named);
    private sealed record TapIndex(long Through,List<TapEvent> Events,int Format);
    private const int TapFormat=2;
    private string TapSender=>_root.Dialogs?.Rows.FirstOrDefault(d=>d.Id==_thread)?.Label??"";
    internal bool IsTapbackRow(long id)=>_hidden.Contains(id)&&_tapEvents.Any(e=>e.Id==id);
    private const string TapKey="tapbacks-v1";
    private List<TapEvent> _tapEvents=[];
    private long _lastTapAt,_indexedThrough;
    private (long After,long At,long First)? _backfill;
    private bool _indexDirty;
    private HashSet<long> _hidden=[];
    // 搜索线程在锁外使用快照，发布以后不再修改这张表。
    private Dictionary<long,Tapback> _marks=[];

    private static Entry WithMark(Entry entry,Dictionary<long,Tapback> marks) =>
        entry.Mine&&marks.TryGetValue(entry.Id,out var mark)?entry with {Tapback=mark}:entry;

    private void RestoreTapbacks(bool deferOld)
    {
        try
        {
            if(GetBytes(TapKey) is { } bytes &&
                JsonSerializer.Deserialize<TapIndex>(bytes,Json) is {Format:TapFormat,Through:>=0,Events:not null} cache &&
                cache.Through<=_lastRestored)
            {
                _tapEvents=cache.Events;
                _indexedThrough=cache.Through;
                if(_tapEvents.Count!=0)_lastTapAt=_tapEvents.Max(e=>e.At);
            }
        }
        catch(JsonException) { }
        catch(CryptographicException) { }

        if(_indexedThrough>=_lastRestored)
        {
            ProjectTapbacks();
            return;
        }
        // 首屏只读原本就要显示的最近一页。大库首次升级的旧页等窗口可用再扫描。
        if(_earlier>0)_backfill=(_indexedThrough,_items[0].At,_items[0].Id);
        var pending=_items.Where(r=>r.Id>_indexedThrough && (!r.Mine||r.At<=_lastTapAt)).ToArray();
        if(pending.Length>=64)Warm(pending,default);
        var recent=Array.ConvertAll(pending,r=>r.Read());
        UpdateTapbacks(recent,true,recentOnly:_backfill!=null);
        _indexedThrough=_lastRestored;
        _indexDirty=true;
        if(!deferOld)FinishTapbackIndex();
    }

    internal bool HasOldTapbacksToCheck { get { lock(_guard)return _backfill!=null; } }

    // 读取旧版没有索引的区间。按主键分批取密文，在数据库锁外解密，不阻塞收信与草稿保存。
    internal bool FinishTapbackIndex()
    {
        (long After,long At,long First) scan;
        lock(_guard)
        {
            if(_backfill is not { } interval||_disposed)return false;
            scan=interval;
        }
        var notices=new List<Entry>();
        string sender=TapSender;
        long after=scan.After;
        long earliestMine=long.MaxValue;
        while(after<_lastRestored)
        {
            List<Stored> batch=[];
            lock(_guard)
            {
                if(_disposed)return false;
                using var q=_db.CreateCommand();
                q.CommandText="""
                    SELECT id,at,mine,body,state,source FROM messages
                    WHERE thread=$thread AND id>$after AND id<=$end AND (at,id)<($at,$first) ORDER BY id LIMIT 512
                    """;
                q.Parameters.AddWithValue("$thread",_thread);
                q.Parameters.AddWithValue("$after",after);
                q.Parameters.AddWithValue("$end",_lastRestored);
                q.Parameters.AddWithValue("$at",scan.At);
                q.Parameters.AddWithValue("$first",scan.First);
                using var r=q.ExecuteReader();
                long before=after;
                while(r.Read())
                {
                    after=r.GetInt64(0);
                    if(r.GetBoolean(2)){earliestMine=Math.Min(earliestMine,r.GetInt64(1));continue;}
                    batch.Add(_byId.TryGetValue(after,out var found)?found:
                        new Stored(after,r.GetInt64(1),false,(byte[])r[3],r.GetString(4),r.GetString(5)));
                }
                if(after==before)break;
            }
            Warm(batch.ToArray(),default);
            foreach(var row in batch)
                if(TapbackNotice.Parse(row.Read().Body,sender)!=null)notices.Add(row.Read());
        }
        lock(_guard)
        {
            if(_disposed||_backfill==null)return false;
            // 最近一页中未命中的引文也要回查已建过索引的旧页，哪怕本轮旧页没有新增发件。
            bool changed=UpdateTapbacks(notices,false,Math.Min(earliestMine,scan.At));
            _backfill=null;
            SaveTapbacks();
            return changed;
        }
    }

    private void SaveTapbacks()
    {
        if(!_indexDirty||_backfill!=null)return;
        PutBytes(TapKey,JsonSerializer.SerializeToUtf8Bytes(new TapIndex(_indexedThrough,_tapEvents,TapFormat),Json));
        _indexDirty=false;
    }

    private long FindTarget(Entry notice,string quote,bool recentOnly)
    {
        // MAP 只有秒，手机连接可能只有分钟。允许同一时间格里先提交、带毫秒的本机消息。
        int precision=notice.Source switch {"link"=>60000,"bt"=>1000,_=>1};
        long until=notice.At-notice.At%precision+precision-1;
        bool Eligible(long id,long at)=>at<notice.At || id<notice.Id;
        for(int i=LowerBound(until,long.MaxValue)-1;i>=0;i--)
        {
            var row=_items[i];
            if(row.Mine && row.State is "submitted" or "mirrored" or "unknown" &&
                Eligible(row.Id,row.At) && row.Read().Body==quote)return row.Id;
        }
        if(_earlier==0||recentOnly)return 0;
        // 点回可以比原文晚很多页。按时间倒查自己发出的消息，不扩大首屏或解密中间的来信。
        var first=_items[0];
        using var q=_db.CreateCommand();
        q.CommandText="""
            SELECT id,at,body FROM messages WHERE thread=$thread AND (at,id)<($at,$id) AND at<=$until
            AND mine=1 AND state IN ('submitted','mirrored','unknown') ORDER BY at DESC,id DESC
            """;
        q.Parameters.AddWithValue("$at",first.At);
        q.Parameters.AddWithValue("$id",first.Id);
        q.Parameters.AddWithValue("$thread",_thread);
        q.Parameters.AddWithValue("$until",until);
        using var r=q.ExecuteReader();
        while(r.Read())
            if(Eligible(r.GetInt64(0),r.GetInt64(1)) && UnsealString((byte[])r[2])==quote)return r.GetInt64(0);
        return 0;
    }

    private bool UpdateTapbacks(IReadOnlyList<Entry> added,bool foldsChanged,long firstLate=long.MaxValue,bool recentOnly=false)
    {
        bool changed=foldsChanged;
        int existing=_tapEvents.Count;
        string sender=TapSender;
        foreach(var row in added)
        {
            _indexedThrough=Math.Max(_indexedThrough,row.Id);
            _indexDirty=true;
            if(row.Mine){firstLate=Math.Min(firstLate,row.At);continue;}
            if(TapbackNotice.Parse(row.Body,sender) is not { } notice)continue;
            var target=FindTarget(row,notice.Quote,recentOnly);
            _tapEvents.Add(new(row.Id,row.At,target,notice.Kind,notice.Removed,notice.Named));
            _lastTapAt=Math.Max(_lastTapAt,row.At);
            changed|=target!=0;
        }
        // 先收到点回、重连后才补到原消息，或后来补到了更近的一条相同原文。
        if(firstLate<=_lastTapAt)
        {
            for(int i=0;i<existing;i++)
            {
                var e=_tapEvents[i];
                if(e.At<firstLate || ReadById(e.Id) is not { } raw ||
                    TapbackNotice.Parse(raw.Body,sender) is not { } notice)continue;
                long target=FindTarget(raw,notice.Quote,recentOnly);
                if(recentOnly&&target==0)continue;
                if(target==e.Target)continue;
                _tapEvents[i]=e with {Target=target};
                changed=true;
            }
        }
        if(changed)ProjectTapbacks();
        return changed;
    }

    private void ProjectTapbacks()
    {
        var hidden=new HashSet<long>(_folded.Keys);
        var active=new Dictionary<long,Tapback>();
        // 一次点回可能以两种写法在重连后再次送达，校时后的副本时间更早。
        // 两条都隐藏，但只让先收到的事件参与计算，避免重复添加抵消同秒撤回。
        var seen=new Dictionary<(long Target,string Kind,bool Removed,bool Named),long>();
        var unique=new List<TapEvent>();
        foreach(var e in _tapEvents.Where(e=>e.Target!=0&&!_folded.ContainsKey(e.Id)).OrderBy(e=>e.Id))
        {
            hidden.Add(e.Id);
            if(seen.TryGetValue((e.Target,e.Kind,e.Removed,!e.Named),out long priorAt)&&priorAt-e.At is >=0 and <=5000)continue;
            seen[(e.Target,e.Kind,e.Removed,e.Named)]=e.At;
            unique.Add(e);
        }
        var events=unique.OrderBy(e=>e.At).ThenBy(e=>e.Id).GroupBy(e=>(e.At,e.Target));
        foreach(var group in events)
        {
            long target=group.Key.Target;
            active.TryGetValue(target,out var prior);
            // 同一时间格内的记录可能乱序。先按类型配对，撤回旧类型不能清掉另一个新类型。
            // 有新点回就替换原点回，即便新点回随后也被撤回，旧标记也不会复活。
            var balance=new Dictionary<string,int>();
            if(prior!=null)balance[prior.Kind]=1;
            foreach(var e in group)
            {
                balance[e.Kind]=balance.GetValueOrDefault(e.Kind)+(e.Removed?-1:1);
                if(!e.Removed||e.Kind==prior?.Kind)active.Remove(target);
            }
            var last=group.LastOrDefault(e=>!e.Removed&&balance[e.Kind]>0);
            if(last!=null)active[target]=new Tapback(last.Kind,last.At);
        }
        _hidden=hidden;
        _lastIncoming=null;
        _marks=active;
    }
}
