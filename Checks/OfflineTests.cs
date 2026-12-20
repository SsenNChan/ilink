using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PokeDesk.Bluetooth;
using PokeDesk.Core;


namespace PokeDesk.Checks;
internal static partial class Program
{
    private static async Task<int> OfflineTests()
    {
        int count=0;
        void Verify(bool condition,string why)
        {
            if (!condition) throw new InvalidOperationException(why);
            count++;
        }
        Verify(Target.IsMatch(Target.Display),"格式化号码匹配失败");
        Verify(Target.IsMatch("tel:"+Target.Number),"号码格式错误");
        Verify(!Target.IsMatch(Target.Number+"0"),"未拒绝相似号码");
        Verify(!Target.IsMatch(Target.Number+";TEL:10000"),"未拒绝多收件人");
        string original="你好，Poke\nEND:MSG\n/END:MSG\n第二段";
        var notices=MessageAlert.From([
            new Entry(7,204,false,"第二行\n在这里","received","bt"),
            new Entry(6,202,true,"我的草稿","submitted","bt"),
            new Entry(5,200,false,"第一条","received","bt"),
            new Entry(4,198,false,"之前已同步的来信","received","bt")
        ],200);
        Verify(notices.Count==2&&notices.Preview=="第一条\n第二行 在这里","通知预览必须来自本次新到的来信");
        Verify(MessageAlert.Line("ABC\U00020000D",5)=="ABC…","通知截断了扩展汉字");
        Verify(MessageAlert.Line("abc\u0301de",4)=="ab…","通知截断了组合字符");
        var structured=MessageAlert.From([new Entry(9,210,false,new string('例',250)+"\n@login.example.org #X8kP20","received","bt")],200);
        Verify(AlertAction.ForMessage(new Dialog(4,"sim","12345"),structured,false)?.Code=="X8kP20"&&
            !structured.Preview.Contains("X8kP20"),"单条来信在解析标准末行前被截断");
        Verify(VerificationCode.Find("验证码 \ud800 982130")==null,"破损的 UTF-16 消息不应给出候选");
        Verify(VerificationCode.Find(new string('0',4096)+" OTP 012345")==null,"过长文本不从截断位置猜测验证码");
        Verify(MessageAlert.From([],0).Count==0,"没有来信时不应通知");
        var msg=MapText.Compose(original,Target.Number);
        Verify(MapText.Extract(msg)==original,"中文或结构转义失败");
        var envelope=Encoding.UTF8.GetString(msg);
        int start=envelope.IndexOf("BEGIN:MSG\r\n",StringComparison.Ordinal),end=envelope.IndexOf("\r\nEND:BBODY",StringComparison.Ordinal);
        int bytes=Encoding.UTF8.GetByteCount(envelope[start..(end+2)]);
        Verify(envelope.Contains("LENGTH:"+bytes+"\r\n"),"长度未按字节计算");
        Verify(envelope.Split("TEL:").Length==2 && envelope.Contains("TEL:"+Target.Number+"\r\n"),"收件人约束失效");
        foreach (var bad in new[]{"","\n\t","ab\0c",new string('好',6001)})
        {
            try {MapText.Compose(bad,Target.Number);throw new Exception("错误消息未被拒绝");}
            catch(ArgumentException){count++;}
        }
        var xml=$"<MAP-msg-listing><msg handle=\"a1\" datetime=\"20261217T101112+0800\" sender_addressing=\"{Target.Number}\"/>"+
            $"<msg handle=\"a2\" datetime=\"20261217T101112\" sender_addressing=\"{Target.Number}9\"/>"+
            $"<msg handle=\"ZZ\" datetime=\"20261217T101112\" sender_addressing=\"{Target.Number}\"/></MAP-msg-listing>";
        var filtered=MapText.Filter(Encoding.UTF8.GetBytes(xml));
        Verify(filtered.Count==2 && filtered[0].Handle=="a1" && filtered[0].Peer!=filtered[1].Peer,"不同联系人的条目缺失");
        Verify(filtered[0].At==MapText.Time("20261217T021112Z"),"时区换算错误");
        Verify(MapText.Time("not-a-date")==null,"接收了非法日期");
        foreach(string bad in new[]{"123;456","123,456","123\\nTEL:456","1","abc","+","+"+Target.Number,"123#123","123\\r456"})
            Verify(Address.Phone(bad)==null,"收件人输入验证错误");
        Verify(Address.Phone("tel:+86 138-0000-0000")=="+8613800000000","号码格式化错误");
        Verify(Address.Incoming("abc@example.org")!=null&&Address.Phone("abc@example.org")==null,"不应把邮箱转换成手机号码");
        Verify(Address.Phone("10086")=="10086","服务短号未通过验证");
        var listing=Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><vCard-listing><card handle=\"0.vcf\"/><card handle=\"12.vcf\"/><card handle=\"../7.vcf\"/></vCard-listing>");
        Verify(PhoneBook.Handles(listing).SequenceEqual(new[]{"12.vcf"}),"名片句柄未正确过滤");
        byte[] Card(string fields,string tel=Target.Number)=>Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\n"+fields+"\r\nTEL;TYPE=CELL:"+tel+"\r\nEND:VCARD\r\n");
        Verify(PhoneBook.Parse(Card("FN:同名",Target.Display+"1"))==null,"号码不一致时使用了错误名片");
        Verify(PhoneBook.Parse(Card("N:林;晓风;;;\nFN:风\\,小风"))?.Name=="风,小风","名片格式化名称优先级错误");
        Verify(PhoneBook.Parse(Card("N:林;晓风;;;"))?.Name=="林晓风","中文姓名顺序错误");
        Verify(PhoneBook.Parse(Card("FN;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:=E5=B0=8F=\r\n=E5=B2=9B"))?.Name=="小岛","中文编码错误");
        var testCard=PhoneBook.Parse(Card("FN:小岛\r\nPHOTO;ENCODING=b;TYPE=PNG:iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4\r\n 2mNk+M/wHwAF/gL+XwPqGQAAAABJRU5ErkJggg=="));
        Verify(testCard?.Photo.StartsWith("data:image/png;base64,")==true,"折行照片处理失败");
        Verify(PhoneBook.Parse(Card("FN:同名\r\nPHOTO;VALUE=URI:https://example.org/a.png"))?.Photo=="","不应请求远程照片");
        Verify(PhoneBook.Parse([..Card("FN:一"),..Card("FN:二")])==null,"多张名片不应拼接");
        Verify(Encoding.UTF8.GetString(PhoneBook.NumberFilter(Target.Number)).Contains(Target.Number+"\0"),"未限定查询号码");

