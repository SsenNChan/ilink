using PokeDesk.Bluetooth;
using System.Windows.Threading;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    private string _contactDevice="";
    private readonly Dictionary<int,long> _checkedContacts=[];
    private readonly DispatcherTimer _contactTimer=new(){Interval=TimeSpan.FromMinutes(10)};
    private CancellationTokenSource? _contactRequest,_directoryRequest;
    private DirectoryEntry[]? _directory;
    private long _directoryAt;
    private int _directoryGeneration;
    private void PublishDirectory(bool loading)
    {
        var rows=(_directory??[]).Select((d,i)=>new{d.Name,d.Number,photo=d.Photo.Length>0?$"/contact/{_directoryGeneration}/{i}":""}).ToArray();
        Tell("directory",new{rows,loading});
    }
    private readonly SemaphoreSlim _pbap=new(1,1);
    private int _contactEpoch=-1;
    private void TrackContact()
    {
        string key=_settings.Value.BoundDevice;
        if(_contactDevice!=key||_connection.Epoch!=_contactEpoch)
        {
            _contactRequest?.Cancel();_directoryRequest?.Cancel();
            _contactRequest=_directoryRequest=null;
            _contactEpoch=_connection.Epoch;
            _contactDevice=key;_directory=null;_directoryGeneration++;_checkedContacts.Clear();
            Tell("directory",new{rows=Array.Empty<object>(),loading=false});
            TrackNotifications();
        }
        if(!_connection.State.Ready)
        {
            _contactTimer.Stop();return;
        }
        _contactTimer.Start();RefreshContactIfDue();
    }
    private void RefreshContactIfDue()
    {
        if(!_connection.State.Ready||_isolated||_contactRequest!=null||_exiting)return;
        _=RefreshContacts();
    }
    internal void DemoContact(ContactCard card)
    {
        if(!_isolated)throw new InvalidOperationException();
        var row=_book.Active??throw new InvalidOperationException();
        if(_book.SetContact(row.Id,row.Device,card)){PublishInbox();PublishContact();}
    }
    private void PublishContact()
    {
        var d=_book.Active;
        Tell("contact",new {name=d?.Name??"",photo=_book.PhotoSource(d)});
    }
    private async Task RefreshContacts()
    {
        string key=_contactDevice;
        if(key.Length==0)return;
        using var request=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _contactRequest=request;
        bool Current()=>!_exiting&&_contactRequest==request&&!request.IsCancellationRequested&&
            key==_settings.Value.BoundDevice&&_connection.State.Ready;
        try
        {
            for(int pass=0;pass<6&&Current();pass++)
            {
                long now=Environment.TickCount64;
                int active=_book.ActiveId;
                var batch=_book.Rows().Where(d=>
                        (!_checkedContacts.TryGetValue(d.Id,out long at)||now-at>=540000)&&Address.Phone(d.Number)!=null)
                    .OrderByDescending(d=>d.Id==active)
                    .ThenBy(d=>_checkedContacts.GetValueOrDefault(d.Id,long.MinValue))
                    .Take(6).ToArray();
                if(batch.Length==0)return;
                // 首次先交付当前名片。每批释放连接，让新建信息里的通讯录查询可以优先执行。
                if(batch[0].Id==active&&batch.Length>1)batch=[batch[0]];
                await _pbap.WaitAsync(request.Token);
                try
                {
                    using var budget=CancellationTokenSource.CreateLinkedTokenSource(request.Token);
                    budget.CancelAfter(batch.Length==1?22000:15000);
                    void NameReady(string number,string name)
                    {
                        var row=batch.FirstOrDefault(d=>d.Number==number);
                        if(row==null||row.Name==name)return;
                        Ui(()=>{
                            if(!Current()||!_book.SetName(row.Id,key,name))return;
                            if(_book.ActiveId==row.Id)PublishContact();
                            PublishInbox();
                        });
                    }
                    var cards=await Task.Run(()=>PhoneBook.LookupBatch(key,batch.Select(d=>d.Number),budget.Token,
                        nameReady:batch.Any(d=>d.Name.Length==0||d.Id==active)?NameReady:null),budget.Token);
                    if(!Current()||cards.Count==0)return;
                    bool changed=false;
                    foreach(var d in batch)
                    {
                        if(!cards.TryGetValue(d.Number,out var card))continue;
                        _checkedContacts[d.Id]=Environment.TickCount64;
                        if(card==null||!_book.SetContact(d.Id,key,card))continue;
                        if(_book.ActiveId==d.Id)PublishContact();
                        changed=true;
                    }
                    if(changed)PublishInbox();
                }
                finally{_pbap.Release();}
            }
        }
        catch(Exception){ /* 保留同一设备的上次名片，等待下一次自动刷新。 */ }
        finally{if(_contactRequest==request)_contactRequest=null;}
    }
    private async Task Contacts()
    {
        if(_directory!=null&&Environment.TickCount64-_directoryAt<600000){PublishDirectory(false);return;}
        if(_directoryRequest!=null)return;
        var key=_settings.Value.BoundDevice;
        if(_isolated)
        {
            _directoryGeneration++;
            _directory=[new("许宁","13800000001","data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="),new("林夏","13800000002")];
            _directoryAt=Environment.TickCount64;
            PublishDirectory(false);return;
        }
        if(key.Length==0){Tell("directory",new{rows=Array.Empty<object>(),loading=false});return;}
        using var request=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        _directoryRequest=request;
        PublishDirectory(_directory==null);
        bool Current()=>!_exiting&&_directoryRequest==request&&key==_settings.Value.BoundDevice;
        bool first=true;
        void Apply(DirectoryEntry[] rows)
        {
            if(!Current())return;
            if(first){_directoryGeneration++;first=false;}
            _directory=rows;
            PublishDirectory(false);
        }
        try
        {
            await _pbap.WaitAsync(request.Token);
            try
            {
                var rows=await Task.Run(()=>PhoneBook.Directory(key,request.Token,page=>Ui(()=>Apply(page))));
                if(!Current())return;
                Apply(rows);_directoryAt=Environment.TickCount64;
                var contacts=rows.Where(r=>r.Photo.Length>0).ToLookup(r=>Address.Key(r.Number));
                bool changed=false;
                foreach(var d in _book.Rows())
                    if(contacts[Address.Key(d.Number)].FirstOrDefault() is { } card)
                        changed|=_book.SetContact(d.Id,key,new(card.Name,card.Photo));
                if(changed){PublishInbox();PublishContact();}
            }finally{_pbap.Release();}
        }
        catch(Exception){ }
        finally
        {
            if(_directoryRequest==request)
            {
                _directoryRequest=null;
                if(first)PublishDirectory(false);
            }
        }
    }
}
