using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace PokeDesk.Checks;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out PixelRect bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd,IntPtr region);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled(out bool enabled);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd,int index,IntPtr value);

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr h,IntPtr after,string? type,string? name);

    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern IntPtr NotifyPower(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);

    // 只向测试自己的隐藏窗口提交这组消息，不改变系统电源状态。
    private static async Task CheckTrayResume(DeskWindow window,Sandbox phone)
    {
        var start=window.Connection.Epoch;
        var incoming=new Core.Observed("bt","resume-item",DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            false,"唤醒后送达",Handle:"AB11",Read:false);
        phone.Inbox=[incoming];
        foreach(int code in new[]{18,7})NotifyPower(window.Handle,0x0218,code,IntPtr.Zero);
        for(int i=0;i<80&&!(window.Connection.State.Ready&&window.Connection.Book.Active?.Unread==1);i++)
            await Task.Delay(45);
        if(window.Connection.Epoch!=start+1||!window.Connection.State.Ready||
            window.Connection.Book.Active?.Unread!=1||IsWindowVisible(window.Handle)||
            phone.Seen.Count!=0||phone.Sent!=0)
            throw new Exception("连续恢复事件触发了重复连接，或后台来信没有保持未读");
        Console.WriteLine("TRAY RESUME PASS duplicate events=2 reconnects=1 unread=1 receipts=0");
    }

    // 检查真实合成条件，防止自定义窗口区域覆盖系统圆角。
    private static void CheckDwm(DeskWindow window)
    {
        IntPtr hwnd=window.Handle;
        var region=CreateRectRgn(0,0,0,0);
        if(region==IntPtr.Zero)throw new Exception("无法查询原生窗口区域");
        try
        {
            int kind=GetWindowRgn(hwnd,region);
            long style=GetWindowLongPtr(hwnd,-16).ToInt64(),exStyle=GetWindowLongPtr(hwnd,-20).ToInt64();
            int hr=DwmGetWindowAttribute(hwnd,33,out int rounding,4);
            bool composed=DwmIsCompositionEnabled(out var active)==0&&active;
            Console.WriteLine($"DWM state={window.WindowState} composition={composed} corner={rounding} applied={window.DwmFrameApplied} region={kind} style={style:X} extended={exStyle:X}");
            if(kind!=0||(exStyle&0x80000)!=0)
                throw new Exception("仍存在硬裁切区域或分层窗口");
            if(!composed||(style&0xc40000)!=0xc40000)
                throw new Exception("缺少 DWM 合成或可调整窗口框架");
            if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)&&(hr!=0||rounding!=2||!window.DwmFrameApplied))
                throw new Exception("系统未接受无描边标准圆角");
        }
        finally{DeleteObject(region);}
    }

    // 仅在隔离的测试窗体上走真实最大化、还原流程。全程隐藏且不激活。
    private static async Task CheckFrameRestore(DeskWindow window)
    {
        CheckWindowInsets(window);
        IntPtr hwnd=window.Handle;
        string draft=await window.View.ExecuteScriptAsync("document.getElementById('draft').value");
        window.SetupMenu();
        window.HideToTray();
        await Task.Delay(80);
        if(IsWindowVisible(hwnd))throw new Exception("收到托盘后窗口仍然可见");
        window.Reveal();
        await Task.Delay(120);
        if(!IsWindowVisible(hwnd)||draft!=await window.View.ExecuteScriptAsync("document.getElementById('draft').value"))
            throw new Exception("托盘恢复失败或草稿丢失");
        CheckWindowInsets(window);
        Console.WriteLine("TRAY RESTORE PASS");
        const int Cloak=13,ExStyle=-20,NoActivate=0x08000000;
        int hidden=1;
        if(DwmSetWindowAttribute(hwnd,Cloak,ref hidden,4)!=0)
            throw new Exception("无法隐藏隔离测试窗口");
        var saved=GetWindowLongPtr(hwnd,ExStyle);
        try
        {
            SetWindowLongPtr(hwnd,ExStyle,(IntPtr)(saved.ToInt64()|NoActivate));
            window.WindowState=WindowState.Maximized;
            await Task.Delay(250);
            CheckDwm(window);
            GetWindowRect(hwnd,out var outer);
            GetWindowRect(FindWindowEx(window.Handle,0,null,null),out var inner);
            var work=System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            Console.WriteLine($"MAXIMIZED outer={outer.Left},{outer.Top},{outer.Right},{outer.Bottom}, inner={inner.Left},{inner.Top},{inner.Right},{inner.Bottom}, work={work}");
            if(window.WindowState!=WindowState.Maximized||Math.Abs(inner.Left-work.Left)>1||
                Math.Abs(inner.Right-work.Right)>1||Math.Abs(inner.Top-work.Top)>1||Math.Abs(inner.Bottom-work.Bottom)>1)
                throw new Exception("最大化时内容没有铺满工作区");
            window.WindowState=WindowState.Normal;
            await Task.Delay(250);
            CheckWindowInsets(window);
            window.WindowState=WindowState.Minimized;
            await Task.Delay(120);
            window.WindowState=WindowState.Normal;
            await Task.Delay(220);
            CheckWindowInsets(window);
        }
        finally{SetWindowLongPtr(hwnd,ExStyle,saved);}
    }

    private static void CheckWindowInsets(DeskWindow window)
    {
        if(!GetWindowRect(window.Handle,out var outer)
            || !GetWindowRect(FindWindowEx(window.Handle,0,null,null),out var inner))
            throw new Exception("读取原生窗口尺寸失败");
        int[] offsets=[inner.Left-outer.Left,inner.Top-outer.Top,outer.Right-inner.Right,outer.Bottom-inner.Bottom];
        Console.WriteLine("WINDOW EDGES px "+string.Join(",",offsets));
        if(Array.Exists(offsets,n=>n!=0))throw new Exception("WebView2 与窗口外沿存在缝隙或系统标题栏");
        CheckDwm(window);
    }
}