        using var input=new MemoryStream();
        using var output=new MemoryStream();
        await Bytes.Write(input,0xa0,[0x10,0,1,0,0xcb,0,0,0,3],default);
        for(int i=0;i<3;i++)await Bytes.Write(input,0xa0,[],default);
        await Bytes.Write(input,0x90,Bytes.H(0x48,[1,2]),default);
        await Bytes.Write(input,0xa0,Bytes.H(0x49,[3]),default);
        for(int i=0;i<5;i++)await Bytes.Write(input,i==4?(byte)0xa0:(byte)0x90,[],default);
        input.Position=0;
        var map=new Obex(input,output);
        await map.Connect(default);
        Verify((await map.List(default)).SequenceEqual(new byte[]{1,2,3}),"OBEX 分包拼接错误");
        await map.Put([],new byte[1000],default);
        output.Position=0;int parts=0,final=0;
        while(output.Position<output.Length)
        {
            var packet=await Bytes.Receive(output,default);
            Verify(packet.Data.Length+3<=256,"超出协商包长");
            if(packet.Code is 0x02 or 0x82)parts++;
            if(packet.Code==0x82)final++;
        }
        Verify(parts==5 && final==1,"分包数量错误");
        bool rejected=false;
        try{_ = new Packet(0xa0,[0x48,0,11,3]).Headers().ToArray();}catch(InvalidDataException){rejected=true;}
        Verify(rejected,"异常标头未被拒绝");

