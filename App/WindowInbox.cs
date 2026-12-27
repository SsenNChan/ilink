using System.Windows;
using PokeDesk.Bluetooth;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    private Inbox _book=>_connection.Book;
    private int _shown=-2;
    private CancellationTokenSource? _finding;
    private int _revision;
    internal int Revision=>_revision;
    private bool _chatVisible;
    private Dialog[]? _publishedRows;
    private readonly System.Windows.Threading.DispatcherTimer _selectionTimer=new(){Interval=TimeSpan.FromMilliseconds(400)};
    private Task _selectionWrite=Task.CompletedTask;
    private readonly Dictionary<int,Dialog> _summaries=[];
    private object Summary(Dialog d)
    {
        var address=d.Link==null?d:_book.ReplyAddress(d.Id)??d;
        return new{d.Id,address.Number,d.Name,d.At,d.Preview,d.Mine,d.Pinned,d.Muted,
            d.Unread,d.HasDraft,draftLine=_book.DraftLine(d),photo=_book.PhotoSource(d),d.LastId,
            endpoints=_book.Endpoints(d.Id),replyId=address.Id,followIncoming=!address.FixedReply};
    }
    private void PublishInbox()
    {
        if(_exiting||_session==null)return;
        var rows=_book.VisibleRows();
        if(_ready&&ReferenceEquals(rows,_publishedRows))return;
        _badge=rows.Where(d=>!d.Muted).Sum(d=>d.Unread);
        UpdateTray();
        if(_ready&&!_parked)
        {
            bool reset=_publishedRows==null||_publishedRows.Length>0&&_publishedRows[0].Device!=_book.Device;
            if(reset)_summaries.Clear();
            var delta=new List<object>();
            bool ordered=!reset&&_publishedRows!.Length==rows.Length;
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];
                if(ordered&&_publishedRows![i].Id!=row.Id)ordered=false;
                if(_summaries.TryGetValue(row.Id,out var last)&&ReferenceEquals(last,row))continue;
                _summaries[row.Id]=row;
                delta.Add(Summary(row));
            }
            if(reset)Tell("inbox",new{rows=delta});
            else if(delta.Count!=0||!ordered)
            {
                int[]? order=ordered?null:rows.Select(x=>x.Id).ToArray();
                if(order!=null&&_summaries.Count>rows.Length)
                {
                    var retained=order.ToHashSet();
                    foreach(var id in _summaries.Keys.Where(id=>!retained.Contains(id)).ToArray())_summaries.Remove(id);
                }
                Tell("inboxPatch",new{rows=delta,order});
            }
            _publishedRows=rows;
        }
        QueueCard();
    }
    private void ShowThread(long message=0,long anchor=0)
    {
        _finding?.Cancel();_searchWork?.Cancel();_searchWork=null;_pageRequest?.Cancel();
        _prepared=Task.CompletedTask;
        _through=_focus=0;_query="";
        _beforeSearch=_limit=History.PageSize;
        var d=_book.Active;
        _shown=d?.Id??-1;
        _revision++;_chatVisible=false;
        _draft=d==null?"":_history.Draft;
        if(d!=null&&message>0){_through=_history.Advance(message,History.PageSize/2,out _);_focus=message;}
        else if(d!=null&&anchor>0)_through=_history.Advance(anchor,History.PageSize/2,out _);
        // 普通切换一次递交标题、草稿和最新一页，避免出现前一帧的空白对话。
        int total=0,newer=0;
        var rows=d==null?Array.Empty<Entry>():message>0?null:_history.GetPage("",History.PageSize,_through,out total,out newer);
        _liveRows=_through==0?rows:null;
        PublishInbox();
        var address=_book.ReplyAddress(_shown);
        Tell("thread",new{id=_shown,revision=_revision,anchor,draft=_draft,number=address==null?"":Address.Display(address.Number),
            name=d?.Name??"",photo=_book.PhotoSource(d),
            canSend=address!=null&&Address.Recipient(address.Number)!=null,
            page=rows==null?null:new{rows,total,query="",focus=0,newer}});
        if(rows==null)PublishMessages();
        RefreshContactIfDue();
    }
    private void OpenThread(int id,long message=0,long anchor=0)
    {
        if(_handlingSend||_connection.Sending||!_book.Select(id,deferSelection:true))return;
        // 连续切换只保存最后一次选择。草稿、已读状态和消息仍立即写入。
        _selectionTimer.Stop();
        _selectionTimer.Start();
        ShowThread(message,anchor);
    }
    private async Task SaveSelection()
    {
        try{await Task.Run(_book.PersistSelection);}
        catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException or CryptographicException)
        {Tell("notice","未能保存上次打开的会话。");}
    }
    private void CreateThread(string number)
    {
        if(_handlingSend||_connection.Sending)return;
        if(Address.Recipient(number) is not { } address){Tell("notice","请输入有效的电话号码或信息地址。");return;}
        string key=Address.Key(address);
        var entry=_directory?.FirstOrDefault(d=>Address.Key(d.Number)==key&&
            (_addressBook==null||_addressBook.Find(d.Number).Card==d.Card));
        var row=_book.Ensure(address,entry?.Name??"");
        if(entry is {Photo.Length:>0})_book.SetContact(row.Id,row.Device,new(entry.Name,entry.Photo));
        // 新建信息时指定的完整地址是手动选择，不应被此前另一地址的来信改投。
        if(row.Link.HasValue)_book.SetReplyAddress(row.Id,row.Id);
        OpenThread(row.Id);
    }
    private async Task SearchInbox(string value,string filter,int size,int ticket)
    {
        _finding?.Cancel();
        string term=value.Trim();
        if(term.Length==0||term.Length>160)return;
        int limit=Math.Clamp(size,120,2400);
        using var work=new CancellationTokenSource();
        _finding=work;
        string device=_book.Device;
        void Reply(SearchHit[] rows,bool partial=false,bool more=false)
        {
            if(_finding==work&&!work.IsCancellationRequested&&_book.Device==device)
                Tell("matches",new{term,rows,partial,more,ticket});
        }
        try
        {
            var hits=await Task.Run(()=>_book.Search(term,work.Token,filter,limit+1,
                limit>120?null:rows=>Ui(()=>Reply(rows,true))),work.Token);
            Reply(hits.Length>limit?hits[..limit]:hits,false,hits.Length>limit&&limit<2400);
        }
        catch(OperationCanceledException){}
        catch(Exception)
        {
            if(_finding==work&&!work.IsCancellationRequested)
            {
                Reply([]);Tell("notice","无法读取部分会话，请稍后再试。");
            }
        }
        finally{if(_finding==work)_finding=null;}
    }
    private void ThreadAction(int id,string action,int before)
    {
        if(_handlingSend||_connection.Sending)return;
        if(action=="read"){_=Acknowledge(id,null,_connection.Epoch);return;}
        if(_book.Modify(id,action,before))
        {
            if(_shown!=_book.ActiveId)ShowThread();else PublishInbox();
        }
    }
    private async Task Acknowledge(int id,IReadOnlySet<long>? visible,int epoch)
    {
        try
        {
            await _connection.Seen(id,visible,epoch);
            if(!_exiting)foreach(int member in _book.Members(id))
                if(_book.Get(member)?.Unread==0)_alerts.Remove("m-"+member);
        }
        catch(Exception){ /* 未确认不会删除或自动重发消息。 */ }
    }
    private bool InConversation(int thread)=>_book.Related(thread,_shown)&&_chatVisible&&IsVisible&&WindowState!=WindowState.Minimized;
    private void ReadOpenConversation(int thread)
    {
        // 手动标为未读的会话在下一次选中时由 Inbox.Select 解除标记。
        if(!InConversation(thread)||_book.ActiveId!=_shown||_book.Members(thread).Any(i=>_book.Get(i)?.ManualUnread!=false))return;
        _=Acknowledge(thread,null,_connection.Epoch);
    }
}
