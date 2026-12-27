using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using PokeDesk.Bluetooth;
using PokeDesk.Core;

namespace PokeDesk.Checks;
internal static partial class Program
{
    private static async Task CheckInbox(string directory,Action<bool,string> verify)
    {
        var file=Path.Combine(directory,"inbox.db");
        const string a="+8613800000001",b="10086";
        const string body="隔离测试：相同正文";
        var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Observed Row(string peer,string id,string text,int dt=0,bool read=false)=>new("bt",id,now+dt*1000,false,text,peer,"","001"+id,read);
        var left=Row(a,"a1",body);
        var right=Row(b,"a1",body);
        var later=Row(a,"a2","最新",1);
        verify(Address.Same(a,"138 0000 0001")&&!Address.Same(a,"+1 3800000001")&&!Address.Same("1234","01234"),"号码匹配错误");
        verify(Address.Incoming("notice@example.com")!=null&&Address.Phone("notice@example.com")==null,"邮件地址可误发");
        verify(Address.Incoming("Store-123")=="Store-123"&&Address.Phone("Store-123")==null,"字母发件人可误发");
        foreach(var bad in new[]{"123\nTEL:456","100;234","100,200","+0","++8613900001234","1.2","1234;ext=1","中文","a@b,c@d","1\t23"})
        {
            verify(Address.Phone(bad)==null,"电话号码检查失败");
            try{MapText.Compose(body,bad);throw new Exception("信封接受了错误号码");}catch(ArgumentException){}
        }
        verify(Encoding.UTF8.GetString(MapText.Compose("你好",b)).Contains("TEL:"+b+"\r\n"),"短号收件人没有进入信封");
        string xml="<MAP-msg-listing><msg handle='1' datetime='20261217T101112' sender_addressing='10086' read='no'/>"+
            "<msg handle='2' datetime='20261217T101113' sender_addressing='10000' read='yes'/>"+
            "<msg handle='3' datetime='20261217T101114' recipient_addressing='13800000001' read='yes'/></MAP-msg-listing>";
        var listing=MapText.Filter(Encoding.UTF8.GetBytes(xml));
        verify(listing.Count==2&&listing[0].Read==false&&listing[1].Read==true&&listing[0].Peer==b,"MAP 收件箱已读标记");
        verify(MapText.Filter(Encoding.UTF8.GetBytes(xml),true).Single().Mine,"MAP 发件箱路由");
        try{MapText.Extract(MapText.Compose("你好",a),b,true);throw new Exception("收件人校验失效");}catch(InvalidDataException){}
        await CheckBodyQueue(verify);
        await CheckAddresses(directory,verify);
        var directoryRows=PhoneBook.ParseDirectory(Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:林夏\r\nTEL;CELL:13800000001\r\nTEL;WORK:10086\r\nEND:VCARD\r\nBEGIN:VCARD\r\nFN:云\r\nTEL:00112233\r\nEND:VCARD\r\n"));
        verify(directoryRows.Count==3&&directoryRows[1].Number==b&&directoryRows[2].Name=="云","通讯录多号码解析");
        using(var old=new History(Path.Combine(directory,"legacy-contact.db")))
        {
            old.SaveContact("first",new ContactCard("林夏"),a);
            var migrated=new Inbox(old,"first");
            verify(migrated.Active?.Number==a,"迁移未沿用原会话号码");
            migrated.SetName(0,"first","小林");
            verify(old.LegacyContact("first")?.Number==a,"名片更新覆盖了原号码");
        }
        using(var old=new History(Path.Combine(directory,"legacy-no-contact.db")))
        {
            old.Draft="旧版草稿";
            var migrated=new Inbox(old,"first");
            verify(migrated.Active is { } row&&Address.Phone(row.Number)==null&&migrated.Current.Draft==old.Draft,"无号码的旧会话应保留草稿且不可发送");
        }
        File.Delete(Path.Combine(directory,"legacy-contact.db"));
        File.Delete(Path.Combine(directory,"legacy-no-contact.db"));
        int n1,n2;
        using(var db=new History(file))
        {
            var book=new Inbox(db,"first");
            verify(book.Active==null&&book.Rows().Length==0,"新安装不应自动创建旧版会话");
            var groups=book.Import([left,right,later]).ToArray();
            n1=book.Ensure(a).Id;n2=book.Ensure(b).Id;
            verify(n1!=n2&&book.Ensure("13800000001").Id==n1,"同一号码未能合并");
            verify(groups.Length==2&&groups.Sum(x=>x.Added.Count)==3&&book.Rows().Length==2,"来自不同号码的同文消息被合并");
            var ordered=book.Rows();
            verify(ReferenceEquals(ordered,book.Rows())&&book.Import([left],"different").Count==0,"会话缓存或设备隔离失效");
            verify(book.Import([left],current:()=>false).Count==0,"取消同步后仍有导入");
            var both=book.Import([left,later with{Peer="13800000001"}]);
            verify(both.Count==1&&both[0].Handles.Count==2&&!both[0].ContentChanged,"同一号码的两种格式丢掉已读句柄");
            verify(book.Get(n1)!.Unread==2&&book.Get(n2)!.Unread==1&&book.Get(n1)!.Preview=="最新","预览和未读未隔离");
            verify(book.Import([left,right,later]).All(g=>!g.Changed&&g.Added.Count==0),"重新拉取时重复通知");
            verify(book.Seen(n1,new System.Collections.Generic.HashSet<long>{book.Store(n1).LocalId(left)})&&book.Get(n1)!.Unread==1&&book.Get(n2)!.Unread==1,"已读跨到另一条消息");
            var receipt=book.Import([later with{Read=true}]).Single();
            verify(receipt.Changed&&!receipt.ContentChanged&&!ReferenceEquals(book.Rows(),ordered),"已读变化重复提交整页或摘要没有更新");
            verify(book.Get(n1)!.Unread==0,"手机已读未同步至电脑");
            book.Modify(n1,"unread");book.Seen(n1,new System.Collections.Generic.HashSet<long>{book.Store(n1).LocalId(left)});
            verify(book.Get(n1)!.Unread==1,"手动未读被自动回执抹去");
            verify(book.Select(n1)&&book.Active!.Unread==0&&!book.Select(90001),"会话切换异常");
            book.Select(n2,deferSelection:true);
            verify(book.ActiveId==n2&&db.ReadConfig<CurrentDialog>("current-dialog")?.Id==n1,"切换会话不应阻塞等待写入");
            book.Select(n1,deferSelection:true);book.Select(n2,deferSelection:true);
            book.PersistSelection();
            verify(new Inbox(db,"first").ActiveId==n2,"重启未恢复最后选中的会话");
            book.Select(n1);
            book.Draft(n1,"草稿一");book.Draft(n2,"草稿二");
            var originalRows=book.Rows();
            book.Draft(n1,"第一行\r\n第二行");
            verify(!ReferenceEquals(originalRows,book.Rows())&&book.DraftLine(book.Get(n1)!)=="第一行 第二行","草稿摘要过期或换行处理错误");
            book.Draft(n1,"草稿一");
            book.Modify(n1,"pin");book.Modify(n2,"pin");book.Modify(n2,"move",n1);
            book.Modify(n1,"mute");
            verify(book.Rows()[0].Id==n2&&book.Get(n1)!.Pinned==2&&book.Get(n1)!.Muted,"置顶排序或静音失败");
            verify(book.Search("相同正文",default).Select(x=>x.Thread).Distinct().Count()==2,"全局搜索缺失");
            verify(book.Search("相同正文",default,"unread").Single().Thread==n2,"未读搜索跨分组");
            _=book.Import([Row(a,"a3","新来信",4)]);
            verify(book.Get(n1)!.Preview=="新来信","来信未更新列表");
            book.SetContact(n2,"first",new("移动服务"));
            verify(!book.SetContact(n1,"other",new("不属于这部手机")),"错误设备名片写入");
            _=book.Import([new Observed("bt","out",now+6000,true,"原文",a),new Observed("bt","out",now+6000,true,"原文",b),
                Row(a,"rx","Loved “原文”",8)]).ToArray();
            verify(book.Store(n1).Get("原文",8,out _).Single().Tapback?.Kind=="heart"&&book.Store(n2).Get("原文",8,out _).Single().Tapback==null,"点回跨会话附着");
            book.Bind("other");
            verify(book.Get(n1)==null&&!book.Select(n2)&&book.Rows().Length==0&&book.Active==null,"换手机后暴露旧记录");
            var foreign=book.Ensure(a);
            verify(foreign.Id!=n1&&book.Store(foreign.Id).Count==0,"另一部手机同号会话误合并");
            book.Bind("first");book.Select(n1);
            var feed=new PhoneFeed(db);
            var prefs=new Preferences();
            feed.Bind("first");
            var notice=new MobileNotice(1,"com.example.reader","阅读","书签","第二章","这是一段手机通知正文",now+1000,4,false);
            verify(feed.Accept(notice,prefs,true)&&feed.Rules().Single().Enabled,"首次通知缺少应用开关");
            var apps=feed.Rules();
            verify(ReferenceEquals(apps,feed.Rules())&&!feed.Accept(notice with{Body="其他"},prefs,true),"更新重复弹出");
            verify(!feed.Accept(notice with{Uid=3,Silent=true},prefs,true),"预存通知重复弹出");
            var contact=new Dialog(7,"first",a,"测试联系人",now+500,"短信正文",HasPhoto:true,LastId:8);
            var timeline=new[]{contact,contact with{Id=9,At=now+100},contact with{Id=5,At=now},contact with{Id=11,Muted=true,At=now+2000}};
            int reads=0;
            var mixed=RecentItem.Merge(timeline,feed,prefs,d=>{reads++;return "/avatar/"+d.Id;});
            verify(mixed is [{App:"com.example.reader",Label:"阅读"},{Thread:7,Photo:"/avatar/7"},{Thread:9}]&&reads==2,"没有按时间混排、合并同应用通知或按需读取头像");
            var hidden=RecentItem.Merge(timeline,feed,prefs with{Preview="hidden"},_=>throw new Exception("隐藏时读取头像"));
            verify(hidden.All(x=>x.Photo==null&&x.App==""&&x.Label is "短信" or "通知"),"隐藏时泄露最近联系人或应用");
            verify(RecentItem.Merge(timeline,feed,prefs with{Notify=false,Forward=false},_=>"").Count==0,"仍显示已禁用的最近项目");
            feed.Remove(3);
            verify(feed.VisibleApps().Single().At==notice.At,"同时移除了同一应用的其他通知");
            feed.Remove(1);
            verify(!feed.VisibleApps().Any(),"撤销后仍出现在最近");
            verify(feed.Toggle(notice.App,false)&&!feed.Accept(notice with{Uid=4},prefs,true),"禁用应用仍提示");
            verify(!feed.Toggle("unknown",false)&&!feed.Toggle("com.apple.MobileSMS",false),"任意客户端伪造应用开关");
            var sms=notice with{App="com.apple.MobileSMS",Name="信息",Uid=5};
            verify(!feed.Accept(sms,prefs,true)&&feed.Rules().Length==1,"信息双重通知");
            verify(feed.Accept(sms with{Uid=10},prefs,false)&&!feed.Accept(sms with{Uid=10},prefs,false),"信息通知后备或去重失败");
            verify(!feed.Accept(notice with{Uid=6,App="com.other.app"},prefs with{Forward=false},false)&&feed.Rules().Length==2,"全局关闭仍应发现应用");
            verify(!feed.Accept(notice with{Uid=7,App="com.other.app",At=now-60000},prefs,true),"重连弹出了陈旧通知");
            verify(feed.VisibleApps().Single().Rule.App=="com.other.app","禁用的应用或系统信息重复出现在最近");
            feed.Reset();verify(!feed.VisibleApps().Any(),"断线后仍有历史通知");
            feed.Bind("other");verify(feed.Rules().Length==0,"手机之间串用通知规则");
        }
        using(var db=new History(file))
        {
            var book=new Inbox(db,"first");
            verify(book.DraftLine(book.Get(n2)!)=="草稿二","冷启动时未打开的会话缺少草稿摘要");
            verify(book.ActiveId==n1&&book.Current.Draft=="草稿一"&&book.Store(n2).Draft=="草稿二","重新启动后草稿丢失");
            verify(book.Get(n1)!.Muted&&book.Get(n2)!.Name=="移动服务"&&book.Get(n2)!.Pinned>0,"持久化丢失");
            verify(book.Import([left,right,later with{Read=true}]).All(g=>g.Added.Count==0),"重启后重复导入");
            var feed=new PhoneFeed(db);feed.Bind("first");
            verify(feed.Rules().Length==2&&!feed.Rules().Single(x=>x.App=="com.example.reader").Enabled,"应用开关没有持久化");
            var p=new Settings(db);p.Update(x=>x with{BoundDevice="first"});
            var sim=new Sandbox{Inbox=[left,right,later]};
            await using var con=new Conversation(db,p,()=>sim,book);
            var arrived=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            con.Readable+=thread=>{if(thread==n1)arrived.TrySetResult();};
            con.Start();
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await con.Seen(n1,new System.Collections.Generic.HashSet<long>{book.Current.LocalId(left)},con.Epoch);
            verify(sim.Seen.Count==1&&sim.Seen[0].Peer==a&&sim.Seen[0].Identity==left.Identity,"回写了未显示的消息");
            await con.Seen(n1,null,con.Epoch+1);
            verify(sim.Seen.Count==1,"过期已读请求仍然生效");
            p.Update(x=>x with{SyncRead=false});await con.Seen(n1,null,con.Epoch);
            verify(sim.Seen.Count==1,"关闭同步后仍在修改手机");
            p.Update(x=>x with{SyncRead=true});await con.Seen(n2,null,con.Epoch);
            verify(sim.Seen.Count==2&&sim.Seen[^1].Peer==b,"手动标为已读未定位到指定会话");
            verify((await con.Send(body,"bt",con.Epoch,n2)).State=="failed"&&sim.Sent==0,"错误会话仍能发出");
            verify((await con.Send(body,"bt",con.Epoch,n1)).State=="submitted"&&sim.Recipient==a&&sim.Sent==1,"模拟多号码发送失败");
            verify((await con.Send("错号","bt",con.Epoch,n2,a)).State=="failed"&&sim.Sent==1,"通知未核验号码");
            verify((await con.Send("测试回复","bt",con.Epoch,n2,b)).State=="submitted"&&sim.Sent==2&&sim.Recipient==b&&book.ActiveId==n1,"独立快速回复失败");
            verify(book.Store(n1).Draft==""&&book.Store(n2).Draft=="草稿二","发送清掉另一会话草稿");
        }
        var raw=File.ReadAllBytes(file);
        foreach(var secret in new[]{a,"草稿一","草稿二",body,"com.example.reader","移动服务"})
            verify(raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret))<0,"数据库中出现未加密的私人字段");
        foreach(string suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);
        using(var db=new History(Path.Combine(directory,"expire.db")))
        {
            var book=new Inbox(db,"first");
            var old=Row(a,"old","过期信息",-604801);
            var keep=Row(a,"keep","边界消息",-604800);
            _=book.Import([old,keep,Row(b,"other","过期信息",-604802)]);
            var id=book.Ensure(a).Id;
            book.Draft(id,"保留");book.Modify(id,"pin");
            book.Bind("second");_=book.Import([old]);
            var cutoff=DateTimeOffset.FromUnixTimeMilliseconds(now);
            verify(book.Expire(cutoff).Length==3&&book.Search("过期",default).Length==0,"跨设备清除失败");
            book.Bind("first");
            verify(book.Store(id).Get("",20,out _).Single().Body=="边界消息"&&book.Get(id)!.Pinned>0&&book.Get(id)!.Unread==1&&
                book.Store(id).Draft=="保留"&&book.Search("过期",default).Length==0,"保留期边界、未读数、置顶或草稿异常");
            verify(book.Import([old]).Count==0&&book.Expire(cutoff).Length==0,"过期消息重新导入");
        }
        File.Delete(Path.Combine(directory,"expire.db"));
        CheckLongInbox(directory,verify);
        CheckFeedParser(verify);
        TestActivation(verify);
        await CheckMapStatus(verify);
        CheckPanelCard(directory,verify);
    }

    private static async Task CheckBodyQueue(Action<bool,string> verify)
    {
        var batch=new MessageBatch();
        var rows=Enumerable.Range(0,66).Select(i=>new MapItem(i.ToString(),10000-i,"",100,Peer:"13800000001",Mine:i==65)).ToArray();
        int attempts=0;
        Task<byte[]> Read(string handle,CancellationToken ct)
        {
            attempts++;
            int i=int.Parse(handle);
            if(i<63)return Task.FromResult<byte[]>(i%2==0?[]:[0xff,0xff]);
            return Task.FromResult(MapText.Compose("完整消息","13800000001"));
        }
        var first=await batch.Read(rows,true,Read,default);
        verify(first.More&&first.MoreSent&&attempts==32&&first.Items.Count==0,"空消息读取未按批让出发送通道");
        var second=await batch.Read(rows,true,Read,default);
        verify(second.More&&second.Items.Count==1&&attempts==64,"连续空消息阻塞后续文字");
        var last=await batch.Read(rows,true,Read,default);
        verify(!last.More&&last.Items.Count==3&&attempts==66&&batch.Current.Count==2,"连续空消息造成空转或发件箱遗漏");
        var repeated=await batch.Read(rows,true,Read,default);
        verify(attempts==66&&!repeated.More&&repeated.Items.SequenceEqual(last.Items),"缓存命中仍请求正文或改变顺序");
        var one=rows[63];
        var pair=await batch.Read([one,one,one with{Handle="64",Peer="+8613800000001"}],false,Read,default);
        verify(pair.Items.Count==2&&pair.Items[0].Identity!=pair.Items[1].Identity,"重复清单或号码格式导致同秒消息误合并");
        batch.Clear();
        await batch.Read([one],false,Read,default);
        verify(attempts==68&&batch.Current.Count==1,"重连后沿用了原始句柄缓存");
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        try{await batch.Read(rows,true,Read,stop.Token);throw new Exception("取消后仍继续查询");}
        catch(OperationCanceledException){verify(attempts==68,"取消后仍读取了手机");}
        byte[] Xml(string read)=>Encoding.UTF8.GetBytes($"<MAP-msg-listing><msg handle='63' datetime='20261217T101112' sender_addressing='13800000001' read='{read}'/></MAP-msg-listing>");
        var unread=await batch.ReadListing(Xml("no"),null,Read,default);
        var cached=await batch.ReadListing(Xml("no"),null,Read,default);
        verify(ReferenceEquals(cached.Items,unread.Items)&&batch.Current["63"].Read==false,"相同清单未复用读状态");
        var read=await batch.ReadListing(Xml("yes"),null,Read,default);
        verify(read.Items.Single().Read==true&&batch.Current["63"].Read==true&&attempts==69,"手机已读变化未更新或重复读取正文");
        batch.Clear();
        await batch.ReadListing(Xml("yes"),null,Read,default);
        verify(attempts==70,"重连后复用了上一会话清单");
        var series=Encoding.UTF8.GetBytes("<MAP-msg-listing>"+string.Concat(Enumerable.Range(100,33).Select(i=>
            $"<msg handle='{i}' datetime='20261217T101112' sender_addressing='13800000001'/>"))+"</MAP-msg-listing>");
        var partial=await batch.ReadListing(series,null,Read,default);
        var complete=await batch.ReadListing(series,null,Read,default);
        verify(partial.More&&partial.Items.Count==32&&!complete.More&&complete.Items.Count==33&&attempts==103,
            "未完成的清单错误命中缓存");
        var sent=Encoding.UTF8.GetBytes("<MAP-msg-listing><msg handle='205' datetime='20261217T101119' recipient_addressing='13800000001'/></MAP-msg-listing>");
        var combined=await batch.ReadListing(series,sent,Read,default);
        var incomingOnly=await batch.ReadListing(series,null,Read,default);
        verify(combined.Items.Count==34&&combined.Items[^1].Mine&&incomingOnly.Items.Count==33&&attempts==104,
            "切换收发件扫描范围后清单缓存失效");
    }

    private static void CheckLongInbox(string directory,Action<bool,string> verify)
    {
        string file=Path.Combine(directory,"extended-search.db");
        var now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
        using(var db=new History(file))
        {
            var inbox=new Inbox(db,"demo");
            var data=Enumerable.Range(0,384).Select(i=>new Observed("demo",i.ToString(),now+i*1000,false,
                i==0?"最早的记录":$"搜索用例 {i}","12306","",Read:true));
            _=inbox.Import(data.Append(new Observed("demo","x",now+300500,false,"搜索用例 插入","10086","",Read:true)));
            int id=inbox.Ensure("12306").Id;
            inbox.Select(id);
            inbox.SetContact(id,"demo",new("测试","data:image/png;base64,iVBORw0KGgo="));
            var path=inbox.PhotoSource(inbox.Get(id));
            verify(inbox.SetName(id,"demo","新名称")&&path==inbox.PhotoSource(inbox.Get(id))&&inbox.PhotoFile(path)!=null,"先行更新姓名导致原头像丢失或重复请求");
            verify(!inbox.SetName(id,"other","错误名片")&&!inbox.SetName(id,"demo","12306"),"未核验姓名覆盖名片");
            verify(path.StartsWith("/avatar/")&&inbox.PhotoFile(path)?.Mime=="image/png"&&inbox.PhotoFile(path+"/extra")==null,"本机照片路径校验失败");
            inbox.SetContact(id,"demo",new("测试"));
            verify(inbox.PhotoFile(path)==null&&inbox.PhotoSource(inbox.Get(id))=="","旧的照片路径仍然可读");
            inbox.SetContact(id,"demo",new("测试","data:image/jpeg;base64,/9j/"));
            var next=inbox.PhotoSource(inbox.Get(id));
            verify(next!=path&&inbox.PhotoFile(next)?.Mime=="image/jpeg","照片更新未更换版本");
            inbox.Bind("other");verify(inbox.PhotoFile(next)==null,"切换手机后仍可读取旧头像");
            inbox.Bind("demo");inbox.Select(id);
        }
        using(var db=new History(file))
        {
            var inbox=new Inbox(db,"demo");
            var matches=inbox.Search("搜索用例",default);
            verify(matches.Length==120&&matches[0].Body.EndsWith("383")&&matches[^1].Body.EndsWith("265")&&
                matches[83].Body.EndsWith("插入"),"全局搜索没有按时间合并多个会话");
            verify(inbox.Search("最早的记录",default).Length==1&&inbox.Search("搜索用例",default,limit:500).Length==384,"翻页漏掉较早的命中");
            var dialog=inbox.Ensure("12306");
            var before=inbox.Current.Get("",History.PageSize,out int total);
            verify(inbox.ReleaseIdlePages()==384-History.PageSize&&inbox.Current.Count==total,"托盘未释放旧页或误删了历史");
            verify(inbox.Current.Get("",History.PageSize,out _).SequenceEqual(before)&&inbox.PhotoFile(inbox.PhotoSource(dialog))!=null,
                "托盘恢复后最新一页或头像有误");
            verify(inbox.Search("最早的记录",default).Length==1&&inbox.Search("搜索用例",default,limit:500).Length==384,"托盘释放后无法复查旧消息");
            using var canceled=new CancellationTokenSource();canceled.Cancel();
            try{inbox.Search("记录",canceled.Token);throw new Exception("没有取消搜索");}
            catch(OperationCanceledException){verify(true,"搜索已取消");}
        }
        foreach(string suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);
    }

    private static void CheckFeedParser(Action<bool,string> verify)
    {
        const uint id=0xf362ba90;
        var header=AncsResponse.Header(id);
        byte[] Field(byte k,string v)
        {
            var bytes=Encoding.UTF8.GetBytes(v);return [k,(byte)bytes.Length,(byte)(bytes.Length>>8),..bytes];
        }
        string text=string.Concat(Enumerable.Repeat("混合文本𠀀ABC",40));
        byte[] bytes=[..header,..Field(0,"com.example.abc"),..Field(1,"标题"),..Field(2,""),..Field(3,text),..Field(5,"20261217T101113")];
        var response=new AncsResponse(header,[0,1,2,3,5]);
        string[]? result=null;
        foreach(byte b in bytes)result=response.Push([b]);
        verify(result is ["com.example.abc","标题","",_,_]&&result[3]==text,"UTF-8 跨蓝牙分片破损");
        verify(NoticeEvent.Parse([0,4,4,1,..header[1..]]) is {Silent:true,Uid:id},"初次连接旧通知不应重复提醒");
        verify(NoticeEvent.Parse([1,1,2,3,4,5,6,7]) is {Silent:true}&&NoticeEvent.Parse([2,0,4,1,0,0,0,0]) is {Kind:2},"静音与移除标志错误");
        verify(NoticeEvent.Parse([3,0,4,1,0,0,0,0])==null&&NoticeEvent.Parse([1])==null,"越界事件");
        foreach(byte[] bad in new byte[][]{[1],[..header,1,0,0],[..header,0,255,255],[..header,0,0,0,72]})
        {
            try{new AncsResponse(header,[0]).Push(bad);throw new Exception("异常属性组没有被拒绝");}catch(InvalidDataException){verify(true,"属性校验");}
        }
        verify(!AncsResponse.ValidApp("x\0y")&&!AncsResponse.ValidApp("foo/bar")&&AncsResponse.ValidApp("ABC.123-a_b"),"应用标识范围");
        verify(LoginStart.Command(@"C:\Program Files\iLink.exe")=="\"C:\\Program Files\\iLink.exe\" --tray","自启参数");
        var samples=VerificationSamples();
        foreach(var (textSample,expected) in samples)
            verify(VerificationCode.Find(textSample)==expected,"验证码样本不符 "+textSample);
        verify(AlertAction.ForMessage(new Dialog(3,"test","12345"),new MessageAlert(2,"验证码 123456"),false)==null,"合并提醒误提供复制");
        verify(AlertAction.ForApp("com.test.app","Your security code is AX97JY") is {Reply:false,Code:"AX97JY"},"应用通知复制操作错误");
        var gmail=Previews.Show("full","Gmail","Example","Your verification code\nAX97JY is valid for 10 minutes.");
        verify(AlertAction.ForApp("com.google.Gmail",gmail.Body) is {Reply:false,Code:"AX97JY"},"邮件通知的主题和正文应一起识别验证码");
        foreach(var (textSample,expected) in samples.Take(3))
        {
            var action=AlertAction.ForMessage(new Dialog(3,"test","12345"),new MessageAlert(1,textSample),true);
            var toastXml=XElement.Parse(DesktopAlerts.Xml("模拟",textSample,"conversation/3",@"C:\Temp\avatar.png",action,"token"));
            var texts=toastXml.Descendants("text").ToArray();
            verify(texts[1].Value==textSample&&action?.Code==expected,"通知预览或匹配错误");
            verify(textSample.Contains("Microsoft")?texts.Length==3&&texts[2].Attribute("placement")?.Value=="attribution"&&
                texts[2].Value=="Verification code: "+expected:texts.Length==2,"仅在需要时添加系统提示");
            verify(toastXml.Descendants("action").Where(e=>e.Attribute("placement")==null).Single().Attribute("hint-inputId")?.Value=="reply"&&
                toastXml.Descendants("input").Single().Attribute("id")?.Value=="reply"&&
                toastXml.Descendants("image").Single().Attribute("hint-crop")?.Value=="circle","重复显示复制操作或丢失快回");
            verify(!toastXml.DescendantsAndSelf().Attributes().Any(a=>a.Value.Contains(expected!)),"验证码写入通知操作参数");
        }
        var single=XElement.Parse(DesktopAlerts.Xml("模拟","验证码 Ab98M7","notifications",null,AlertAction.ForApp("app","验证码 Ab98M7"),"key"));
        var copy=single.Descendants("action").Single();
        verify(copy.Attribute("placement")?.Value=="contextMenu"&&copy.Attribute("arguments")?.Value=="copy:key"&&
            single.Descendants("text").Last().Value=="Verification code: Ab98M7","混合码应保留更多菜单中的手动复制");
        var privateToast=XElement.Parse(DesktopAlerts.Xml("iLink","收到一条新信息","conversation/3"));
        verify(!privateToast.Descendants("actions").Any()&&privateToast.Descendants("text").Count()==2,"隐藏预览附带复制或验证码提示");
        var toast=XElement.Parse(DesktopAlerts.Xml("iLink <&>","正文 <img> &\0","notifications"));
        verify(toast.Descendants("text").Last().Value=="正文 <img> &"&&toast.Descendants("img").Count()==0,"通知 XML 转义");
        verify(PokeDesk.Program.Destination("ilink-desktop://conversation/123")==123&&
            PokeDesk.Program.Destination("ilink-desktop://conversation/2?body=abc")==-1&&
            PokeDesk.Program.Destination("ilink-desktop://send/123")==-1&&PokeDesk.Program.Destination("ilink-desktop://activity")==-1,"激活协议约束");
        verify(Previews.Show("hidden","app","title","message")==("iLink","收到一条新通知")&&
            Previews.Message("sender","联系人","正文")==("联系人","收到一条新信息"),"桌面预览级别");
    }
    private static async Task CheckMapStatus(Action<bool,string> verify)
    {
        using var input=new MemoryStream();using var output=new MemoryStream();
        await Bytes.Write(input,0xa0,[0x10,0,1,0,0xcb,0,0,0,3],default);
        for(int n=0;n<4;n++)await Bytes.Write(input,0xa0,[],default);
        input.Position=0;
        var map=new Obex(input,output);
        await map.Connect(default);
        output.SetLength(0);output.Position=0;
        await map.MarkRead("A92C",default);
        var command=output.ToArray();
        verify(command[0]==0x82&&Encoding.ASCII.GetString(command).Contains("x-bt/messageStatus")&&command[^1]==0x30&&
            command.AsSpan().IndexOf(new byte[]{0x17,1,0,0x18,1,1})>0&&command.AsSpan().IndexOf(Encoding.BigEndianUnicode.GetBytes("A92C"))>0,"MAP 已读请求头错误");
        try{await map.MarkRead("A\nB",default);throw new Exception("非法句柄");}catch(ArgumentException){verify(true,"拒绝非法句柄");}
    }

    private static void CheckPanelCard(string dir,Action<bool,string> verify)
    {
        string path=Path.Combine(dir,"companion.json"),backup=Path.Combine(dir,"backup.bin");
        var data=Encoding.UTF8.GetBytes("""
        {"type":"AdaptiveCard","companionProperties":{"tag":"phone"},"body":[
        {"columns":[{},{}]},{"type":"TextBlock","text":"phone"},
        {"columns":[{},{"items":[{"items":[{"columns":[{"items":[{}]}]}]}]},
        {"items":[{"items":[{"columns":[{"items":[{}]}]}]}]},
        {"items":[{"items":[{"columns":[{"items":[{}]}]}]}]},{}]},
        {"customStyle":"scroll","items":[{"columns":[{},{"items":[{"customStyle":"list","items":[
        {"columns":[{},{"items":[{}]},{},{"items":[{}]}],"selectAction":{"url":"ms-phone:compose"}}
        ]}]}]},{"height":"stretch"},{"items":[{"minHeight":"203px","items":[{},{"columns":[{},{"items":[{"type":"TextBlock"}]}]}]}]}]}],"companionActions":[{"url":"ms-phone:startup"},{"url":"ms-settings:personalization-start"}]}
        """);
        const string host="PhoneExperienceHost",family=PhoneLink.Family;
        verify(PhoneLink.Matches(host,family,1,1,"A","A")&&PhoneLink.Matches("YourPhoneAppProxyHost",family,2,2,"A","A"),"未识别手机连接的进程");
        verify(!PhoneLink.Matches(host,"example",1,1,"A","A")&&!PhoneLink.Matches("CrossDeviceService",family,1,1,"A","A"),
            "误识别其他应用或同名进程");
        verify(!PhoneLink.Matches(host,family,1,2,"A","A")&&!PhoneLink.Matches(host,family,1,1,"A","B")&&
            !PhoneLink.Matches(host,family,1,1,null,null),"影响了其他用户或会话");
        static byte[] Sample(System.Drawing.Color color)
        {
            using var img=new System.Drawing.Bitmap(40,40);
            using(var g=System.Drawing.Graphics.FromImage(img))g.Clear(color);
            using var stream=new MemoryStream();img.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
            return stream.ToArray();
        }
        var face=Sample(System.Drawing.Color.Red);
        var app=Sample(System.Drawing.Color.Blue);
        var file=Path.Combine(dir,"sample.png");File.WriteAllBytes(file,app);
        using var changed=new ManualResetEventSlim();
        using var panel=new StartPanel(path,backup,key=>key=="/avatar/7"?(face,"image/png"):null,
            key=>key=="com.example.reader"?file:null,changed.Set);
        var test=new PanelModel("本地 iPhone",true,66,2,[new("测试联系人",1000,1,1,Photo:"")]);
        var model=test with{Recent=[new("测试联系人",1000,7,Photo:"/avatar/7"),new("阅读",900,App:"com.example.reader"),new("无头像",800,8,Photo:"")]};
        var template=JsonNode.Parse(data)!.AsObject();
        var blank=panel.Build(test with{Recent=[]},template,false);
        verify(blank["body"]![3]!["items"]![2]!["items"]![0]!["items"]!.AsArray().Count==0,"空列表沿用了原卡片的最近记录");
        var light=panel.Build(model,template,false);
        var dark=panel.Build(model,template,true);
        static JsonArray Rows(JsonNode card,bool recent)=> (recent?
            card["body"]![3]!["items"]![2]!["items"]![0]!["items"]![1]:
            card["body"]![3]!["items"]![0])!["columns"]![1]!["items"]![0]!["items"]!.AsArray();
        static string Icon(JsonNode? row)=>row!["columns"]![1]!["items"]![0]!["url"]!.ToString();
        var recent=Rows(light,true);
        verify(recent.Count==3&&Icon(recent[0])==AlertImages.Thumbnail(face,"测试联系人",96)&&
            Icon(recent[1])==AlertImages.Thumbnail(app,null,96)&&Icon(recent[2])==AlertImages.Thumbnail(null,"无头像",96),
            "最近未展示联系人照片、应用图标或默认头像");
        verify(recent.All(x=>x!["columns"]![1]!["items"]![0]!["width"]!.ToString()=="30px"),"最近图标尺寸错误");
        foreach(var label in new[]{"10010","李","Andrew"})
        {
            var uri=AlertImages.Thumbnail(null,label,96);
            using var bytes=new MemoryStream(Convert.FromBase64String(uri.Split(',')[1]));
            using var avatar=new System.Drawing.Bitmap(bytes);
            int left=96,right=-1,top=96,bottom=-1;
            for(int y=0;y<96;y++)for(int x=0;x<96;x++)
            {
                if(avatar.GetPixel(x,y).R<195)continue;
                left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
            }
            verify(right-left>18&&bottom-top>18&&Math.Abs(left+right-95)<=2&&Math.Abs(top+bottom-95)<=2,"默认头像轮廓没有居中 "+label);
        }
        verify(Rows(dark,true).Select(Icon).SequenceEqual(recent.Select(Icon))&&
            Rows(light,false).Zip(Rows(dark,false)).All(pair=>Icon(pair.First)!=Icon(pair.Second)),"深浅色图标没有随主题切换或对头像染色");
        verify(recent.All(x=>x!["columns"]![3]!["items"]!.AsArray().Count==2)&&
            recent[1]!["selectAction"]!["url"]!.ToString()=="ilink-desktop://notifications","最近仅允许名称、时间或未读数与本地跳转");
        File.Delete(file);
        verify(panel.Update(test)=="unavailable"&&!File.Exists(path),"不存在微软面板时创建了假卡片");
        File.WriteAllBytes(path,[0xef,0xbb,0xbf,..data]);
        var original=File.ReadAllBytes(path);
        verify(panel.Update(test)=="ready"&&File.Exists(backup)&&!File.ReadAllBytes(backup).SequenceEqual(data),"备份失败");
        verify(changed.Wait(2000),"没有收到面板文件变更");
        var live=JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        verify(live["speak"]!.ToString()=="iLink"&&live.ToJsonString().Contains("ms-settings:personalization-start")&&!live.ToJsonString().Contains("ms-phone:"),"系统自带操作未能保留");
        bool Locked()
        {
            try{using var fs=File.OpenHandle(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);return false;}
            catch(IOException e) when((e.HResult&0xffff)==32){return true;}
        }
        verify(Locked(),"接管后仍允许外部写入");
        string other=path+".replacement";
        File.WriteAllBytes(other,data);
        try{File.Move(other,path,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        verify(File.Exists(other)&&Locked(),"外部替换绕过了面板保护");
        File.Delete(other);
        var first=File.ReadAllBytes(path);
        verify(panel.Update(test)=="ready"&&File.ReadAllBytes(path).SequenceEqual(first),"数据没有变化却反复写入卡片");
        var next=test with{Unread=12,Battery=51};
        verify(panel.Update(next)=="ready"&&Locked()&&!File.ReadAllBytes(path).SequenceEqual(first),"保护期间未能刷新卡片");
        var updated=JsonNode.Parse(File.ReadAllBytes(path))!;
        verify(updated["body"]![2]!["columns"]![3]!["items"]![0]!["items"]![0]!["selectAction"]!["title"]!.ToString()=="电量 51%"&&
            Rows(updated,false)[0]!["selectAction"]!["title"]!.ToString()=="短信（12）","面板中的电量或未读数错误");
        using(var reader=File.OpenRead(path))verify(panel.Update(test)=="retry","外部短暂占用时没有重试");
        verify(panel.Update(test)=="ready"&&Locked(),"占用结束后没有重新保护卡片");
        verify(panel.Update(null)=="off"&&File.ReadAllBytes(path).SequenceEqual(original),"退出未按原始字节还原 Windows 卡片");
        verify(!Locked(),"关闭后没有释放面板");
        panel.Update(test);
        using(var reader=File.OpenRead(path))verify(panel.Update(next)=="retry","更新争用未重试");
        File.WriteAllBytes(path,data);
        verify(panel.Update(test)=="ready"&&Locked()&&File.ReadAllText(path).Contains("iLink.local.v1"),"没有重新接管微软刷新的卡片");
        verify(panel.Update(null)=="off"&&File.ReadAllBytes(path).SequenceEqual(data),"未还原最新的微软模板");
        panel.Update(test);
        using(var reader=File.OpenRead(path))verify(panel.Update(next)=="retry","标识更新前争用未重试");
        var external=JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        external["speak"]="系统修改";
        File.WriteAllBytes(path,Encoding.UTF8.GetBytes(external.ToJsonString()));
        verify(panel.Update(test)=="ready"&&JsonNode.Parse(File.ReadAllBytes(path))!["speak"]!.ToString()=="iLink"&&Locked(),
            "保留标识的外部修改未被纠正");
        using(var reader=File.OpenRead(path))verify(panel.Update(null)=="retry","还原冲突没有重试");
        verify(panel.Update(null)=="off"&&File.ReadAllBytes(path).SequenceEqual(data),"还原重试丢失最新模板");
        panel.Update(test);
        using(var reader=File.OpenRead(path))verify(panel.Update(next)=="retry","退出保护前争用未重试");
        File.WriteAllText(path,"{\"type\":\"unknown\"}");
        verify(panel.Update(null)=="off"&&File.ReadAllText(path).Contains("unknown"),"退出覆盖了未识别的第三方内容");
        File.WriteAllText(path,"{}");
        verify(panel.Update(test)=="unavailable"&&File.ReadAllText(path)=="{}","覆盖了不认识的卡片");
        File.Delete(path);File.Delete(backup);
    }
}
