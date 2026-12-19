using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PokeDesk.Checks;

// 只替换系统共享的剪贴板，用私有的 HGLOBAL 验证真实 UTF-16 读写、并发和重试。
internal sealed class ClipboardCheck:TextClipboard,IDisposable
{
    private int _thread,_sequence,_attempts;
    private nint _handle;
    private volatile bool _busy,_reject;
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
    protected override uint Sequence=>(uint)Volatile.Read(ref _sequence);
    protected override bool Open(nint owner)
    {
        Interlocked.Increment(ref _attempts);
        if(_busy)return false;
        Check(Interlocked.CompareExchange(ref _thread,Environment.CurrentManagedThreadId,0)==0,"并发访问");
        return true;
    }
    protected override void Close()
    {
        Check(Interlocked.Exchange(ref _thread,0)==Environment.CurrentManagedThreadId,"跨线程关闭");
    }
    protected override nint Content=>_handle;
    protected override bool Publish(nint next)
    {
        Check(_thread==Environment.CurrentManagedThreadId,"未锁定就写入");
        if(_reject)return false;
        Dispose();
        _handle=next;
        Interlocked.Increment(ref _sequence);
        return true;
    }
    public void Dispose()
    {
        if(_handle!=0){Check(GlobalFree(_handle)==0,"句柄泄漏");_handle=0;}
    }
    private static void Check(bool ok,string step)
    {
        if(!ok)throw new InvalidOperationException("剪贴板检查失败 "+step);
    }

    internal static async Task<int> Run()
    {
        using var clip=new ClipboardCheck();
        const string example="  你好  D\u0301  𠀀\r\n第二行\r3\n";
        Check(await clip.Write(1,example)&&await clip.Read()==example.ReplaceLineEndings("\n"),"多行纯文本");
        clip._busy=true;
        var burst=Enumerable.Range(0,200).Select(i=>clip.Write(1,"内容 "+i)).ToArray();
        await Task.Delay(75);
        Check(!burst[^1].IsCompleted,"占用时仍应等待最后一次写入");
        clip._busy=false;
        var results=await Task.WhenAll(burst);
        Check(results.Count(done=>done)==1&&results[^1]&&await clip.Read()=="内容 199","连点时最后一次写入优先");
        clip._busy=true;
        var old=clip.Write(1,"过期内容");
        await Task.Delay(35);
        Interlocked.Increment(ref clip._sequence);
        clip._busy=false;
        Check(!await old&&await clip.Read()=="内容 199","旧请求覆盖了较新的外部操作");
        Check(await clip.Write(1,new string('甲',6001))&&await clip.Read()=="","超长粘贴发生截断");
        Check(await clip.Write(1,new string('\n',6000))&&(await clip.Read()).Length==6000,"换行上限");
        clip._busy=true;
        var cancelled=clip.Write(1,"取消");
        clip.Cancel();
        Check(!await cancelled,"取消后仍写入");
        int before=clip._attempts;
        var busy=clip.Read();
        await Task.Delay(50);
        Check(!busy.IsCompleted,"占用时未异步重试");
        Check(await busy==""&&clip._attempts-before==9,"持续占用应在有限时间内结束");
        clip._busy=false;clip._reject=true;
        Check(!await clip.Write(1,"写入失败"),"提交失败时错误地返回成功");
        clip._reject=false;
        Check(await clip.Write(1,"恢复")&&await clip.Read()=="恢复","解除占用后无法复制");
        Console.WriteLine("CLIPBOARD PASS 200 requests, 1 commit; Unicode, stale, cancellation, contention, recovery");
        return 0;
    }
}
