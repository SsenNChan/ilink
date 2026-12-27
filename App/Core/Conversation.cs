using PokeDesk.Bluetooth;


namespace PokeDesk.Core;

// 只使用本轮新收且已经去重的记录，和窗口中正在显示的搜索、历史页无关。
internal readonly record struct MessageAlert(int Count,string Text,int Thread=0,bool ContentChanged=true)
{
    internal string Preview=>Count==1?Line(Text,200):Text;
    internal static MessageAlert From(IEnumerable<Entry> added,long cutoff)
    {
        var rows=added.Where(x=>!x.Mine && x.At>=cutoff && x.State=="received")
            .OrderBy(x=>x.At).ThenBy(x=>x.Id).ToArray();
        if(rows.Length==0)return new(0,"");
        // 单条来信保留换行供域名绑定格式识别，展示预览时才压缩和截断。
        if(rows.Length==1)return new(1,rows[0].Body);
        string text=string.Join("\n",rows.TakeLast(3).Select(x=>Line(x.Body,62)));
        return new(rows.Length,text);
    }

    // 托盘通知有长度限制。按完整的字素截断，避免在代理对和组合字符中间切开。
    internal static string Line(string value,int limit)
    {
        var s=Regex.Replace(value,@"[\s\p{Cc}]+"," ").Trim();
        if(s.Length<=limit)return s;
        var it=StringInfo.GetTextElementEnumerator(s);
        int end=0;
        while(it.MoveNext() && it.ElementIndex<limit)end=it.ElementIndex;
        return s[..end]+"…";
    }
}

internal sealed class Settings(History db)
{
    private readonly object _gate=new();
    private Preferences _settings=db.ReadPreferences();
    public Preferences Value { get { lock(_gate) return _settings; } }
    public void Update(Func<Preferences,Preferences> edit)
    {
        lock (_gate)
        {
            var next=edit(_settings).Validate();
            if (_settings==next) return;
            db.SavePreferences(next);
            _settings=next;
        }
    }
}

