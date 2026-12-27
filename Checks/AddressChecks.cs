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
    private static async Task CheckAddresses(string directory,Action<bool,string> verify)
    {
        string instance=@"Local\iLink.Test."+Guid.NewGuid().ToString("N"),stop=instance+".Stop";
        verify(PokeDesk.Program.Quit(instance,stop,200)==0&&PokeDesk.Program.Destination("ilink-desktop://quit")==-1,"未运行时退出命令启动了界面或暴露协议退出");
        using(var ready=new ManualResetEventSlim())
        {
            var owner=Task.Run(()=>{
                using var mutex=new Mutex(true,instance);
                using var exit=new EventWaitHandle(false,EventResetMode.AutoReset,stop);
                ready.Set();
                bool signaled=exit.WaitOne(3000);
                mutex.ReleaseMutex();
                return signaled;
            });
            ready.Wait(3000);
            verify(PokeDesk.Program.Quit(instance,stop,3000)==0&&await owner,"后台退出未等到原实例释放数据库");
        }
        const string email="Test.User+tag@example.org",tel="+8613800000042",second="13800000043";
        const string bot="10600000000000000000@botplatform.rcs.wo.cn";
        foreach(string dest in new[]{email,bot,"team_a@sub.example.co.uk","a-b@icloud.com","o'neil@example.com"})
        {
            var bytes=MapText.Compose("你好\nEND:MSG",dest);
            string message=Encoding.UTF8.GetString(bytes);
            verify(message.Contains("TYPE:SMS_GSM\r\n")&&message.Split("EMAIL:").Length==2&&
                message.Contains("\r\nEMAIL:"+dest+"\r\n")&&!message.Contains("TEL:")&&
                MapText.Extract(bytes,dest.ToUpperInvariant(),true)=="你好\nEND:MSG","邮箱信封没有保留唯一的完整目的地址");
        }
        verify(Address.Same("mailto:"+email,email.ToLowerInvariant())&&Address.Same("sip:"+bot,bot)&&
            !Address.Same(bot,bot.Split('@')[0])&&!Address.Same(email,"test.user@example.org"),"地址规范化改变了身份");
        foreach(var invalid in new[]{"a@b","a@-sample.org",".test@example.org","test.@example.org","a..b@example.org",
            "a@ex..org","a@b.c","X <a@example.com>","a@b.co;TEL:123","a@b.com,b@c.com","a@b.com\r\nTEL:10086",
            "a@b.co\n","a\nb@example.com","a@b.co\0","a:b@example.org","a@b.co?subject=x","a@@b.co",
            "Store-123","test x@example.org",new string('a',65)+"@example.org","a@"+new string('b',64)+".com"})
            verify(Address.Recipient(invalid)==null,"非法收件人被放行");
        var xml=Encoding.UTF8.GetBytes($"<MAP-msg-listing><msg type='SMS_GSM' handle='1' datetime='20261217T101112' sender_addressing='{email}'/>"+
            $"<msg type='MMS' handle='2' datetime='20261217T101113' sender_addressing='{bot}'/>"+
            "<msg type='EMAIL' handle='3' datetime='20261217T101114' sender_addressing='other@example.org'/></MAP-msg-listing>");
        verify(MapText.Filter(xml).Select(x=>x.Peer).SequenceEqual(new[]{email,bot}),"信息地址和邮件服务混淆");
        var vcf=Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:张平\r\nTEL;TYPE=CELL:13800000042\r\n"+
            "item1.EMAIL;type=INTERNET;ENCODING=QUOTED-PRINTABLE:Test.User+tag=40exam=\r\nple.org\r\n"+
            "EMAIL:test.user+tag@example.org\r\nEND:VCARD\r\nBEGIN:VCARD\r\nFN:张平\r\nTEL:"+second+"\r\nEND:VCARD\r\n");
        var contacts=PhoneBook.ParseDirectory(vcf,256,out var count);
        verify(contacts.Count==3&&count==2&&contacts[1].Card==257&&contacts[1].Number==email&&contacts[2].Card==258,
            "折行、分组或跨页名片解析出错");
        var index=new ContactIndex(contacts);
        verify(index.PhotoLookup(email)==Address.Phone("13800000042")&&index.PhotoLookup(bot)==null,"头像查找没有复用同一名片或误匹配服务地址");
        var nameless=PhoneBook.ParseDirectory(Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nEMAIL:"+email+"\r\nEND:VCARD"));
        verify(new ContactIndex(contacts.Concat(nameless)).Find(email).Card==0,"匿名名片共用的邮箱被错误归并");
        try
        {
            PhoneBook.ParseDirectory(Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nEMAIL:"+email));
            throw new Exception("不完整通讯录被用于匹配");
        }
        catch(InvalidDataException){verify(true,"检测到不完整通讯录");}
        var cache=new MessageBatch();
        int fetches=0;
        Task<byte[]> NoText(string handle,CancellationToken ct){fetches++;return Task.FromResult(Array.Empty<byte>());}
        var missing=await cache.ReadListing(xml,null,NoText,default);
        var retry=await cache.ReadListing(xml,null,NoText,default);
        verify(fetches==2&&ReferenceEquals(missing.Items,retry.Items),"等待附件重试时仍反复解析未变化清单");
        string path=Path.Combine(directory,"aliases.db");
        var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Observed Item(string address,int i)=>new("bt","incoming-"+i,now+i/2*1000,false,"记录 "+i,address,Handle:i.ToString("X"),Read:false);
        int phoneId,emailId;
        using(var root=new History(path))
        {
            var book=new Inbox(root,"first");
            var items=Enumerable.Range(0,540).Select(i=>Item(i%2==0?tel:email,i)).ToArray();
            book.Import(items);
            phoneId=book.Ensure(tel).Id;emailId=book.Ensure(email.ToLowerInvariant()).Id;
            int other=book.Ensure(second).Id;
            book.Select(phoneId);book.Draft(phoneId,"号码草稿");book.Draft(emailId,"邮箱草稿");
            verify(!book.ApplyContacts("other",index)&&book.VisibleRows().Length==3,"使用了错误设备的联系人");
            verify(book.ApplyContacts("first",index)&&!book.ApplyContacts("first",index)&&book.VisibleRows().Length==2&&
                book.Related(phoneId,emailId)&&!book.Related(phoneId,other)&&book.Endpoints(emailId)?.Length==2,"按姓名误合并或遗漏同一名片的邮箱");
            var group=book.VisibleRows().Single(d=>d.Id==phoneId);
            verify(group.Unread==540&&group.Name=="张平"&&group.Preview=="记录 539"&&group.Number==tel,"会话摘要更改了发信地址或未合计未读");
            var mailRead=new System.Collections.Generic.HashSet<long>{book.Store(emailId).LocalId(items[1]),book.Store(phoneId).LocalId(items[0])};
            verify(book.Seen(emailId,mailRead)&&book.Get(emailId)!.Unread==269&&book.Get(phoneId)!.Unread==270,
                "回复单条通知时清除了其他地址的未读");
            book.Modify(emailId,"pin");book.Modify(phoneId,"mute");
            verify(book.VisibleRows().First() is {Pinned:1,Muted:true}&&book.Muted(emailId)&&!book.Muted(other),"置顶或静音跨联系人");
            book.Modify(emailId,"mute");
            verify(book.Select(emailId)&&book.Timeline.Draft=="邮箱草稿"&&book.Store(phoneId).Draft=="号码草稿","切换发信地址丢失草稿");
            verify(book.Import(items).All(g=>!g.Changed)&&book.Timeline.Count==540,"归并更改了地址去重索引");
            var expected=book.Rows().SelectMany(d=>book.Store(d.Id).Get("",999,out _)).OrderBy(e=>e.At).ThenBy(e=>e.Id).ToArray();
            book.ReleaseIdlePages();
            var timeline=book.Timeline;
            var recent=timeline.GetPage("",120,0,out int total,out int newer);
            verify(total==540&&newer==0&&recent.SequenceEqual(expected[^120..]),"跨地址最新一页排序错误");
            long end=timeline.Advance(expected[38].Id,60,out var added);
            var page=timeline.GetPage("",47,end,out total,out newer);
            verify(end==expected[98].Id&&added==60&&total==540&&newer==441&&page.SequenceEqual(expected[52..99]),"跨地址历史定位或翻页错位");
            verify(timeline.Advance(expected[^3].Id,4,out added)==0&&added==2,"翻至最新页计数错误");
            verify(timeline.Get("记录",37,out total).SequenceEqual(expected[^37..])&&total==540&&
                timeline.RecentMatches("记录",12,default).SequenceEqual(expected[^12..]),"跨地址搜索漏项");
            verify(book.Search("记录",default,limit:20).Select(r=>r.Thread).Distinct().Count()==2,"全局搜索丢失地址");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            try{timeline.Get("",1,out _,cancelled.Token);throw new Exception("搜索取消未生效");}catch(OperationCanceledException){}
            var action=AlertAction.ForMessage(book.Get(emailId)!,new(1,"测试",emailId),true);
            verify(action is {Reply:true,Number:email}&&AlertAction.ForMessage(new(90,"first","Store-123"),new(1,"通知"),true)==null,"快捷回复混用地址");
        }
        using(var root=new History(path))
        {
            var book=new Inbox(root,"first");
            verify(book.ActiveId==emailId&&book.Related(phoneId,emailId)&&book.Timeline.Count==540&&book.Timeline.Draft=="邮箱草稿","重启后关联或草稿丢失");
            var prefs=new Settings(root);prefs.Update(p=>p with{BoundDevice="first"});
            var sim=new Sandbox{Inbox=[Item(tel,540),Item(email,541)]};
            await using(var con=new Conversation(root,prefs,()=>sim,book))
            {
                var pulse=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                con.Readable+=id=>{if(id==phoneId)pulse.TrySetResult();};
                con.Start();await pulse.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var busy=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                sim.DelayedRead=async ct=>{
                    busy.TrySetResult();
                    await release.Task.WaitAsync(ct);
                    return new Snapshot(con.State,sim.Inbox);
                };
                con.Signal();await busy.Task.WaitAsync(TimeSpan.FromSeconds(5));
                int changes=0;
                con.Changed+=alert=>{if(!alert.ContentChanged)changes++;};
                var reading=con.Seen(emailId,null,con.Epoch);
                bool instant=book.VisibleRows().All(d=>d.Unread==0)&&changes==1&&!reading.IsCompleted&&sim.Seen.Count==0;
                release.SetResult();
                await reading.WaitAsync(TimeSpan.FromSeconds(5));
                verify(instant,"等待蓝牙时没有一次清除所有地址的本地未读");
                await con.Seen(phoneId,null,con.Epoch);
                verify(sim.Seen.Count==2&&sim.Seen.Select(r=>r.Peer).Distinct().Count()==2,"合并会话没有按各自地址准确回写一次已读");
                verify((await con.Send("回复","bt",con.Epoch,phoneId,email)).State=="failed"&&sim.Sent==0,"快捷回复跳到关联号码");
                verify((await con.Send("回复","bt",con.Epoch,emailId)).State=="submitted"&&sim.Recipient==email&&
                    book.Store(phoneId).Draft=="号码草稿","邮箱发送或独立草稿失败");
                verify((await con.Send("快捷回复","bt",con.Epoch,phoneId,tel)).State=="submitted"&&sim.Recipient==tel&&
                    book.ActiveId==emailId&&book.Store(phoneId).Draft=="号码草稿","通知未绑定实际来源");
                var botId=book.Ensure(bot).Id;book.Select(botId);sim.Outcome="failed";
                verify((await con.Send("测试","bt",con.Epoch,botId)).State=="failed"&&sim.Recipient==bot&&sim.Sent==3,
                    "RCS 失败后重发或改投了号码");
            }
            var conflict=new ContactIndex(contacts.Append(new DirectoryEntry("另一张名片",email.ToLowerInvariant(),Card:310)));
            verify(book.ApplyContacts("first",conflict)&&!book.Related(phoneId,emailId)&&book.VisibleRows().Length==4,"共享邮箱没有解除关联");
            verify(book.ApplyContacts("first",index)&&book.Related(phoneId,emailId),"有效关联没有恢复");
            book.Bind("second");verify(!book.Related(phoneId,emailId)&&book.VisibleRows().Length==0,"跨设备暴露地址关联");
            book.Bind("first");verify(book.Related(phoneId,emailId),"切回设备后关联丢失");
            verify(book.ApplyContacts("first",new ContactIndex([]))&&!book.Related(phoneId,emailId)&&
                book.Store(phoneId).Draft=="号码草稿","名片拆分后地址或草稿丢失");
        }
        using(var db=new History(Path.Combine(directory,"replay.db")))
        {
            var book=new Inbox(db,"one");
            var raw=new MapListing([Item(email,10)]);
            var original=book.Import(raw).Single();
            book.Seen(original.Thread,null);
            var repeated=book.Import(raw).Single();
            verify(!repeated.Changed&&repeated.Added.Count==0&&repeated.Handles.Count==1&&book.Get(original.Thread)?.Unread==0,
                "重用清单重复提示或丢失已读句柄");
            verify(book.Import(raw,current:()=>false).Count==0,"旧连接命中清单缓存");
            book.Expire(DateTimeOffset.UtcNow.AddDays(8));
            verify(book.Import(raw).Count==0,"已过期清单仍然回放");
            var mutable=Enumerable.Range(0,32).Select(i=>Item(tel,i)).ToArray();
            db.Import(mutable);mutable[2]=Item(tel,42);
            verify(db.Import(mutable).Count==1,"输入数组原地修改后仍然命中缓存");
        }
        string routes=Path.Combine(directory,"routes.db");
        using(var db=new History(routes))
        {
            var book=new Inbox(db,"first");
            int phone=book.Ensure(tel).Id,mail=book.Ensure(email).Id,other=book.Ensure(second).Id;
            book.Select(phone);
            book.ApplyContacts("first",index);
            verify(book.ReplyAddress(phone) is {FixedReply:false} start&&start.Id==phone,"无来信时应保留当前地址");
            verify(!book.SetReplyAddress(phone,other)&&!book.SetReplyAddress(other,phone),"设置发信地址跨越了联系人");
            book.Draft(phone,"编辑中的回复");book.Draft(mail,"邮箱里的旧草稿");
            book.Import([Item(tel,2),Item(email,8),Item(tel,12) with {Mine=true}]);
            verify(book.ReplyAddress(phone)?.Id==mail&&book.ActiveId==phone&&book.Current.Draft=="编辑中的回复",
                "自己发出的较新消息或旧草稿覆盖了最近的来信地址");
            book.Import([Item(tel,4)]);
            verify(book.ReplyAddress(phone)?.Id==mail,"迟到的旧来信覆盖了新地址");
            book.Import([Item(tel,14) with{Body="Liked “记录 12”"}]);
            verify(book.ReplyAddress(phone)?.Id==mail,"隐藏的点回改变了来信地址");
            book.Import([Item(tel,18),Item(email,19)]);
            verify(book.ReplyAddress(phone)?.Id==mail,"同一秒来信没有按消息时间线顺序选择地址");
            book.Import([Item(tel,20)]);
            verify(book.ReplyAddress(mail)?.Id==phone&&book.ReplyAddress(other)?.Id==other,"自动切回号码或单地址会话异常");
            verify(book.SetReplyAddress(phone,mail)&&book.ReplyAddress(phone) is {FixedReply:true} fixedMail&&fixedMail.Id==mail,
                "手动选择没有关闭跟随");
            book.Select(other);book.Select(phone);
            book.Import([Item(tel,22)]);
            verify(book.ReplyAddress(phone)?.Id==mail,"切换会话后新来信改写了手动选项");
        }
        using(var db=new History(routes))
        {
            var book=new Inbox(db,"first");
            int phone=book.Ensure(tel).Id,mail=book.Ensure(email).Id;
            verify(book.ReplyAddress(phone) is {FixedReply:true} pinned&&pinned.Id==mail,"重启丢失了固定的回复地址");
            verify(book.SetReplyAddress(phone,null)&&book.ReplyAddress(mail) is {FixedReply:false} followed&&followed.Id==phone,
                "开启自动跟随未立即采用最新来信");
            var prefs=new Settings(db);prefs.Update(p=>p with{BoundDevice="first"});
            var sim=new Sandbox();
            var polling=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sim.DelayedRead=async ct=>{
                polling.TrySetResult();
                await release.Task.WaitAsync(ct);
                return new Snapshot(new LinkState("ready","","",true,"bt"),[Item(email,24)]);
            };
            await using var con=new Conversation(db,prefs,()=>sim,book);
            con.Start();await polling.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var send=con.Send("编辑中的回复","bt",con.Epoch,phone);
            release.SetResult();
            verify((await send.WaitAsync(TimeSpan.FromSeconds(5))).State=="submitted"&&sim.Recipient==email&&sim.Sent==1&&
                book.Store(mail).Get("",50,out _).Any(x=>x.Mine&&x.Body=="编辑中的回复")&&
                !book.Store(phone).Get("",50,out _).Any(x=>x.Body=="编辑中的回复"),"排队发送未采用同步完成后的地址或记录到了错误会话");
            verify(book.ActiveId==phone&&book.Store(phone).Draft==""&&book.Store(mail).Draft=="邮箱里的旧草稿"&&
                !book.Get(phone)!.HasDraft&&book.Get(mail)!.HasDraft,"跟随发送清除了目标地址的另一份草稿");
            verify((await con.Send("通知回复","bt",con.Epoch,phone,tel)).State=="submitted"&&sim.Recipient==tel&&
                book.ReplyAddress(phone)?.Id==mail,"快捷回复跟随了其他地址或改变了自动跟随目标");
            book.Import(Enumerable.Range(100,300).Select(i=>Item(email,i) with{Mine=true}));
            book.ReleaseIdlePages();
        }
        using(var db=new History(routes))
        {
            var book=new Inbox(db,"first");
            int phone=book.Ensure(tel).Id,mail=book.Ensure(email).Id;
            verify(book.ReplyAddress(phone) is {FixedReply:false} reply&&reply.Id==mail&&book.Store(mail).Draft=="邮箱里的旧草稿",
                "重启后漏掉前一页的来信、错误覆盖了跟随或草稿丢失");
            book.SetReplyAddress(phone,mail);
            book.ApplyContacts("first",new ContactIndex([]));book.ApplyContacts("first",index);
            verify(book.ReplyAddress(phone)?.FixedReply==false,"名片拆分后仍然继承原有的固定地址");
            book.Expire(DateTimeOffset.UtcNow.AddDays(8));
            verify(book.ReplyAddress(phone)?.Id==phone,"已自动清除的来信仍影响回复地址");
        }
        foreach(var name in new[]{"aliases.db","replay.db","routes.db"})
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(Path.Combine(directory,name+suffix));
    }
}
