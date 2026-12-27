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
    private ContactIndex? _addressBook;
    private long _directoryAt,_nextAddressSync;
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
            _contactDevice=key;_directory=null;_addressBook=null;_nextAddressSync=0;_directoryGeneration++;_checkedContacts.Clear();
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
    private void ApplyIndex(string device,ContactIndex index)
    {
        _addressBook=index;
        _nextAddressSync=Environment.TickCount64+540000;
        var previous=_book.Members(_shown);
        if(!_book.ApplyContacts(device,index))return;
        PublishInbox();
        PublishContact();
        if(!previous.AsSpan().SequenceEqual(_book.Members(_shown)))
        {
            PublishMessages();
            ReadOpenConversation(_shown);
        }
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
            if(Environment.TickCount64>=_nextAddressSync&&_directoryRequest==null&&
                _book.Rows().Any(d=>d.Number.Contains('@')))
            {
                // 邮箱不支持 PBAP 号码搜索。只取不含照片的地址簿，成功取完后一次性更新关联。
                _nextAddressSync=Environment.TickCount64+60000;
                await _pbap.WaitAsync(request.Token);
                try
                {
                    if(!Current())return;
                    var index=await Task.Run(async ()=>{
                        var rows=await PhoneBook.Directory(key,request.Token,includePhotos:false);
                        return rows.Length>0?new ContactIndex(rows):null;
                    },request.Token);
                    if(!Current())return;
                    if(index!=null)ApplyIndex(key,index);
                }
                finally{_pbap.Release();}
            }
            for(int pass=0;pass<6&&Current();pass++)
            {
                long now=Environment.TickCount64;
                int active=_book.ActiveId;
                var batch=_book.Rows().Where(d=>!_checkedContacts.TryGetValue(d.Id,out long at)||now-at>=540000)
                    .Select(d=>(Row:d,Phone:_addressBook==null?Address.Phone(d.Number):_addressBook.PhotoLookup(d.Number)))
                    .Where(x=>x.Phone!=null)
                    .OrderByDescending(x=>x.Row.Id==active)
                    .ThenBy(x=>_checkedContacts.GetValueOrDefault(x.Row.Id,long.MinValue))
                    .GroupBy(x=>x.Phone!).Take(6).ToArray();
                if(batch.Length==0)return;
                // 首次先交付当前名片。每批释放连接，让新建信息里的通讯录查询可以优先执行。
                if(batch[0].First().Row.Id==active&&batch.Length>1)batch=[batch[0]];
                await _pbap.WaitAsync(request.Token);
                try
                {
                    using var budget=CancellationTokenSource.CreateLinkedTokenSource(request.Token);
                    budget.CancelAfter(batch.Length==1?22000:15000);
                    void NameReady(string number,string name)
                    {
                        var row=batch.FirstOrDefault(x=>x.Key==number)?.First().Row;
                        if(row==null||row.Name==name)return;
                        Ui(()=>{
                            if(!Current()||!_book.SetName(row.Id,key,name))return;
                            if(_book.ActiveId==row.Id)PublishContact();
                            PublishInbox();
                        });
                    }
                    var cards=await Task.Run(()=>PhoneBook.LookupBatch(key,batch.Select(d=>d.Key),budget.Token,
                        nameReady:_addressBook==null&&batch.Any(d=>d.First().Row.Name.Length==0||d.First().Row.Id==active)?NameReady:null),budget.Token);
                    if(!Current()||cards.Count==0)return;
                    var updates=new List<(int Id,ContactCard Card)>();
                    foreach(var group in batch)
                    {
                        if(!cards.TryGetValue(group.Key,out var card))continue;
                        foreach(var (row,_) in group)
                        {
                            _checkedContacts[row.Id]=Environment.TickCount64;
                            if(card!=null&&(_addressBook==null||_addressBook.PhotoLookup(row.Number)==group.Key&&
                                _addressBook.Find(row.Number).Name==card.Name))updates.Add((row.Id,card));
                        }
                    }
                    if(_book.SetContacts(key,updates)){PublishContact();PublishInbox();}
                }
                finally{_pbap.Release();}
            }
        }
        catch(Exception){ /* 保留同一设备的上次名片，等待下一次自动刷新。 */ }
        finally
        {
            if(_contactRequest==request)
            {
                _contactRequest=null;
                // 连接后头像和首批消息并行到达。首次邮箱来信不能等到下一轮定时刷新。
                if(_nextAddressSync==0&&_directoryRequest==null&&_book.Rows().Any(d=>d.Number.Contains('@')))
                    RefreshContactIfDue();
            }
        }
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
            if(first)
            {
                _directoryGeneration++;first=false;
                if(rows.Length>0)ApplyIndex(key,new ContactIndex(rows));
            }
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
                var contacts=rows.Where(r=>r.Photo.Length>0&&r.Name.Length>0&&_addressBook?.Find(r.Number).Card==r.Card).ToLookup(r=>Address.Key(r.Number));
                var updates=from d in _book.Rows() from card in contacts[Address.Key(d.Number)]
                    select (d.Id,new ContactCard(card.Name,card.Photo));
                if(_book.SetContacts(key,updates)){PublishInbox();PublishContact();}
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
