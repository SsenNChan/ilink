using Microsoft.Data.Sqlite;

namespace PokeDesk.Core;

internal sealed partial class History : IDisposable
{
    internal const int PageSize=120;
    private static readonly byte[] Extra = Encoding.UTF8.GetBytes("PokeDesk.v1.history");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SqliteConnection _db;
    // 保留时间线元数据。首次读取某条正文时才走 DPAPI，Lazy 会在成功后释放密文字节。
    // 搜索线程和收发线程可以共享同一快照，状态变更时用新条目替换旧条目。
    private sealed record Stored(long Id,long At,bool Mine,string State,string Source,Lazy<Entry> Value)
    {
        internal Stored(Entry item):this(item.Id,item.At,item.Mine,item.State,item.Source,new(item)) { }
        internal Stored(long id,long at,bool mine,byte[] data,string state,string source)
            :this(id,at,mine,state,source,new(()=>new Entry(id,at,mine,UnsealString(data),state,source))) { }
        internal Entry Read()=>Value.Value;
    }
    private readonly List<Stored> _items = [];
    private readonly Dictionary<long,Stored> _byId = [];
    // 连接期间按手机给出的稳定标识复用映射。数据库仍只存原有的带密钥摘要。
    private readonly Dictionary<(string Source,string Identity),long> _seen = [];
    private SqliteCommand? _observation;
    private HashSet<long>? _previousBluetooth;
    private string[]? _previousOrder;
    private readonly HashSet<(long,string)> _sources = [];
    private long _lastRestored;
    // 已载入的时间线始终是完整记录的一段后缀。前面的记录留在 SQLite 中，按需向前取。
    private int _earlier;
    // 保留两次原始观测。只有重连校时产生的副本在会话视图中折叠，后续可还原。
    private readonly Dictionary<long,long> _folded = [];
    private readonly object _guard = new();
    private readonly byte[] _key;
    private readonly int _thread;
    private readonly History _root;
    internal InboxIndex? Dialogs { get; private set; }
    internal void SaveDialogs(InboxIndex index)
    {
        SaveConfig("dialogs-v1",index);
        Dialogs=index;
    }
    private readonly Dictionary<int,History> _children=[];
    internal object Sync=>_guard;
    private string Scoped(string key)=>_thread==0 ? key : $"t{_thread}:{key}";
    internal T? ReadConfig<T>(string key) where T:class
    {
        lock(_guard)return GetBytes(key) is { } raw?JsonSerializer.Deserialize<T>(raw,Json):null;
    }
    internal void SaveConfig<T>(string key,T value)
    {
        lock(_guard)PutBytes(key,JsonSerializer.SerializeToUtf8Bytes(value,Json));
    }
    internal History For(int thread)
    {
        if(_thread!=0||thread<0)throw new ArgumentOutOfRangeException(nameof(thread));
        if(thread==0)return this;
        lock(_guard)
        {
            if(_disposed)throw new ObjectDisposedException(nameof(History));
            if(!_children.TryGetValue(thread,out var child))_children[thread]=child=new History(this,thread);
            return child;
        }
    }
    private History(History parent,int thread)
    {
        _root=parent;_db=parent._db;_guard=parent._guard;_thread=thread;
        _key=HMACSHA256.HashData(parent._key,Encoding.ASCII.GetBytes(Scoped("identity")));
        Load(false);
    }
    private bool _disposed;
    public static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"iLink");
    internal static string LocalHome => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"iLink");
    public static string LegacyHome => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PokeDesk");
    // 迁移前等待旧进程释放互斥锁。用 SQLite 在线备份读取 WAL，一次落盘并保留旧库以供回退。
    internal static string PrepareLive()
    {
        string from=File.Exists(Path.Combine(LocalHome,"conversation.db"))?LocalHome:LegacyHome;
        string original=Path.Combine(from,"conversation.db");
        if(File.Exists(LiveFile)||!File.Exists(original))return LiveFile;
        Provider.EnsureLoaded();
        Directory.CreateDirectory(Home);
        var temp=LiveFile+".upgrade-"+Guid.NewGuid().ToString("N");
        try
        {
            using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=original,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
            using(var dest=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Pooling=false}.ToString()))
            {
                source.Open();dest.Open();
                source.BackupDatabase(dest);
                using var q=dest.CreateCommand();
                q.CommandText="PRAGMA quick_check";
                if(q.ExecuteScalar()?.ToString()!="ok")throw new InvalidDataException();
                q.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";q.ExecuteNonQuery();
            }
            string prior=Path.Combine(from,"start-original.bin");
            if(File.Exists(prior)&&!File.Exists(Storage.Current.Backup))File.Copy(prior,Storage.Current.Backup);
            File.Move(temp,LiveFile);
            return LiveFile;
        }
        finally{foreach(string suffix in new[]{"","-shm","-wal"})if(File.Exists(temp+suffix))File.Delete(temp+suffix);}
    }
    public static string LiveFile => Path.Combine(Home,"conversation.db");
    public int Count { get { lock(_guard) return _earlier+_items.Count-_hidden.Count; } }

    // 搜索和翻页可能解密了整个会话。退回托盘后只保留最近一页，旧页仍可按时间和主键重新读取。
    internal int ReleaseIdlePages()
    {
        lock(_guard)
        {
            int released=0;
            foreach(var child in _children.Values)released+=child.ReleaseIdlePages();
            if(_items.Count<=PageSize*2||_backfill!=null||_items.Exists(x=>x.State=="sending"))return released;
            int count=_items.Count-PageSize;
            _items.RemoveRange(0,count);
            _items.TrimExcess();
            _earlier+=count;
            _byId.Clear();
            _byId.TrimExcess(PageSize);
            foreach(var row in _items)_byId.Add(row.Id,row);
            return released+count;
        }
    }

    private static class Provider
    {
        static Provider()=>SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        internal static void EnsureLoaded() { }
    }

    // 会话正文、偏好设置和草稿始终在写入数据库之前用当前 Windows 用户的 DPAPI 加密。
    private static byte[] Seal(byte[] data) => ProtectedData.Protect(data,Extra,DataProtectionScope.CurrentUser);
    private static byte[] Unseal(byte[] data) => ProtectedData.Unprotect(data,Extra,DataProtectionScope.CurrentUser);
    private static byte[] Seal(string text) => Seal(Encoding.UTF8.GetBytes(text));
    private static string UnsealString(byte[] data) => Encoding.UTF8.GetString(Unseal(data));

    public History(string path,bool deferOldTapbacks=false)
    {
        _root=this;
        Provider.EnsureLoaded();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling=false, Mode=SqliteOpenMode.ReadWriteCreate }.ToString());
        try
        {
            _db.Open();
            using (var setup = _db.CreateCommand())
            {
                setup.CommandText = """
                    PRAGMA foreign_keys=ON;
                    PRAGMA journal_mode=WAL;
                    PRAGMA secure_delete=ON;
                    PRAGMA busy_timeout=3000;
                    CREATE TABLE IF NOT EXISTS config(k TEXT PRIMARY KEY,v BLOB NOT NULL);
                    CREATE TABLE IF NOT EXISTS messages(
                        id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, mine INTEGER NOT NULL,
                        body BLOB NOT NULL, state TEXT NOT NULL, source TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS observed(k TEXT PRIMARY KEY, id INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE, source TEXT NOT NULL);
                    CREATE INDEX IF NOT EXISTS by_time ON messages(at,id);
                    CREATE INDEX IF NOT EXISTS by_observation ON observed(id,source);
                    CREATE INDEX IF NOT EXISTS pending_sends ON messages(id) WHERE state='sending';
                    UPDATE messages SET state='unknown' WHERE state='sending';
                    """;
                setup.ExecuteNonQuery();
                setup.CommandText="SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name='thread'";
                if(Convert.ToInt32(setup.ExecuteScalar())==0)
                {
                    setup.CommandText="ALTER TABLE messages ADD COLUMN thread INTEGER NOT NULL DEFAULT 0";
                    setup.ExecuteNonQuery();
                }
                setup.CommandText="CREATE INDEX IF NOT EXISTS by_thread_time ON messages(thread,at,id);";
                setup.ExecuteNonQuery();
            }
            var identity=GetBytes("identity");
            _key=identity??RandomNumberGenerator.GetBytes(32);
            if (identity is null) PutBytes("identity",_key);
            Dialogs=ReadConfig<InboxIndex>("dialogs-v1");
            Load(deferOldTapbacks);
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    private void Load(bool deferOldTapbacks)
    {
            _lastIncoming=null;
            using(var q = _db.CreateCommand())
            {
                q.CommandText="SELECT COUNT(*),COALESCE(MAX(id),0) FROM messages WHERE thread=$thread";
                q.Parameters.AddWithValue("$thread",_thread);
                using var reader=q.ExecuteReader();
                reader.Read();
                _earlier=reader.GetInt32(0);
                _lastRestored=reader.GetInt64(1);
            }
            LoadEarlier(PageSize);
            try
            {
                if (GetBytes("map-folds") is { } data &&
                    JsonSerializer.Deserialize<Dictionary<long,long>>(data,Json) is { } saved)
                {
                    foreach (var pair in saved)
                        if (ReadById(pair.Key) is { } repeat && ReadById(pair.Value) is { } first
                            && ClockCorrection(repeat,first)) _folded[pair.Key]=pair.Value;
                }
            }
            catch (JsonException) { }
            catch (CryptographicException) { }
            if(_thread==0&&GetBytes("map-baseline")==null)
            {
                LoadEarlier(_earlier);
                // 旧版没有记录每次重连的边界。只识别同批连续补回、顺序相同的多组校时副本。
                foreach (var (again,first) in LegacyCorrections(_items.Select(m=>m.Read()).ToArray()))
                    if(!_folded.ContainsKey(first) && !_folded.ContainsValue(again)) _folded.TryAdd(again,first);
                using var baseline=_db.BeginTransaction();
                if(_folded.Count>0)PutBytes("map-folds",JsonSerializer.SerializeToUtf8Bytes(_folded,Json),baseline);
                PutBytes("map-baseline",[1],baseline);
                baseline.Commit();
            }
            RestoreTapbacks(deferOldTapbacks);
    }

    // 校时和点回记录可能在几千条以前。按主键核对正文，不为它们读取中间全部记录。
    private Entry? ReadById(long id)
    {
        if(_byId.TryGetValue(id,out var row))return row.Read();
        using var q=_db.CreateCommand();
        q.CommandText="SELECT at,mine,body,state,source FROM messages WHERE id=$id AND thread=$thread";
        q.Parameters.AddWithValue("$thread",_thread);
        q.Parameters.AddWithValue("$id",id);
        using var r=q.ExecuteReader();
        return r.Read()?new Entry(id,r.GetInt64(0),r.GetInt64(1)!=0,UnsealString((byte[])r[2]),r.GetString(3),r.GetString(4)):null;
    }
    private Stored[] LoadEarlier(int count,SqliteTransaction? tx=null)
    {
        count=Math.Min(count,_earlier);
        if(count<=0)return [];
        using var q=_db.CreateCommand();
        q.Transaction=tx;
        var first=_items.FirstOrDefault();
        string bound=first==null?"":" AND (at,id)<($at,$id)";
        q.CommandText="SELECT id,at,mine,body,state,source FROM messages WHERE thread=$thread"+bound+" ORDER BY at DESC,id DESC LIMIT $count";
        q.Parameters.AddWithValue("$thread",_thread);
        if(first!=null)
        {
            q.Parameters.AddWithValue("$at",first.At);
            q.Parameters.AddWithValue("$id",first.Id);
        }
        q.Parameters.AddWithValue("$count",count);
        using var r=q.ExecuteReader();
        var page=new Stored[count];
        for(int i=count-1;i>=0;i--)
        {
            if(!r.Read())throw new InvalidDataException("本地记录在读取时发生变化。");
            page[i]=new Stored(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2)!=0,(byte[])r[3],r.GetString(4),r.GetString(5));
        }
        _items.InsertRange(0,page);
        foreach(var row in page)_byId.Add(row.Id,row);
        _earlier-=count;
        return page;
    }
    // 重连清单可能跨过首页。只读到所需时间，含同毫秒的整组消息，保证匹配窗口完整。
    private void CoverFrom(long at,SqliteTransaction? tx=null)
    {
        int batch=256;
        while(_earlier>0 && at<=_items[0].At)
        {
            LoadEarlier(batch,tx);
            batch=Math.Min(batch*2,8192);
        }
    }
    private void CoverId(long id,SqliteTransaction? tx=null)
    {
        if(id==0 || _earlier==0 || _byId.ContainsKey(id))return;
        using var q=_db.CreateCommand();
        q.Transaction=tx;
        q.CommandText="SELECT at FROM messages WHERE id=$id AND thread=$thread";
        q.Parameters.AddWithValue("$thread",_thread);
        q.Parameters.AddWithValue("$id",id);
        if(q.ExecuteScalar() is long at)CoverFrom(at,tx);
    }
    private void LoadAll(CancellationToken ct)
    {
        // 每批单独取得数据库锁，搜索时允许收发和保存草稿穿插执行。
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            lock(_guard)
            {
                if(_earlier==0)return;
                LoadEarlier(1024);
            }
        }
    }

    internal bool HasWallpaper()
    {
        lock(_guard)
        {
            using var q=_db.CreateCommand();
            q.CommandText="SELECT 1 FROM config WHERE k='wallpaper'";
            return q.ExecuteScalar()!=null;
        }
    }
    internal byte[]? ReadWallpaper(){lock(_guard)return GetBytes("wallpaper");}
    internal void SetWallpaper(byte[]? image)
    {
        lock(_guard)
        {
            if(image!=null){PutBytes("wallpaper",image);return;}
            using var q=_db.CreateCommand();
            q.CommandText="DELETE FROM config WHERE k='wallpaper'";
            q.ExecuteNonQuery();
        }
    }

    private byte[]? GetBytes(string key)
    {
        using var q=_db.CreateCommand();
        q.CommandText="SELECT v FROM config WHERE k=$k";
        q.Parameters.AddWithValue("$k",Scoped(key));
        return q.ExecuteScalar() is byte[] data ? Unseal(data) : null;
    }

    private void PutBytes(string key,byte[] bytes,SqliteTransaction? tx=null)
    {
        using var q=_db.CreateCommand();
        q.Transaction=tx;
        q.CommandText="INSERT INTO config(k,v) VALUES($k,$v) ON CONFLICT(k) DO UPDATE SET v=excluded.v";
        q.Parameters.AddWithValue("$k",Scoped(key));
        q.Parameters.AddWithValue("$v",Seal(bytes));
        q.ExecuteNonQuery();
    }

    public Preferences ReadPreferences()
    {
        lock(_guard)
        {
            var v=GetBytes("settings");
            return (v is null ? new Preferences() : JsonSerializer.Deserialize<Preferences>(v,Json) ?? new Preferences()).Validate();
        }
    }
    public void SavePreferences(Preferences settings)
    {
        lock(_guard) PutBytes("settings",JsonSerializer.SerializeToUtf8Bytes(settings.Validate(),Json));
    }
    internal record CachedContact(string Device,string Number,Bluetooth.ContactCard Card);
    internal Bluetooth.ContactCard? Contact(string device) => LegacyContact(device)?.Card;
    internal CachedContact? LegacyContact(string device)
    {
        if (string.IsNullOrEmpty(device)) return null;
        lock (_guard)
        {
            try
            {
                var data=GetBytes("contact");
                var value=data==null?null:JsonSerializer.Deserialize<CachedContact>(data,Json);
                return value?.Device==device && value.Number!=null && Address.Phone(value.Number)==value.Number ? value : null;
            }
            catch(CryptographicException) { return null; }
            catch(JsonException) { return null; }
        }
    }
    public void SaveContact(string device,Bluetooth.ContactCard card,string number=Target.Number)
    {
        if(string.IsNullOrEmpty(device))return;
        lock (_guard) PutBytes("contact",JsonSerializer.SerializeToUtf8Bytes(new CachedContact(device,number,card),Json));
    }
    private string? _draftText;
    internal string DraftLine(int thread)
    {
        if(_thread!=0||thread<0)throw new ArgumentOutOfRangeException(nameof(thread));
        lock(_guard)
        {
            // 仅取这条草稿，不因侧栏预览而装载整段会话。
            string value=thread==0?Draft:_children.TryGetValue(thread,out var child)?child.Draft:
                Encoding.UTF8.GetString(GetBytes($"t{thread}:draft")??[]);
            return MessageAlert.Line(value,120);
        }
    }
    public string Draft
    {
        get { lock(_guard) return _draftText??=Encoding.UTF8.GetString(GetBytes("draft") ?? []); }
        set
        {
            lock(_guard)
            {
                if(_draftText==value)return;
                PutBytes("draft",Encoding.UTF8.GetBytes(value));
                _draftText=value;
            }
        }
    }
    // 通过稳定 ID 固定历史页的末尾。0 表示跟随最新消息，同一秒的消息按 ID 排序。
    private int End(long through)
    {
        if(through==0||!_byId.TryGetValue(through,out var last))return _items.Count;
        return LowerBound(last.At,last.Id)+1;
    }
    internal long Advance(long through,int steps,out int added)
    {
        lock(_guard)
        {
            CoverId(through);
            int i=End(through);
            added=0;
            for(;i<_items.Count;i++)
            {
                if(_hidden.Contains(_items[i].Id))continue;
                if(added==steps)return through;
                through=_items[i].Id;
                added++;
            }
            return 0;
        }
    }
    private Stored[] Slice(long through,int limit,out int total,out int newer,Stored? boundary=null)
    {
        if(boundary==null)CoverId(through);else CoverFrom(boundary.At);
        int PageEnd()=>boundary==null?End(through):After(boundary);
        while(_earlier>0)
        {
            int loadedEnd=PageEnd();
            if(loadedEnd>=(long)limit+_hidden.Count)break;
            long needed=(long)limit-loadedEnd;
            foreach(long id in _hidden)if(_byId.ContainsKey(id)&&End(id)<=loadedEnd)needed++;
            if(needed<=0)break;
            LoadEarlier((int)Math.Min(_earlier,Math.Max(256,needed)));
        }
        total=_earlier+_items.Count-_hidden.Count;
        int end=PageEnd();
        newer=_items.Count-end;
        if(newer>0)
            foreach(long id in _hidden)if(_byId.ContainsKey(id)&&End(id)>end)newer--;
        var page=new Stored[Math.Min(total-newer,limit)];
        int cursor=page.Length;
        for(int i=end-1;cursor>0;i--)
        {
            var row=_items[i];
            if(!_hidden.Contains(row.Id))page[--cursor]=row;
        }
        return page;
    }
    // 边栏只需要按时间排在前面的命中。每次复制一小段引用，解密在锁外进行，
    // 找够当前页后立即停止，不为计数遍历更早的记录。
    internal IEnumerable<Entry> LatestMatches(string term,int limit,long cutoff,CancellationToken ct)
    {
        Stored? before=null;
        int count=0;
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            Stored[] part;
            lock(_guard)
            {
                int end=before==null?_items.Count:LowerBound(before.At,before.Id);
                if(end==0&&_earlier>0)
                {
                    LoadEarlier(1024);
                    end=before==null?_items.Count:LowerBound(before.At,before.Id);
                }
                if(end==0||_items[end-1].At<cutoff)yield break;
                int start=Math.Max(0,end-(before==null?192:1024));
                before=_items[start];
                part=new Stored[end-start];_items.CopyTo(start,part,0,part.Length);
                if(_hidden.Count>0)part=Array.FindAll(part,x=>!_hidden.Contains(x.Id));
            }
            if(part.Length>512&&part[0].At>=cutoff)Warm(part,ct);
            for(int i=part.Length-1;i>=0;i--)
            {
                ct.ThrowIfCancellationRequested();
                if(part[i].At<cutoff)yield break;
                var row=part[i].Read();
                if(!row.Body.Contains(term,StringComparison.OrdinalIgnoreCase))continue;
                yield return row;
                if(++count>=limit)yield break;
            }
        }
    }
    internal void PrepareSearch(CancellationToken ct)
    {
        Stored[] snapshot;
        lock(_guard) snapshot=_items.ToArray();
        // 从最近的记录往前，分批读取再解密。让标题、草稿及首批匹配能在批次间取得锁。
        while(true)
        {
            Warm(snapshot,ct);
            ct.ThrowIfCancellationRequested();
            lock(_guard)
            {
                if(_earlier==0)return;
                snapshot=LoadEarlier(1536);
            }
        }
    }
    // 搜索刚打开时仅返回从末尾连续、且已经解密的记录中的命中。不会等待旧消息。
    internal List<Entry> RecentMatches(string query,int limit,CancellationToken ct)
    {
        Stored[] rows;
        Dictionary<long,Tapback> marks;
        lock(_guard)
        {
            int start=_items.Count;
            // 已折叠的点回无需解密，不能让它们截断已经可查的首屏正文。
            while(start>0&&(_items[start-1].Value.IsValueCreated||_hidden.Contains(_items[start-1].Id)))start--;
            rows=new Stored[_items.Count-start];
            _items.CopyTo(start,rows,0,rows.Length);
            if(_hidden.Count>0)rows=Array.FindAll(rows,x=>!_hidden.Contains(x.Id));
            marks=_marks;
        }
        var found=new List<Entry>();
        for(int i=rows.Length-1;i>=0&&found.Count<limit;i--)
        {
            ct.ThrowIfCancellationRequested();
            var row=rows[i].Read();
            if(row.Body.Contains(query,StringComparison.OrdinalIgnoreCase))found.Add(WithMark(row,marks));
        }
        found.Reverse();
        return found;
    }
    private static void Warm(Stored[] rows,CancellationToken ct)
    {
        if(!rows.Any(row=>!row.Value.IsValueCreated))return;
        var options=new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount/2,1,8)};
        // 优先处理靠近末尾的消息。分块间响应取消，同一个条目最多解密一次。
        Parallel.For(0,(rows.Length+31)/32,options,b=>{
            int end=rows.Length-b*32;
            for(int i=end-1;i>=Math.Max(0,end-32);i--)rows[i].Read();
        });
    }
    public IReadOnlyList<Entry> Get(string query,int limit,out int total,CancellationToken ct=default) =>
        GetPage(query,limit,0,out total,out _,ct);
    internal IReadOnlyList<Entry> GetPage(string query,int limit,long through,out int total,out int newer,CancellationToken ct=default)
    {
        limit=Math.Max(1,limit);
        bool search=!string.IsNullOrWhiteSpace(query);
        Stored[] snapshot;
        ct.ThrowIfCancellationRequested();
        if(search)LoadAll(ct);
        Dictionary<long,Tapback> marks;
        lock(_guard)
        {
            snapshot=Slice(search?0:through,search?int.MaxValue:limit,out total,out newer);
            marks=_marks;
        }
        if(!search)
        {
            if(snapshot.Length>=64&&!snapshot[0].Value.IsValueCreated)Warm(snapshot,ct);
            var result=new Entry[snapshot.Length];
            for(int i=0;i<result.Length;++i)
            {
                ct.ThrowIfCancellationRequested();
                result[i]=WithMark(snapshot[i].Read(),marks);
            }
            return result;
        }
        // 只在复制引用时持有数据库锁。长会话搜索可由后续输入、新消息或退出取消。
        var found=new List<Entry>(Math.Min(snapshot.Length,limit));
        total=0;
        if(snapshot.Length>512)Warm(snapshot,ct);
        for(int i=snapshot.Length-1;i>=0;i--)
        {
            ct.ThrowIfCancellationRequested();
            var row=snapshot[i].Read();
            if(!row.Body.Contains(query,StringComparison.OrdinalIgnoreCase))continue;
            ++total;
            if(found.Count<limit)found.Add(WithMark(row,marks));
        }
        found.Reverse();
        return found;
    }
    private Entry Insert(long at,bool mine,string body,string state,string source,SqliteTransaction tx)
    {
        using var q=_db.CreateCommand();
        q.Transaction=tx;
        q.CommandText="INSERT INTO messages(at,mine,body,state,source,thread) VALUES($at,$mine,$body,$state,$source,$thread); SELECT last_insert_rowid()";
        q.Parameters.AddWithValue("$thread",_thread);
        q.Parameters.AddWithValue("$at",at);
        q.Parameters.AddWithValue("$mine",mine?1:0);
        q.Parameters.AddWithValue("$body",Seal(body));
        q.Parameters.AddWithValue("$state",state);
        q.Parameters.AddWithValue("$source",source);
        long id = (long)q.ExecuteScalar()!;
        return new Entry(id,at,mine,body,state,source);
    }
    public Entry BeginSend(string text,string source)=>BeginSend(text,source,this);
    internal Entry BeginSend(string text,string source,History? draftOwner)
    {
        lock(_guard)
        {
            // 自动跟随可能将当前编辑器的文字发往另一个地址。只清除这份草稿，与插入发送记录一起提交。
            if(draftOwner!=null&&draftOwner._root!=_root)throw new InvalidOperationException("草稿不属于当前消息库。");
            long now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
            CoverFrom(now);
            using var tx=_db.BeginTransaction();
            var entry = Insert(now,true,text,"sending",source,tx);
            draftOwner?.PutBytes("draft",Array.Empty<byte>(),tx);
            tx.Commit();
            if(draftOwner!=null)draftOwner._draftText="";
            var row=new Stored(entry);
            _byId.Add(row.Id,row);
            _indexedThrough=Math.Max(_indexedThrough,row.Id);
            _indexDirty=true;
            if(_items.Count==0||_items[^1].At<=row.At)_items.Add(row);
            else _items.Insert(LowerBound(row.At+1),row);
            return entry;
        }
    }
    public void FinishSend(long id,string state)
    {
        lock(_guard)
        {
            if(!_byId.TryGetValue(id,out var row))return;
            int i=LowerBound(row.At,id);
            using var q=_db.CreateCommand();
            q.CommandText="UPDATE messages SET state=$s WHERE id=$i AND thread=$thread";
            q.Parameters.AddWithValue("$thread",_thread);
            q.Parameters.AddWithValue("$s",state);
            q.Parameters.AddWithValue("$i",id);
            q.ExecuteNonQuery();
            _items[i]=_byId[id]=new Stored(row.Read() with { State=state });
            if(_tapEvents.Count>0 && row.At<=_lastTapAt)
                UpdateTapbacks([_items[i].Read()],false);
        }
    }
    private int LowerBound(long at,long id=0)
    {
        int lo=0,hi=_items.Count;
        while(lo<hi)
        {
            int mid=lo+((hi-lo)>>1);
            var item=_items[mid];
            if(item.At<at || item.At==at && item.Id<id)lo=mid+1;else hi=mid;
        }
        return lo;
    }

    // iOS 重建 MAP 会话时会把部分消息的收件时间向前校正数秒。只处理新增记录时间
    // 更早、方向和正文完全相同的情况。同一份手机清单里同时存在的条目永远保留。
    private static bool ClockCorrection(Entry repeat,Entry first) =>
        repeat is {Source:"bt",Mine:false,State:"received"} &&
        first is {Source:"bt",Mine:false,State:"received"} &&
        repeat.Id>first.Id && first.At-repeat.At is >=1000 and <=5000 && repeat.Body==first.Body;

    internal static Dictionary<long,long> LegacyCorrections(IReadOnlyList<Entry> ordered)
    {
        // 输入与时间线顺序一致。孤立的相同文字，或有多个可能原件时，宁可保留。
        var candidates=new List<(Entry Again,Entry First)>();
        for(int i=0;i<ordered.Count;i++)
        {
            var row=ordered[i];
            Entry? match=null;
            for(int j=i+1;j<ordered.Count && ordered[j].At-row.At<=5000;j++)
            {
                if(!ClockCorrection(row,ordered[j]))continue;
                if(match!=null){match=null;break;}
                match=ordered[j];
            }
            if(match!=null)candidates.Add((row,match));
        }
        var result=new Dictionary<long,long>();
        candidates.Sort((a,b)=>a.Again.Id.CompareTo(b.Again.Id));
        for(int i=0;i<candidates.Count;)
        {
            int end=i+1;
            while (end<candidates.Count && candidates[end].Again.Id==candidates[end-1].Again.Id+1
                && candidates[end].First.Id>candidates[end-1].First.Id && candidates[end].First.Id<candidates[i].Again.Id)
                end++;
            if(end-i>=3)
            {
                var batch=candidates.GetRange(i,end-i);
                if(batch.Select(x=>x.Again.Body).Distinct(StringComparer.Ordinal).Count()>=3)
                    foreach(var pair in batch)result[pair.Again.Id]=pair.First.Id;
            }
            i=end;
        }
        return result;
    }

    private bool ReconcileBluetooth(HashSet<long> current)
    {
        if (current.Count==0) return false;
        bool changed=false;
        var used=new HashSet<long>();
        foreach (var pair in _folded.ToArray())
            if (current.Contains(pair.Key) && (current.Contains(pair.Value)||!used.Add(pair.Value)))
                changed|=_folded.Remove(pair.Key);
        var roots=_folded.Values.ToHashSet();
        // 手机只列出一小段记录。按时间检查这些候选，不必每次轮询都扫描整段会话。
        foreach(var repeat in current.Select(id=>_byId[id]).OrderBy(x=>x.At).ThenBy(x=>x.Id))
        {
            if (_folded.ContainsKey(repeat.Id)||roots.Contains(repeat.Id)||repeat is not {Mine:false,Source:"bt",State:"received"})continue;
            for (int j=LowerBound(repeat.At+1000);j<_items.Count && _items[j].At-repeat.At<=5000;j++)
            {
                var first=_items[j];
                if (current.Contains(first.Id)||_folded.ContainsKey(first.Id)||used.Contains(first.Id)
                    ||repeat.Id<=first.Id||first.At-repeat.At<1000||first is not {Mine:false,Source:"bt",State:"received"}
                    ||!ClockCorrection(repeat.Read(),first.Read())) continue;
                _folded[repeat.Id]=first.Id;
                used.Add(first.Id);roots.Add(first.Id);changed=true;break;
            }
        }
        if(changed) PutBytes("map-folds",JsonSerializer.SerializeToUtf8Bytes(_folded,Json));
        return changed;
    }

    internal long LocalId(Observed row)
    {
        lock(_guard)
        {
            if(!_seen.TryGetValue((row.Source,row.Identity),out long id))
                id=Lookup(row,Token(row),null);
            if(id==0)return 0;
            id=_folded.GetValueOrDefault(id,id);
            if(_hidden.Contains(id))return _tapEvents.FirstOrDefault(x=>x.Id==id)?.Target??0;
            return id;
        }
    }
    private string Token(Observed row)
    {
        int size=Encoding.UTF8.GetByteCount(row.Source)+1+Encoding.UTF8.GetByteCount(row.Identity);
        Span<byte> input=size<=512?stackalloc byte[size]:new byte[size];
        int at=Encoding.UTF8.GetBytes(row.Source,input);
        input[at++]=(byte)':';
        Encoding.UTF8.GetBytes(row.Identity,input[at..]);
        Span<byte> digest=stackalloc byte[SHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key,input,digest);
        return Convert.ToHexString(digest);
    }
    public List<Entry> Import(IEnumerable<Observed> rows) => Import(rows,out _);
    // iPhone 每次只返回近期的一小批。通过主键查询本轮出现的标识，后续轮询直接命中内存。
    // 不在启动时为每一条历史观测分配十六进制字符串与哈希表项。
    private long Lookup(Observed row,string token,SqliteTransaction? tx)
    {
        if(_lastRestored==0)return 0;
        // 所有会话共用同一个连接和锁，批量比对时只编译一次查询。
        if(_root._observation==null)
        {
            var command=_root._observation=_db.CreateCommand();
            command.CommandText="SELECT id FROM observed WHERE k=$k";
            command.Parameters.Add("$k",SqliteType.Text);
        }
        var q=_root._observation;
        q.Transaction=tx;
        q.Parameters[0].Value=token;
        if(q.ExecuteScalar() is not long found)return 0;
        _seen[(row.Source,row.Identity)]=found;
        _sources.Add((found,row.Source));
        return found;
    }
    private bool HasSource(long id,string source,SqliteTransaction tx)
    {
        if(id>_lastRestored)return false;
        using var q=_db.CreateCommand();
        q.Transaction=tx;
        q.CommandText="SELECT 1 FROM observed WHERE id=$i AND source=$s LIMIT 1";
        q.Parameters.AddWithValue("$i",id);
        q.Parameters.AddWithValue("$s",source);
        if(q.ExecuteScalar()==null)return false;
        _sources.Add((id,source));
        return true;
    }
    public List<Entry> Import(IEnumerable<Observed> rows,out bool viewChanged)
    {
        lock(_guard)
        {
            // 只比较已核对的蓝牙标识序列，不缓存正文，也不假定调用方的数组不可变。
            if(rows is IReadOnlyList<Observed> known&&_previousBluetooth!=null&&
                _previousOrder is { } order&&known.Count==order.Length)
            {
                int i=0;
                for(;i<order.Length;i++)
                {
                    var row=known[i];
                    if(row.Mine||row.Source!="bt"||row.Identity!=order[i]||string.IsNullOrWhiteSpace(row.Body)||row.Body.Length>300000)break;
                }
                if(i==order.Length){viewChanged=false;return [];}
            }
            _previousOrder=null;
            var adds=new List<Entry>();
            var associations=new List<(Observed Row,long Id)>();
            var tokens=new HashSet<string>();
            var bluetooth=new HashSet<long>();
            var reservations=new HashSet<(long,string)>();
            SqliteTransaction? tx=null;
            bool batchLookup=_lastRestored!=0&&rows is IReadOnlyCollection<Observed>{Count:>=16};
            try
            {
                foreach (var row in rows)
                {
                    if (row.Source is not ("bt" or "link" or "demo") || string.IsNullOrWhiteSpace(row.Body) || row.Body.Length>300000) continue;
                    string? token=null;
                    if(!_seen.TryGetValue((row.Source,row.Identity),out long existing))
                    {
                        token=Token(row);
                        if(!tokens.Add(token))continue;
                        // 首次核对长清单只建立一次 SQLite 读快照，缺少记录时原地升级为写事务。
                        if(batchLookup)tx??=_db.BeginTransaction(deferred:true);
                        existing=Lookup(row,token,tx);
                    }
                    if (existing!=0)
                    {
                        if(row.Source=="bt" && !row.Mine)
                        {
                            CoverId(existing,tx);
                            bluetooth.Add(existing);
                        }
                        continue;
                    }
                    // 迟到的旧消息需要先覆盖完整的双通道匹配时间窗，之后才允许插入。
                    CoverFrom(row.At-65000,tx);
                    tx ??= _db.BeginTransaction();
                    // 一个来源对每条消息只绑定一次。相同分钟内的两条相同文字不能折叠。
                    Entry? match=null;
                    long distance=long.MaxValue;
                    for(int i=LowerBound(row.At-65000);i<_items.Count && _items[i].At<=row.At+65000;i++)
                    {
                        var m=_items[i];
                        long dt=Math.Abs(m.At-row.At);
                        if(m.Mine!=row.Mine||m.State=="failed"||dt>=distance||(!m.Mine&&m.At/60000!=row.At/60000)
                            ||reservations.Contains((m.Id,row.Source))||_sources.Contains((m.Id,row.Source))
                            ||m.Read().Body!=row.Body||HasSource(m.Id,row.Source,tx))continue;
                        distance=dt;match=m.Read();
                    }
                    if (match is null)
                    {
                        match = Insert(row.At,row.Mine,row.Body,row.Mine ? "mirrored" : "received",row.Source,tx);
                        adds.Add(match);
                    }
                    reservations.Add((match.Id,row.Source));
                    if(row.Source=="bt" && !row.Mine)bluetooth.Add(match.Id);
                    using var q=_db.CreateCommand();
                    q.Transaction=tx;
                    q.CommandText="INSERT INTO observed(k,id,source) VALUES($k,$i,$s)";
                    q.Parameters.AddWithValue("$k",token);
                    q.Parameters.AddWithValue("$i",match.Id);
                    q.Parameters.AddWithValue("$s",row.Source);
                    q.ExecuteNonQuery();
                    associations.Add((row,match.Id));
                }
                tx?.Commit();
            }
            finally { tx?.Dispose(); }
            foreach (var item in associations)
            {
                _seen[(item.Row.Source,item.Row.Identity)]=item.Id;
                _sources.Add((item.Id,item.Row.Source));
            }
            bool ordered=true;
            foreach(var added in adds)
            {
                if(!added.Mine)_lastIncoming=null;
                if(_items.Count>0&&added.At<_items[^1].At)ordered=false;
                var row=new Stored(added);
                _items.Add(row);
                _byId.Add(row.Id,row);
            }
            if(!ordered)_items.Sort((x,y)=>x.At==y.At?x.Id.CompareTo(y.Id):x.At.CompareTo(y.At));
            // 同一份手机清单重放时仍处理已读与句柄，但不重复排序和校时。
            bool same=adds.Count==0&&_previousBluetooth!=null&&_previousBluetooth.SetEquals(bluetooth);
            viewChanged=!same&&ReconcileBluetooth(bluetooth);
            if(!same)_previousBluetooth=bluetooth.Count==0?null:bluetooth;
            if(rows is IReadOnlyList<Observed> sequence&&sequence.Count>=16&&sequence.Count==bluetooth.Count)
            {
                var ids=new string[sequence.Count];
                for(int i=0;i<ids.Length;i++)ids[i]=sequence[i].Identity;
                _previousOrder=ids;
            }
            if(adds.Count>0||viewChanged)viewChanged|=UpdateTapbacks(adds,viewChanged);
            if(_hidden.Count>0)adds.RemoveAll(x=>_hidden.Contains(x.Id));
            return adds;
        }
    }

    public void Dispose()
    {
        lock(_guard)
        {
            if (_disposed) return;
            _disposed=true;
            foreach(var child in _children.Values)child.Dispose();
            // 这是可重建的缓存。写入失败时保留原始消息，下次仅补算尚未覆盖的部分。
            try { SaveTapbacks(); }
            catch(SqliteException) { }
            catch(CryptographicException) { }
            CryptographicOperations.ZeroMemory(_key);
            if(_thread==0){_observation?.Dispose();_db.Dispose();}
        }
    }
}
