using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using PokeDesk.Core;

namespace PokeDesk.Checks;
internal static partial class Program
{
    private static void CheckTapbackHistory(string directory,Action<bool,string> check)
    {
        const long start=1740000000000;
        const string quote="这行有“引号”\n和  两个空格";
        string file=Path.Combine(directory,"tapbacks.db");
        string[] kinds=["heart","like","dislike","laugh","emphasis","question"];
        string[] actions=["Loved","Liked","Disliked","Laughed at","Emphasized","Questioned"];
        string[] undo=["a heart","a like","a dislike","a laugh","an exclamation","a question mark"];
        string Add(int i,string text="1")=>actions[i]+" “"+text+"”";
        string Remove(int i,string text="1")=>"Removed "+undo[i]+" from “"+text+"”";
        Observed Row(int t,string text,bool mine=false,string key="")=>new("bt",key.Length>0?key:t+"-"+text,start+t*1000L,mine,text);
        void ClearIndex()
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            db.Open();
            using var q=db.CreateCommand();
            q.CommandText="DELETE FROM config WHERE k='tapbacks-v1'";
            check(q.ExecuteNonQuery()==1,"测试应从有索引的模拟库升级");
        }
        void Clean()
        {
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);
        }
        for(int i=0;i<6;i++)
        {
            check(TapbackNotice.Parse(Add(i,quote))==new TapbackNotice(kinds[i],false,quote),"添加标记模板");
            check(TapbackNotice.Parse(Remove(i,quote))==new TapbackNotice(kinds[i],true,quote),"撤回标记模板");
            check(TapbackNotice.Parse("Alex Chen "+char.ToLowerInvariant(actions[i][0])+Add(i,quote)[1..],"Alex Chen")
                ==new TapbackNotice(kinds[i],false,quote,true),"带完整姓名的标记");
            check(TapbackNotice.Parse("小岛 removed "+undo[i]+" from “1”","小岛")
                ==new TapbackNotice(kinds[i],true,"1",true),"带姓名的撤回");
        }
        check(TapbackNotice.Parse("Liked \"1\"") is {Kind:"like",Removed:false,Quote:"1"},"直引号");
        check(TapbackNotice.Parse("Loved\u00a0“a\r\nb”")?.Quote=="a\nb","换行和不换行空格");
        foreach(string body in new[]{"Liked “1” 和别的文字","我说 Loved “1”","Disliked “1\"","Liked ”1“","Loved “”",
            "Liked “ ”","Questioned your plan","Removed something from “1”","Liked “1","Liked“1”"})
            check(TapbackNotice.Parse(body)==null,"误判普通句子");
        check(TapbackNotice.Parse("小岛 liked “是”","小林")==null&&TapbackNotice.Parse("小岛说 liked “是”","小岛")==null,
            "普通消息里的姓名与会话不符");
        // 先收到原始点回，蓝牙重连后以带姓名的另一种写法补回，时间提前一秒。
        var bare=Row(7,"Liked “是”");
        var named=Row(6,"小岛 liked “是”");
        int dialog;
        using(var db=new History(file))
        {
            var book=new Inbox(db,"phone");
            dialog=book.Ensure(Target.Number,"小岛").Id;
            book.Select(dialog);
            book.Import([Row(3,"是",true),bare]);
            var replay=book.Import([named]).Single();
            check(replay.Added.Count==0&&book.Active is {Unread:0,Preview:"是"}&&book.Current.LocalId(named)==book.Current.LocalId(bare),
                "重连副本产生独立气泡、未读或预览");
        }
        // 模拟旧版已覆盖全部行、只识别第一种写法的索引。
        using(var db=new History(file))
        {
            db.For(dialog).SaveConfig("tapbacks-v1",new {through=3,events=new[]{new {id=2,at=bare.At,target=1,kind="like",removed=false}}});
            var stale=db.Dialogs!.Rows.Single() with {LastId=3,At=named.At,Preview=named.Body,Mine=false,Unseen=[3]};
            db.SaveDialogs(new InboxIndex(dialog,[stale]));
        }
        using(var db=new History(file))
        {
            var book=new Inbox(db,"phone");
            var store=book.Store(dialog);
            check(book.Active is {Unread:0,Preview:"是",Mine:true,LastId:1},"旧版点回预览和未读没有修复");
            check(store.Get("",8,out _).Single() is {Body:"是",Tapback.Kind:"like"} marked&&marked.Tapback.At==bare.At&&
                book.Search("liked",default).Length==0,"旧缓存升级后仍能看见标记副本");
            check(book.Import([named,bare]).Single().Added.Count==0&&store.Count==1,"重启重新同步时产生重复标记");
            book.Import([Row(8,"小岛 removed a like from “是”")]);
            check(store.Get("",8,out _).Single().Tapback==null,"带姓名的撤回没有生效");
            book.Import([Row(12,"小岛 loved “是”")]);
            check(store.Get("",8,out _).Single().Tapback?.Kind=="heart","只有带姓名的点回时未附着");
            check(book.Import([Row(14,"其他人 liked “是”"),Row(15,"小岛 liked “是”",true)]).Single().Added.Count==2,
                "普通来信或自己发送的同文被折叠");
        }
        using(var db=new History(file))
        {
            var book=new Inbox(db,"phone");
            check(book.Current.Count==3&&book.Current.Get("",8,out _).First().Tapback?.Kind=="heart","再次重启后点回丢失");
        }
        Clean();
        using(var db=new History(file))
        {
            var target=db.Import([Row(0,"1",true)]).Single();
            for(int i=0;i<6;i++)
            {
                var row=Row(i*3+1,Add(i));
                check(db.Import([row],out bool changed).Count==0&&changed,"点回应刷新原行且不能算作新来信");
                var marked=db.Get("",5,out int total).Single();
                check(total==1&&db.Count==1&&marked.Id==target.Id&&marked.Body=="1"&&marked.Tapback==new Tapback(kinds[i],row.At),"标记未更新");
                check(db.Import([row],out changed).Count==0&&!changed,"蓝牙重放应无副作用");
                check(db.Get("1",5,out total).Single()==marked&&total==1&&db.RecentMatches("1",5,default).Single()==marked,"标记重复进入搜索");
                check(db.Import([Row(i*3+2,Remove(i))],out changed).Count==0&&changed&&db.Get("",5,out _).Single()==target,"撤回后应恢复原消息");
            }
            db.Import([Row(31,Add(1)),Row(30,Add(0)),Row(32,Remove(0))]);
            check(db.Get("",5,out _).Single().Tapback?.Kind=="like","旧撤回清掉新类型");
            db.Import([Row(33,Remove(1))]);
            check(db.Get("",5,out _).Single().Tapback==null,"撤回新类型后旧类型不应复活");
            db.Import([Row(35,Add(4))]);
            db.Import([Row(34,Add(3))]);
            check(db.Get("",5,out _).Single().Tapback?.Kind=="emphasis","迟到的早期事件覆盖了较新的标记");
            db.Import([Row(36,Remove(4)),Row(38,Remove(5)),Row(38,Add(5))]);
            check(db.Get("",5,out _).Single()==target,"同秒先撤回后添加未抵消");
            db.Import([Row(39,Add(0)),Row(40,Add(1)),Row(41,Add(2))]);
            check(db.Get("",5,out _).Single().Tapback?.Kind=="dislike","同一消息应只保留最后一种点回");
            db.Draft=quote;
        }
        using(var db=new History(file))
        {
            check(db.Count==1&&db.Get("",1,out _).Single().Tapback?.Kind=="dislike"&&db.Draft==quote,"重开后的点回或草稿错误");
            check(db.RecentMatches("1",5,default).Single().Tapback?.Kind=="dislike","冷启动后的隐藏行截断了首批搜索结果");
            check(db.Get("Removed",50,out var n).Count==0&&n==0,"已折叠的英文通知出现在查找中");
            db.Import([Row(42,quote,true),Row(43,Add(3,quote)),Row(44,Add(2,"同文不存在")),Row(45,Add(1),true)]);
            check(db.Get(quote,10,out _).Single().Tapback?.Kind=="laugh","嵌套引号或换行未匹配");
            check(db.Get("同文不存在",10,out _).Single().Body==Add(2,"同文不存在"),"无对应消息的来信被丢弃");
            check(db.Get(Add(1),10,out _).Single().Mine,"不应把本人输入的文字解释成点回");
            db.Import([Row(42,"同文不存在",true)]);
            check(db.Get("同文不存在",10,out _).Single() is {Mine:true,Tapback.Kind:"dislike"},"迟到原文未恢复关联");
            db.Import([Row(46,"1",true),Row(47,"1"),Row(48,Add(0))]);
            var same=db.Get("",50,out _).Where(r=>r.Body=="1").ToArray();
            check(same.Length==3&&same[0].Tapback?.Kind=="dislike"&&same[1].Tapback?.Kind=="heart"&&same[2].Tapback==null,
                "重复原文应匹配最近一条由我发出的消息");
            var first=db.Import([Row(50,"校时目标",true)]).Single();
            db.Import([Row(60,Add(0,"校时目标"))]);
            db.Import([Row(58,Add(0,"校时目标"))]);
            check(db.Get("校时目标",10,out _).Single() is {Tapback.Kind:"heart"} marked && marked.Id==first.Id&&db.Get("",500,out var total).Count==total,
                "蓝牙校时副本和点回重复扣减了可见数量");
        }
        Clean();
        // 截图中的 12 个事件，5 个落在第一秒，7 个落在第二秒。每秒分别反序重放。
        string[] events=[Add(0),Add(1),Remove(0),Remove(1),Add(2),Add(3),Remove(2),Add(4),Remove(3),Add(5),Remove(4),Remove(5)];
        for(int permutation=0;permutation<4;permutation++)
        {
            var first=events.Take(5).Select(x=>Row(12,x));
            var second=events.Skip(5).Select(x=>Row(13,x));
            if((permutation&1)!=0)first=first.Reverse();
            if((permutation&2)!=0)second=second.Reverse();
            using(var db=new History(file))
            {
                db.Import([Row(1,"1",true)]);
                check(db.Import(first).Count==0&&db.Get("",20,out _).Single().Tapback?.Kind=="dislike","第一秒应只剩踩");
                var rows=db.Import(second.Append(Row(14,"结束")));
                check(rows.Count==1&&MessageAlert.From(rows,0)==new MessageAlert(1,"结束"),"标记导致重复未读或托盘通知");
                check(db.Count==2&&db.Get("",20,out _).All(r=>r.Tapback==null),"截图序列结束后仍有标记");
            }
            ClearIndex();
            using(var db=new History(file))
                check(db.Count==2&&db.Get("",20,out _).All(x=>x.Tapback==null),"重新识别旧记录后仍有多余气泡");
            Clean();
        }
        using(var db=new History(file))
        {
            db.SaveContact("legacy",new("小岛"));
            _=new Inbox(db,"legacy");
            db.Import([Row(1,"老消息",true),Row(2,"小岛 loved “老消息”")]);
            db.Import(Enumerable.Range(3,400).Select(i=>Row(i,"记录 "+i)));
            db.Import([Row(450,Add(5,"老消息")),Row(451,Remove(0,"老消息"))]);
            db.Import([Row(452,"同秒",true) with {At=start+452750},Row(452,Add(4,"同秒"))]);
            var failed=db.BeginSend("没有发出去","bt");db.FinishSend(failed.Id,"failed");
            db.Import([new Observed("bt","false",failed.At+1500,false,Add(0,"没有发出去"))]);
            check(db.Get("没有发出去",10,out _).Count==2,"未发出的消息被错误关联");
            check(db.Get("同秒",10,out _).Single().Tapback?.Kind=="emphasis","本机毫秒时间与 MAP 秒级时间不匹配");
        }
        ClearIndex();
        using(var db=new History(file,deferOldTapbacks:true))
        {
            check(db.HasOldTapbacksToCheck&&db.Get("",120,out _).Count==120,"旧页不应阻塞首屏");
            var live=Row(501,Add(3,"同秒"));
            db.Import([live]);
            check(db.FinishTapbackIndex()&&!db.HasOldTapbacksToCheck,"未完成早期点回索引");
            check(db.Get("同秒",20,out _).Single().Tapback?.Kind=="laugh","后台补齐覆盖了当前会话新标记");
            var list=db.GetPage("",120,121,out int total,out int newer);
            check(list.Count==120&&total==404&&newer==284&&list[0].Tapback?.Kind=="question","旧历史分页或跨页点回出错");
            check(db.Advance(1,1,out int n)==3&&n==1,"翻页把点回文本当成了一行");
            check(db.Get("老消息",1,out var hits).Single().Tapback?.Kind=="question"&&hits==1,"跨页点回搜索重复");
        }
        using(var db=new History(file,deferOldTapbacks:true))
            check(!db.HasOldTapbacksToCheck&&db.Count==404&&db.Get("同秒",10,out _).Single().Tapback?.Kind=="laugh","重开后重复整理了旧记录");
        var bytes=File.ReadAllBytes(file);
        check(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("Removed a heart"))<0&&
              bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("老消息"))<0,"点回索引写入了明文");
        Clean();
    }
}
