using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Notifications;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using PokeDesk.Core;
using System.IO;

namespace PokeDesk.Checks;

internal static partial class Program
{
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid,nint outer,uint context,in Guid iid,out nint instance);
    private static void TestActivation(Action<bool,string> verify)
    {
        string action="",reply="";
        using var receiver=new ToastActivation((a,b)=>{action=a;reply=b;});
        var token=Guid.NewGuid();
        receiver.Start(token);
        var iid=typeof(INotificationActivationCallback).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(token,0,4,iid,out nint ptr));
        var data=Marshal.AllocCoTaskMem(2*IntPtr.Size);
        var name=Marshal.StringToCoTaskMemUni("reply");
        var value=Marshal.StringToCoTaskMemUni("测试快回");
        try
        {
            Marshal.WriteIntPtr(data,name);Marshal.WriteIntPtr(data,IntPtr.Size,value);
            var callback=(INotificationActivationCallback)Marshal.GetObjectForIUnknown(ptr);
            verify(callback.Activate("other","reply:local",data,1)<0&&action=="","非本应用通知误触发");
            verify(callback.Activate(DesktopAlerts.AppId,"reply:local",data,1)==0&&action=="reply:local"&&reply=="测试快回","COM 回复字段解析失败");
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);Marshal.FreeCoTaskMem(value);Marshal.FreeCoTaskMem(data);Marshal.Release(ptr);
        }
    }
    private static async Task<int> CheckToast()
    {
        using var app=Registry.CurrentUser.OpenSubKey(@"Software\Classes\AppUserModelId\"+DesktopAlerts.AppId);
        if(app?.GetValue("DisplayName") as string!="iLink")return 2;
        if(app.GetValue("CustomActivator") as string!=ToastActivation.Id.ToString("B"))return 4;
        var iid=typeof(INotificationActivationCallback).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(ToastActivation.Id,0,4,iid,out nint receiver));
        Marshal.Release(receiver);
        Console.WriteLine("Live COM activator OK");
        var notifier=ToastNotificationManager.CreateToastNotifier(DesktopAlerts.AppId);
        string tag=Guid.NewGuid().ToString("N")[..12];
        var xml=new Windows.Data.Xml.Dom.XmlDocument();
        var folder=Directory.CreateTempSubdirectory("ilink-toast-").FullName;
        var picture=Path.Combine(folder,tag+".png");
        using(var bmp=new System.Drawing.Bitmap(72,72))
        {
            using var g=System.Drawing.Graphics.FromImage(bmp);g.Clear(System.Drawing.Color.DodgerBlue);
            bmp.Save(picture,System.Drawing.Imaging.ImageFormat.Png);
        }
        var logo=AlertImages.ToastIcon("local.test","示例",picture,folder);
        if(logo==null){Directory.Delete(folder,true);return 5;}
        const string sample="本机通知测试 使用代码 042683 进行安全验证，有效期 10 分钟";
        var action=AlertAction.ForMessage(new Dialog(3,"local","12345"),new MessageAlert(1,sample),true);
        xml.LoadXml(DesktopAlerts.Xml("iLink",sample,"notifications",logo,action,tag));
        var test=new ToastNotification(xml){SuppressPopup=true,Group="local-test",Tag=tag,ExpirationTime=DateTimeOffset.Now.AddMinutes(1)};
        Console.WriteLine("Notifier "+notifier.Setting);
        test.Failed+=(_,e)=>Console.WriteLine("Failure: "+e.ErrorCode.HResult.ToString("X8"));
        try
        {
            notifier.Show(test);
            for(int i=0;i<16;i++)
            {
                await Task.Delay(160);
                var rows=ToastNotificationManager.History.GetHistory(DesktopAlerts.AppId);
                if(rows.Any(t=>t.Tag==tag&&t.Group=="local-test"&&t.Content.GetXml().Contains("本机通知测试")&&t.Content.GetXml().Contains("hint-inputId")&&t.Content.GetXml().Contains("appLogoOverride")&&t.Content.GetXml().Contains(new Uri(logo).AbsoluteUri)&&t.Content.GetXml().Contains("Verification code: 042683")&&t.Content.GetXml().Contains("placement=\"contextMenu\"")))
                {
                    Console.WriteLine("Windows preview, reply, avatar and verification attribution and context action OK.");
                    return 0;
                }
            }
            return 3;
        }
        finally{ToastNotificationManager.History.Remove(tag,"local-test",DesktopAlerts.AppId);Directory.Delete(folder,true);}
    }
}
