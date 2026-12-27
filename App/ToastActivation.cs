using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PokeDesk;

[ComVisible(true),Guid("53E31837-6600-4A81-9395-75CFFE746F94"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INotificationActivationCallback
{
    [PreserveSig] int Activate([MarshalAs(UnmanagedType.LPWStr)] string app,[MarshalAs(UnmanagedType.LPWStr)] string args,
        nint inputs,uint count);
}

[ComVisible(true),Guid("00000001-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IToastFactory
{
    [PreserveSig] int CreateInstance(nint outer,in Guid iid,out nint result);
    [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool locked);
}

[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class ToastActivation : IToastFactory,INotificationActivationCallback,IDisposable
{
    internal static readonly Guid Id=new("99B535D7-A106-423E-8321-8DA3474AE650");
    private readonly Action<string,string> _dispatch;
    private uint _cookie;
    internal ToastActivation(Action<string,string> dispatch)=>_dispatch=dispatch;
    [DllImport("ole32.dll")]private static extern int CoRegisterClassObject(in Guid clsid,
        [MarshalAs(UnmanagedType.IUnknown)]object factory,uint context,uint flags,out uint cookie);
    [DllImport("ole32.dll")]private static extern int CoRevokeClassObject(uint cookie);
    internal void Start(Guid clsid)
    {
        // CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE。回调和窗口使用同一个 STA。
        Marshal.ThrowExceptionForHR(CoRegisterClassObject(clsid,this,4,1,out _cookie));
    }
    internal void Register(RegistryKey app,string file)
    {
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\"+Id.ToString("B")+@"\LocalServer32");
        key.SetValue("",$"\"{file}\" --tray");
        Start(Id);
        app.SetValue("CustomActivator",Id.ToString("B"));
    }
    public int CreateInstance(nint outer,in Guid iid,out nint result)
    {
        result=0;
        if(outer!=0)return unchecked((int)0x80040110);
        var unk=Marshal.GetIUnknownForObject(this);
        try{return Marshal.QueryInterface(unk,in iid,out result);}
        finally{Marshal.Release(unk);}
    }
    public int LockServer(bool locked)=>0;
    public int Activate(string app,string args,nint inputs,uint count)
    {
        if(app!=DesktopAlerts.AppId||string.IsNullOrEmpty(args)||count>4||count>0&&inputs==0)return unchecked((int)0x80070057);
        string reply="";
        for(int i=0;i<count;i++)
        {
            int offset=2*i*IntPtr.Size;
            if(Marshal.PtrToStringUni(Marshal.ReadIntPtr(inputs,offset))=="reply")
                reply=Marshal.PtrToStringUni(Marshal.ReadIntPtr(inputs,offset+IntPtr.Size))??"";
        }
        _dispatch(args,reply);
        return 0;
    }
    public void Dispose()
    {
        if(_cookie!=0){CoRevokeClassObject(_cookie);_cookie=0;}
    }
}

internal sealed record AlertAction(int Thread,string Device,string Number,string App,bool Reply,string? Code,HashSet<long> Visible)
{
    internal static AlertAction? ForApp(string app,string body)=>VerificationCode.Find(body) is { } code?
        new(-1,"","",app,false,code,[]):null;
    internal static AlertAction? ForMessage(Dialog d,MessageAlert alert,bool acknowledged)
    {
        var code=alert.Count==1?VerificationCode.Find(alert.Text):null;
        bool reply=acknowledged&&Address.Recipient(d.Number)!=null;
        return !reply&&code==null?null:new(d.Id,d.Device,d.Number,"",reply,code,(d.Unseen??[]).ToHashSet());
    }
}