        string directory=Path.Combine(Path.GetTempPath(),"PokeDeskChecks",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        CheckTapbackHistory(directory,Verify);
        CheckStorage(directory,Verify);
        CheckImages(directory,Verify);
        await CheckInbox(directory,Verify);
        string path=Path.Combine(directory,"check.db");
        string secret="draft-"+Guid.NewGuid().ToString("N");
        long now=DateTimeOffset.Now.ToUnixTimeMilliseconds()/60000*60000;
        Entry Arrived(long id,long second,string text)=>new(id,now+second*1000,false,text,"received","bt");
        var oldList=new[]{
            Arrived(1,17,"第一段"),Arrived(2,35,"第二段"),Arrived(3,41,"第三段"),
            Arrived(4,50,"其他来信"),Arrived(5,16,"第一段"),Arrived(6,33,"第二段"),Arrived(7,37,"第三段")
        };
        var recovered=History.LegacyCorrections(oldList.OrderBy(x=>x.At).ToList());
        Verify(recovered.Count==3 && recovered[5]==1 && recovered[7]==3,"旧版重连校时批次未识别");
        Verify(History.LegacyCorrections(oldList.Take(6).OrderBy(x=>x.At).ToList()).Count==0,"零散的同文被误合并");
        Verify(History.LegacyCorrections(oldList.Select(x=>x with {Body="好的"}).OrderBy(x=>x.At).ToList()).Count==0,"旧版连续同文被误判");
        Verify(History.LegacyCorrections(oldList.Select(x=>x.Id==7?x with {Id=9}:x).OrderBy(x=>x.At).ToList()).Count==0,"不连续的记录被误判");
        var firstCopy=new Observed("bt","arrival",now+16000,false,"同一条来自 iPhone 的消息");
        var corrected=firstCopy with {Identity="restored",At=now+12000};
        using(var db=new History(path))
        {
            Verify(db.Import([firstCopy]).Count==1,"蓝牙首次接收失败");
            Verify(db.Import([corrected],out var changed).Count==0 && changed && db.Count==1,"重连校时产生了重复通知");
            Verify(db.Import([corrected],out changed).Count==0 && !changed,"重复读取改变了可见记录");
            Verify(db.Get("来自 iPhone",10,out var hits).Count==1 && hits==1,"搜索结果包含重连副本");
        }
        using(var db=new History(path))
        {
            Verify(db.Count==1,"重连折叠状态没有保留");
            Verify(db.Import([firstCopy,corrected],out var changed).Count==0 && changed && db.Count==2,"手机清单中的真实重复未恢复");
            var sameMoment=firstCopy with {Identity="second"};
            Verify(db.Import([firstCopy,corrected,sameMoment]).Count==1 && db.Count==3,"同一秒重复到达被误合并");
            var later=firstCopy with {Identity="later",At=now+18000};
            Verify(db.Import([later]).Count==1 && db.Count==4,"后发的同文消息被误合并");
            var distant=firstCopy with {Identity="distant",At=now};
            Verify(db.Import([distant]).Count==1 && db.Count==5,"时间窗口过大");
            var diff=firstCopy with {Identity="different",At=now+15000,Body="不一样的内容"};
            Verify(db.Import([diff]).Count==1 && db.Count==6,"不同文字被误合并");
        }
        using(var db=new History(path))
        {
            var a=new Observed("link","1",now,false,"重复文本");
            Verify(db.Import([a,a]).Count==1,"同一消息重复落库");
            Verify(db.Import([a with {Identity="2"}]).Count==1,"真实重复消息被吞掉");
            Verify(db.Import([new Observed("bt","a",now+23000,false,a.Body),new Observed("bt","b",now+37000,false,a.Body)]).Count==0,"双通道去重失败");
            db.Draft="待处理";
            db.BeginSend("测试意外退出","bt");
            Verify(db.Draft=="","草稿未随提交原子清空");
            db.Draft=secret;
            db.SavePreferences(new Preferences{BoundDevice="phone-a",Theme="dark",CtrlSend=true,ReduceGlass=true,ReduceMotion=true});
            db.SaveContact("phone-a",testCard!);
        }
        Verify(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(secret),"发现明文草稿");
        Verify(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("iVBORw0KGgoA"),"发现明文头像");
        using(var db=new History(path))
        {
            Verify(db.Draft==secret&&db.ReadPreferences() is {CtrlSend:true,Theme:"dark",ReduceGlass:true,ReduceMotion:true},"重启恢复失败");
            Verify(db.Contact("phone-a")==testCard && db.Contact("phone-b")==null,"联系人缓存未按设备隔离");
            Verify(db.Get("重复",10,out _).Count==2,"搜索失败");
            Verify(db.Get("意外",1,out _).Single().State=="unknown","未安全处理不确定发送状态");
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var mock=new Sandbox{Delay=90,Started=()=>started.TrySetResult()};
            long receivedAt=DateTimeOffset.Now.ToUnixTimeMilliseconds();
            mock.Inbox=[new Observed("bt","preview",receivedAt,false,"一条新消息\n第二行"),
                new Observed("bt","sent-copy",receivedAt-300,true,"自己发送的消息")];
            await using var hub=new Conversation(db,new Settings(db),()=>mock);
            var preview=new TaskCompletionSource<MessageAlert>(TaskCreationOptions.RunContinuationsAsynchronously);
            int alerted=0;
            hub.Changed+=a=>{if(a.Count>0){System.Threading.Interlocked.Increment(ref alerted);preview.TrySetResult(a);}};
            hub.Start();
            async Task WaitReady()
            {
                for(int n=0;n<150&&!hub.State.Ready;++n)await Task.Delay(15);
                Verify(hub.State.Ready,"连接超时");
            }
            await WaitReady();
            var delivered=await preview.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Verify(delivered is {Count:1, Preview:"一条新消息 第二行"},"新消息正文没有传递给通知");
            int old=hub.Epoch;
            hub.Reconnect();await WaitReady();
            Verify((await hub.Send("旧连接","bt",old,hub.Book.ActiveId)).State=="failed","旧通道请求未被拒绝");
            Verify((await hub.Send("错误通道","link",hub.Epoch,hub.Book.ActiveId)).State=="failed","通道错配未被拒绝");
            var first=hub.Send("模拟发送","bt",hub.Epoch,hub.Book.ActiveId);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var second=await hub.Send("模拟发送","bt",hub.Epoch,hub.Book.ActiveId);
            Verify((await first).State=="submitted"&&second.State=="failed"&&mock.Sent==1,"并发重复发送");
            mock.Outcome="unknown";
            Verify((await hub.Send("模拟失败","bt",hub.Epoch,hub.Book.ActiveId)).State=="unknown","状态不正确");
            hub.Reconnect();await WaitReady();await Task.Delay(150);
            Verify(mock.Sent==2,"自动重发了不确定的请求");
            Verify(alerted==1,"重连或自己发送消息时重复通知");
            var reading=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.DelayedRead=async ct=>{
                reading.TrySetResult();
                try{await Task.Delay(15000,ct);}
                catch(OperationCanceledException){cancelled.TrySetResult();throw;}
                throw new Exception("旧的读取未被取消");
            };
            hub.Signal();
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(3));
            mock.DelayedRead=null;
            hub.Reconnect();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await WaitReady();
            Verify(mock.Sent==2&&alerted==1,"取消旧连接后重复通知或重发");
        }
        string pages=Path.Combine(directory,"pages.db");
        var ordered=Enumerable.Range(1,1000).Select(i=>new Observed("demo","seq"+i,now-72000000+i/2*71000L,
            i%3==0,i%5==0?"测试 Apple "+i:"普通 "+i)).ToArray();
        using(var db=new History(pages))
        {
            Verify(db.Import(ordered).Count==1000,"批量导入丢失");
            Verify(db.Import(ordered.Reverse()).Count==0,"片段重放重复落库");
        }
        using(var db=new History(pages))
        {
            var latest=db.Get("",History.PageSize,out int total);
            Verify(total==1000 && latest.Count==120 && latest[0].Id==881 && latest[^1].Id==1000,"启动时间线边界不正确");
            Verify(db.RecentMatches("Apple",120,default).Select(x=>x.Id)
                .SequenceEqual(Enumerable.Range(881,120).Where(x=>x%5==0).Select(x=>(long)x)),"近期匹配未以已解密记录为限");
            using(var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                try{db.PrepareSearch(cancel.Token);throw new Exception("取消后仍在读取早期会话");}
                catch(OperationCanceledException){count++;}
            }
            Verify(db.RecentMatches("普通 42",120,default).Count==0,"取消后查询继续解密了较早的信息");
            db.PrepareSearch(default);
            Verify(db.RecentMatches("普通 42",120,default).First().Id==42,"重新预读后遗漏旧记录");
            var through=db.Advance(200,60,out int n);
            var near=db.GetPage("",120,through,out total,out int newer);
            Verify(n==60&&through==260&&newer==740&&near[0].Id==141&&near[^1].Id==260,"旧消息定位错误");
            Verify(db.GetPage("",270,through,out _,out _).First().Id==1,"历史起点处理错误");
            through=db.Advance(through,150,out n);
            var next=db.GetPage("",120+n,through,out _,out newer);
            Verify(n==150&&newer==590&&next.Take(120).SequenceEqual(near)&&next.Last().Id==410,"新旧页不连续");
            Verify(db.Advance(999,60,out n)==0&&n==1,"不能回到最近的记录");
            Verify(db.Advance(1001,60,out n)==0&&n==0,"不存在的定位目标应显示最近记录");
            using var stop=new CancellationTokenSource();
            stop.Cancel();
            try{db.Get("Apple",100,out _,stop.Token);throw new Exception("忽略了搜索取消");}
            catch(OperationCanceledException){count++;}
            var hit=db.GetPage("apple",120,through,out total,out newer);
            Verify(total==200&&newer==0&&hit[0].Id==405&&hit.Last().Id==1000,"历史搜索没有覆盖整段会话");
            var before=ordered[215];
            var late=before with {Source="link",Identity="late-copy"};
            Verify(db.Import([late]).Count==0 && db.Import([late]).Count==0,"跨来源同时间关联错误");
            var earlier=db.Import([before with {Identity="new-older",Body="延后同步的消息",At=before.At+1}]).Single();
            next=db.GetPage("",270,through,out _,out newer);
            Verify(next[^1].Id==410&&newer==590&&next.Any(m=>m.Id==earlier.Id),"乱序来信移动了历史页末尾");
            var pending=db.BeginSend("检查状态更新","bt");
            db.FinishSend(pending.Id,"submitted");
            Verify(db.Get("",1,out _).Single().State=="submitted","最新消息状态更新失败");
            Verify(db.GetPage("",270,through,out _,out newer)[^1].Id==410&&newer==591,"新消息让历史页跳到底部");
        }
        using(var db=new History(pages))
        {
            Verify(db.Import(ordered).Count==0 && db.Count==1002,"重开后来源索引失效");
            var anonymous=db.BeginSend("验证发件镜像","bt");
            db.FinishSend(anonymous.Id,"submitted");
            var copy=new Observed("link","outgoing",anonymous.At,true,anonymous.Body);
            Verify(db.Import([copy]).Count==0&&db.Import([copy with {Identity="outgoing2"}]).Count==1,"真实重复发送和镜像混淆");
        }
        // 稳定 ID 与时间有不同顺序，模拟重开后在一个事务里补入分属数页的旧消息。
        using(var db=new History(pages))
        {
            var point=ordered[551] with {Source="link",Identity="window-copy"};
            var missed=ordered[751] with {Identity="late-old-A",Body="补收 A"};
            var other=ordered[98] with {Identity="late-old-B",Body="补收 B"};
            Verify(db.Import([missed,point,other]).Count==2,"补收早期消息时来源匹配超出窗口");
            var local=db.Get("",int.MaxValue,out int all);
            Verify(local.Count==1006 && all==1006 && local.Select(x=>x.Id).Distinct().Count()==all,"跨多页的事务重复载入了插入项");
            Verify(local.SequenceEqual(local.OrderBy(x=>x.At).ThenBy(x=>x.Id)),"同一时刻的补收顺序发生变化");
        }
        using(var db=new History(pages))
        {
            var edge=db.Advance(201,20,out int added);
            var part=db.GetPage("",40,edge,out int total,out int newer);
            Verify(added==20 && part.Count==40 && part[19].Id==201 && total==1006 && newer==total-222,"仅按 ID 打开旧消息时前后分页有误");
        }
        string folds=Path.Combine(directory,"fold.db");
        var oldFirst=firstCopy with { At=now-100000000,Body="首批校时来信" };
        var oldRepeat=oldFirst with { Identity="old-repeat",At=oldFirst.At-4000 };
        var latestFirst=firstCopy with { Identity="end",Body="最近校时来信" };
        var latestRepeat=latestFirst with { Identity="end-repeat",At=latestFirst.At-4000 };
        using(var db=new History(folds))
        {
            db.Import([oldFirst]);
            db.Import([oldRepeat]);
            db.Import(ordered.Take(600));
            db.Import([latestFirst]);
            db.Import([latestRepeat]);
            Verify(db.Count==602,"首尾两次校时折叠错误");
        }
        using(var db=new History(folds))
        {
            var tail=db.Get("",120,out var total);
            Verify(total==602&&tail.Count==120&&tail[0].Id==484&&tail[^1].Id==603,"跨页折叠后最近一页数量不正确");
            Verify(db.RecentMatches("校时来信",120,default).Single().Id==603,"近期结果包含已折叠的副本");
            var head=db.GetPage("",120,121,out total,out var newer);
            Verify(head.Count==120 && head[0].Id==1 && head[^1].Id==121 && newer==482,"折叠后向前翻页计数错误");
            Verify(db.Get("校时来信",120,out total).Select(x=>x.Id).SequenceEqual(new long[]{1,603})&&total==2,"完整搜索重复显示校时来信");
            Verify(db.Advance(602,1,out int added)==0&&added==1,"向后翻页把折叠的记录算成了新消息");
        }
        using(var db=new History(folds))
        {
            db.Import([oldFirst,oldRepeat,latestFirst,latestRepeat],out bool unfolded);
            Verify(unfolded&&db.Count==604&&db.Get("校时来信",120,out var total).Count==4&&total==4,"跨页校时折叠不可还原");
        }
        Verify(DesktopFonts.Open("../Han1-core.ttf",true)==null&&DesktopFonts.Open("Han1-unknown.ttf",true)==null,"允许清单外的字体名");
        foreach(string dbFile in new[]{path,pages,folds})
            foreach (string suffix in new[]{"","-wal","-shm"}) File.Delete(dbFile+suffix);
        Directory.Delete(directory,false);
        Console.WriteLine($"PASS {count} checks. No live sends.");
        return 0;
    }
}
