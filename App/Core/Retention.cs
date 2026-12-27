namespace PokeDesk.Core;

internal sealed partial class History
{
    // 只在有过期行的会话中重建分页和点回索引。observed 通过外键级联清理。
    internal Dictionary<int,HashSet<long>> ExpireBefore(long cutoff)
    {
        lock(_guard)
        {
            using var q=_db.CreateCommand();
            q.CommandText="SELECT thread,id FROM messages WHERE at<$cutoff AND state<>'sending'";
            q.Parameters.AddWithValue("$cutoff",cutoff);
            var ids=new Dictionary<int,HashSet<long>>();
            using(var r=q.ExecuteReader())
                while(r.Read())
                {
                    int thread=r.GetInt32(0);
                    if(!ids.TryGetValue(thread,out var expired))ids[thread]=expired=[];
                    expired.Add(r.GetInt64(1));
                }
            if(ids.Count==0)return ids;
            using var tx=_db.BeginTransaction();
            q.Transaction=tx;
            q.CommandText="DELETE FROM messages WHERE at<$cutoff AND state<>'sending'";
            q.ExecuteNonQuery();
            q.Parameters.Clear();
            q.CommandText="DELETE FROM config WHERE k=$key";
            var key=q.Parameters.AddWithValue("$key","");
            foreach(int id in ids.Keys)
            {
                key.Value=id==0?TapKey:$"t{id}:{TapKey}";
                q.ExecuteNonQuery();
            }
            tx.Commit();
            foreach(var id in ids.Keys)
            {
                var h=this;
                if(id!=0&&!_children.TryGetValue(id,out h))continue;
                h._items.Clear();h._byId.Clear();h._sources.Clear();h._seen.Clear();h._folded.Clear();
                h._previousBluetooth=null;h._previousOrder=null;
                h._marks=[];h._hidden=[];h._tapEvents=[];h._lastTapAt=h._indexedThrough=0;
                h._indexDirty=false;h._backfill=null;
                h.Load(false);
                h.PutBytes("map-folds",JsonSerializer.SerializeToUtf8Bytes(h._folded,Json));
            }
            return ids;
        }
    }
}

internal sealed partial class Inbox
{
    internal int[] Expire(DateTimeOffset now)
    {
        lock(Sync)
        {
            _keepFrom=now.AddDays(-7).ToUnixTimeMilliseconds();
            _lastImport=null;
            var affected=_root.ExpireBefore(_keepFrom);
            // 也修复上一次删除已提交、会话摘要还没有来得及落盘的情况。
            foreach(var d in _items.Values.ToArray())
            {
                if(!affected.TryGetValue(d.Id,out var removed)&&!(d.At>0&&d.At<_keepFrom))continue;
                var history=_root.For(d.Id);
                var last=history.Get("",1,out _).LastOrDefault();
                var unseen=(d.Unseen??[]).Where(id=>removed?.Contains(id)!=true&&last!=null).ToArray();
                _items[d.Id]=d with{At=last?.At??0,LastId=last?.Id??0,Mine=last?.Mine??false,
                    Preview=MessageAlert.Line(last?.Body??"",160),ManualUnread=d.ManualUnread&&last!=null,Unseen=unseen};
                affected.TryAdd(d.Id,[]);
            }
            if(affected.Count!=0)Save();
            return affected.Keys.ToArray();
        }
    }
}
