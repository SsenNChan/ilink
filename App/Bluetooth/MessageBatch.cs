namespace PokeDesk.Bluetooth;

// 读取完成后清单及条目不再变化。引用相同表示同一次连接中的同一份完整清单。
internal sealed class MapListing(List<Observed> items):System.Collections.ObjectModel.ReadOnlyCollection<Observed>(items);

// 一次只占用有限的蓝牙读时段。没有文字的附件、失效句柄和损坏的正文延后重试，
// 防止它们每轮耗尽配额，使排在后面的文字消息一直无法到达。
internal sealed class MessageBatch
{
    private readonly Dictionary<string,Observed> _cache=[];
    private readonly Dictionary<string,(bool Mine,long Due,int Retry)> _unavailable=[];
    internal readonly Dictionary<string,Observed> Current=[];
    private sealed record Completed(byte[] Inbox,byte[]? Sent,MapListing Items,long RetryAt);
    private Completed? _last;
    internal void Clear(){_cache.Clear();_unavailable.Clear();Current.Clear();_last=null;}

    internal async Task<(IReadOnlyList<Observed> Items,bool More,bool MoreSent)> ReadListing(byte[] inbox,byte[]? sent,
        Func<string,CancellationToken,Task<byte[]>> fetch,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // 只复用同一连接、同一组文件夹且字节完全相同的清单。仍向会话层交付已读状态和句柄。
        if(_last is { } last&&Environment.TickCount64<last.RetryAt&&(sent==null)==(last.Sent==null)&&inbox.AsSpan().SequenceEqual(last.Inbox)
            &&sent.AsSpan().SequenceEqual(last.Sent))return (last.Items,false,false);
        var rows=MapText.Filter(inbox);
        if(sent!=null)rows.AddRange(MapText.Filter(sent,true));
        var result=await Read(rows,sent!=null,fetch,ct);
        if(!result.More&&inbox.Length+(sent?.Length??0)<=512*1024)
        {
            // 无文字附件的延时重试期间也能复用完整清单，到期后重新获取正文。
            long retryAt=long.MaxValue;
            foreach(var unavailable in _unavailable.Values)
                if(!unavailable.Mine||sent!=null)retryAt=Math.Min(retryAt,unavailable.Due);
            _last=new(inbox,sent,new MapListing(result.Items),retryAt);
            return (_last.Items,false,false);
        }
        return (result.Items,result.More,result.MoreSent);
    }

    internal async Task<(List<Observed> Items,bool More,bool MoreSent)> Read(IEnumerable<MapItem> listing,
        bool scannedSent,Func<string,CancellationToken,Task<byte[]>> fetch,CancellationToken ct)
    {
        _last=null;
        var fresh=new List<Observed>();
        var keys=new HashSet<string>();
        var same=new Dictionary<(string Peer,string Identity),int>();
        Current.Clear();
        int reads=0;
        bool more=false,moreSent=false;
        long start=Environment.TickCount64;
        foreach(var row in listing.OrderByDescending(r=>r.At).Take(2048))
        {
            ct.ThrowIfCancellationRequested();
            string key=row.Identity;
            if(!keys.Add(key))continue;
            if(!_cache.TryGetValue(key,out var msg))
            {
                if(_unavailable.TryGetValue(key,out var skip)&&start<skip.Due)continue;
                if(reads>=32||reads!=0&&Environment.TickCount64-start>=1350)
                {
                    more=true;moreSent|=row.Mine;continue;
                }
                reads++;
                string? body;
                try
                {
                    var data=await fetch(row.Handle,ct);
                    body=MapText.Extract(data,row.Peer,row.Mine);
                }
                catch(ObexException ex) when(ex.Code is 0xc4 or 0xd1)
                {
                    body=row.Preview.Length is >0 and <200?row.Preview:null;
                }
                catch(Exception e) when(e is InvalidDataException or DecoderFallbackException){body=null;}
                if(string.IsNullOrWhiteSpace(body)||body.Length>300000)
                {
                    int delay=skip.Retry==0?15000:Math.Min(300000,skip.Retry*2);
                    _unavailable[key]=(row.Mine,Environment.TickCount64+delay,delay);
                    continue;
                }
                _unavailable.Remove(key);
                body=body.ReplaceLineEndings("\n");
                string stable=Hash.Of(row.Mine?$"sent|{row.At}|{body}":$"{row.At}|{body}");
                msg=new Observed("bt",stable,row.At,row.Mine,body,row.Peer,row.Name,row.Handle,row.Read);
                _cache[key]=msg;
            }
            var bucket=(Address.Key(row.Peer),msg.Identity);
            int ordinal=same[bucket]=same.GetValueOrDefault(bucket)+1;
            var item=msg with{Identity=msg.Identity+"."+ordinal,Read=row.Read,Name=row.Name};
            fresh.Add(item);
            if(!item.Mine)Current[row.Handle]=item;
        }
        foreach(var key in _cache.Keys.Where(k=>!keys.Contains(k)&&(scannedSent||!_cache[k].Mine)).ToArray())_cache.Remove(key);
        foreach(var key in _unavailable.Keys.Where(k=>!keys.Contains(k)&&(scannedSent||!_unavailable[k].Mine)).ToArray())_unavailable.Remove(key);
        return (fresh.OrderBy(x=>x.At).ToList(),more,moreSent);
    }
}
