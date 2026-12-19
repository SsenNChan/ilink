using System.Runtime.InteropServices;

namespace PokeDesk;

// 菜单粘贴和浏览器拒绝写入时的后备路径。只处理 CF_UNICODETEXT，不在界面线程上
// 调用 OLE，也不在等候剪贴板时持有它。所有 Open/Close 配对在同一个工作线程内。
internal class TextClipboard
{
    private const uint UnicodeText=13;
    private readonly SemaphoreSlim _gate=new(1,1);
    private int _writes,_reads;
    // 只隔离操作系统共享的五个入口。测试仍走同一套工作线程、重试和 Unicode 内存管理。
    protected virtual bool Open(nint owner)=>OpenClipboard(owner);
    protected virtual void Close()=>CloseClipboard();
    protected virtual uint Sequence=>GetClipboardSequenceNumber();
    protected virtual nint Content=>GetClipboardData(UnicodeText);
    protected virtual bool Publish(nint handle)=>EmptyClipboard()&&SetClipboardData(UnicodeText,handle)!=0;

    internal void Cancel()
    {
        Interlocked.Increment(ref _writes);
        Interlocked.Increment(ref _reads);
    }

    internal Task<bool> Write(nint owner,string value)
    {
        if(owner==0||value.Length is 0 or >300000||value.Contains('\0'))return Task.FromResult(false);
        int ticket=Interlocked.Increment(ref _writes);
        uint sequence=Sequence;
        return Access(owner,()=>Volatile.Read(ref _writes)==ticket&&Sequence==sequence,
            ()=>SetText(value),false);
    }

    internal Task<string> Read()
    {
        int ticket=Interlocked.Increment(ref _reads);
        return Access(0,()=>Volatile.Read(ref _reads)==ticket,GetText,"");
    }

    private async Task<T> Access<T>(nint owner,Func<bool> current,Func<T> access,T failed)
    {
        if(!await _gate.WaitAsync(600).ConfigureAwait(false))return failed;
        try
        {
            if(!current())return failed;
            for(int attempt=0;attempt<9&&current();attempt++)
            {
                if(attempt>0)await Task.Delay(Math.Min(80,5<<attempt)).ConfigureAwait(false);
                var result=await Task.Run(()=>{
                    if(!current())return (retry:false,value:failed);
                    if(!Open(owner))return (retry:true,value:failed);
                    try { return (retry:false,value:current()?access():failed); }
                    finally { Close(); }
                }).ConfigureAwait(false);
                if(!result.retry)return result.value;
            }
        }
        catch(ExternalException) { }
        finally { _gate.Release(); }
        return failed;
    }

    private string GetText()
    {
        nint handle=Content;
        if(handle==0)return "";
        // 最坏情况下每个换行都以 CRLF 存放。拒绝超限文本，不截断用户选区。
        int max=(int)Math.Min((ulong)GlobalSize(handle)/2,Target.MaxChars*2+1UL);
        if(max==0)return "";
        nint data=GlobalLock(handle);
        if(data==0)return "";
        try
        {
            string raw=Marshal.PtrToStringUni(data,max);
            int end=raw.IndexOf('\0');
            if(end<=0)return "";
            string text=raw[..end].Replace("\r\n","\n").Replace('\r','\n');
            return text.Length<=Target.MaxChars?text:"";
        }
        finally { GlobalUnlock(handle); }
    }

    private bool SetText(string text)
    {
        string windows=text.Replace("\r\n","\n").Replace('\r','\n').Replace("\n","\r\n");
        byte[] bytes=Encoding.Unicode.GetBytes(windows+"\0");
        nint handle=GlobalAlloc(2,(nuint)bytes.Length); // GMEM_MOVEABLE，成功后由系统接管。
        if(handle==0)return false;
        try
        {
            nint data=GlobalLock(handle);
            if(data==0)return false;
            try { Marshal.Copy(bytes,0,data,bytes.Length); }
            finally { GlobalUnlock(handle); }
            if(!Publish(handle))return false;
            handle=0;
            return true;
        }
        finally { if(handle!=0)GlobalFree(handle); }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format,nint data);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags,nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
}