// 只有持有 _transportGate 的操作可以读写蓝牙。切换连接时停止旧会话，绝不重放发送请求。
internal sealed class Conversation(History history,Settings settings,Func<ITransport>? isolated=null,Inbox? inbox=null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _pulse=new(0,1);
    private readonly SemaphoreSlim _transportGate=new(1,1);
    private readonly CancellationTokenSource _lifetime=new();
    private ITransport? _active;
    private volatile LinkState _state=Connecting;
    private static LinkState Connecting => new("connecting","正在连接","正在检查这台电脑与 iPhone 的连接。");
    private Task? _loop;
    private int _generation;
    private CancellationTokenSource? _reading;
    private int _attached=-1;
    private int _sending;
    private int _backoff;
    private long _lastSend;
    private readonly long _opened=DateTimeOffset.Now.ToUnixTimeMilliseconds();
    private DateTimeOffset _lastRead;
    public event Action? StateChanged;
    public event Action<int>? Readable;
    public event Action<MessageAlert>? Changed;
    internal readonly Inbox Book=inbox??new Inbox(history,settings.Value.BoundDevice);
    private readonly Dictionary<int,Dictionary<long,List<Observed>>> _handles=[];
    // 本机消息主键在所有地址间唯一。只记录本轮已经回写的条目，复用原始清单而不修改它。
    private readonly HashSet<long> _processedReads=[];
    internal int ReadConfirmed {get;private set;}
    internal int ReadRejected {get;private set;}
    public LinkState State => _state;
    public bool Sending => Volatile.Read(ref _sending)!=0;
    public int Epoch => Volatile.Read(ref _generation);

    public void Start() => _loop ??= Task.Run(Loop);
    public void Signal()
    {
        try { _pulse.Release(); } catch(SemaphoreFullException) { } catch(ObjectDisposedException) { }
    }
    public void Reconnect()
    {
        Interlocked.Increment(ref _generation);
        // 取消正在等待旧设备的读取。发送和已读写入使用独立令牌，不在这里中断。
        try{_ = Volatile.Read(ref _reading)?.CancelAsync();}catch(ObjectDisposedException){}
        Set(Connecting,true);
        Signal();
    }
    private void Set(LinkState status,bool force=false)
    {
        bool change=force||_state!=status;
        _state=status;
        if (change) StateChanged?.Invoke();
    }

    private async Task Drop()
    {
        if (_active is null) return;
        try { await _active.DisposeAsync(); } catch { }
        _active=null;
    }
    private Direct NewDirect() => new(()=>settings.Value.BoundDevice, k=>settings.Update(x=> string.IsNullOrEmpty(x.BoundDevice)? x with {BoundDevice=k}:x),Signal);

    private async Task<Snapshot> Read(int generation,CancellationToken ct)
    {
        if (_attached!=generation)
        {
            await Drop();
            _attached=generation;
            _backoff=0;
            _handles.Clear();
        }
        _active ??= isolated?.Invoke() ?? NewDirect();
        return await _active.ReadAsync(ct);
    }

    // 只使用当前连接刚刚核对过的句柄。窗口给的是本机记录 ID，不能自行指定手机句柄。
    public async Task Seen(int thread,IReadOnlySet<long>? visible,int epoch)
    {
        if(epoch!=Epoch)return;
        if(Book.Seen(thread,visible,out var targets))Changed?.Invoke(new(0,"",thread,false));
        if(!settings.Value.SyncRead||!State.Ready)return;
        foreach(int member in targets)
            await SeenAddress(thread,member,visible,epoch);
    }
    private async Task SeenAddress(int origin,int thread,IReadOnlySet<long>? visible,int epoch)
    {
        bool held=false;
        try
        {
            await _transportGate.WaitAsync(_lifetime.Token);held=true;
            if(epoch!=Epoch||_attached!=epoch||_active==null||!Book.Related(origin,thread)||!_handles.TryGetValue(thread,out var map))return;
            foreach(var (id,items) in map)
            {
                if(_processedReads.Contains(id)||visible!=null&&!visible.Contains(id))continue;
                foreach(var entry in items)
                {
                    if(epoch!=Epoch||!settings.Value.SyncRead||Book.Get(thread)==null)return;
                    if(await _active.SetReadAsync(entry,_lifetime.Token))ReadConfirmed++;
                    else ReadRejected++;
                }
                _processedReads.Add(id);
            }
            if(visible==null)_handles.Remove(thread);
        }
        catch(OperationCanceledException){}
        finally{if(held)_transportGate.Release();}
    }

    private async Task Loop()
    {
        var ct=_lifetime.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _transportGate.WaitAsync(ct);
                try
                {
                    int generation=Epoch;
                    Snapshot read;
                    using(var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        Volatile.Write(ref _reading,attempt);
                        try
                        {
                            if(generation!=Epoch)continue;
                            read=await Read(generation,attempt.Token);
                        }
                        catch(Exception) when(generation!=Epoch){continue;}
                        finally{Interlocked.CompareExchange(ref _reading,null,attempt);}
                    }
                    if (generation!=Epoch) continue;
                    string device=settings.Value.BoundDevice;
                    if(generation!=Epoch)continue;
                    Book.Bind(device,()=>generation==Epoch);
                    if(generation!=Epoch)continue;
                    _lastRead=DateTimeOffset.Now;
                    Set(read.State);
                    long cutoff=Math.Max(_opened-60000,DateTimeOffset.Now.AddMinutes(-4).ToUnixTimeMilliseconds());
                    _handles.Clear();
                    _processedReads.Clear();
                    bool signaled=false;
                    foreach(var batch in Book.Import(read.Items,device,()=>generation==Epoch&&!ct.IsCancellationRequested))
                    {
                        if(generation!=Epoch)break;
                        if(batch.Handles.Count>0)_handles[batch.Thread]=batch.Handles;
                        // 先固定提醒数量，避免界面清除未读时漏掉阅读历史期间的「新消息」提示。
                        MessageAlert? alert=null;
                        if(batch.Changed)
                        {
                            var unseen=Book.Get(batch.Thread)?.Unseen?.ToHashSet()??[];
                            alert=MessageAlert.From(batch.Added.Where(x=>unseen.Contains(x.Id)),cutoff)
                                with{Thread=batch.Thread,ContentChanged=batch.ContentChanged};
                        }
                        // 本机已读不依赖手机是否提供句柄，也不受回写开关影响。
                        if(!signaled&&(batch.Changed||batch.Handles.Count!=0&&settings.Value.SyncRead)&&Book.Related(batch.Thread,Book.ActiveId))
                        {
                            signaled=true;
                            Readable?.Invoke(batch.Thread);
                        }
                        if(alert is { } incoming)Changed?.Invoke(incoming);
                    }
                }
                finally { _transportGate.Release(); }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { break; }
            catch (Exception)
            {
                Set(new LinkState("fault","同步暂停","无法读取消息或保存本地记录。请检查磁盘空间及设备连接，稍后将自动重试。"));
            }
            var state=_state;
            int delay;
            if (state.Ready)
            {
                _backoff=0;
                delay=_active is Direct bt
                    ? (bt.PushActive && Environment.TickCount64-Interlocked.Read(ref _lastSend)>30000 ? 15000 : 2800)
                    : 2200;
            }
            else delay=Math.Min(24000,2500*(1<<Math.Min(4,_backoff++)));
            try { await _pulse.WaitAsync(delay,ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<Result> Send(string text,string via,int epoch,int thread,string? replyTo=null)
    {
        if (Interlocked.CompareExchange(ref _sending,1,0)!=0) return Result.No("上一条消息还在提交。");
        bool acquired=false;
        Entry? item=null;
        History? store=null;
        try
        {
            string body;
            try { body=Target.Text(text); } catch (ArgumentException e) { return Result.No(e.Message); }
            if (!settings.Value.Acknowledged && isolated==null) return Result.No("请先确认 iPhone 的发送方式。");
            acquired=await _transportGate.WaitAsync(5000,_lifetime.Token);
            if (!acquired || _active is null || !_state.Ready || _active.Via!=via || _attached!=epoch || Epoch!=epoch
                || DateTimeOffset.Now-_lastRead>TimeSpan.FromSeconds(50))
                return Result.No("连接已变化，没有发送。请确认连接后再试。");
            var prefs=settings.Value;
            string number;
            int editor=thread;
            // 等同步批次释放蓝牙后再取最新来信。通知里的快捷回复仍只发送给原通知地址。
            lock(history.Sync)
            {
                var recipient=replyTo==null?Book.ReplyAddress(thread):Book.Get(thread);
                if(recipient==null||recipient.Device!=prefs.BoundDevice||
                    (replyTo==null?Book.ActiveId!=thread:recipient.Number!=replyTo||Book.Muted(thread)||!prefs.Notify)||
                    Address.Recipient(recipient.Number) is not { } target)
                    return Result.No("收件人已变化，没有发送。");
                number=target;
                thread=recipient.Id;
                store=Book.Store(thread);
                item=store.BeginSend(body,via,replyTo==null?Book.Store(editor):null);
                Book.RefreshSent(editor,thread);
            }
            Changed?.Invoke(new(0,"",thread));
            var result=await _active.SendAsync(number,body,_lifetime.Token);
            store.FinishSend(item.Id,result.State);
            Interlocked.Exchange(ref _lastSend,Environment.TickCount64);
            if (result.State!="submitted") Set(Connecting);
            return result;
        }
        catch
        {
            if (item is null) return Result.No("无法准备发送，草稿仍在输入框中。");
            try { store!.FinishSend(item.Id,"unknown"); } catch { }
            return Result.Unknown;
        }
        finally
        {
            if (acquired) _transportGate.Release();
            Volatile.Write(ref _sending,0);
            if(item!=null){Book.Refresh(thread);Changed?.Invoke(new(0,"",thread));}
            Signal();
        }
    }
    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        if (_loop is not null)
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(4)); } catch { }
        if (await _transportGate.WaitAsync(1600))
        {
            try { await Drop(); } finally { _transportGate.Release(); }
        }
    }
}
