using System.Runtime.InteropServices;
using System.Windows;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X,Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] private static extern bool PostNative(IntPtr hwnd,uint message,IntPtr w,IntPtr l);

    private (int X,int Y,double Dpi)? _titleOrigin;

    // 先兑现跨过拖动阈值的那一段位移。将所有位移相对按下时的位置计算，
    // 保留小幅拖动，并在 WebView2 仍持有指针时连续跟随，避免反馈抖动。
    private void MoveFromTitle(int dx,int dy,bool start)
    {
        if(!IsVisible || WindowState==WindowState.Minimized || _exiting ||
            dx is < -65535 or > 65535 || dy is < -65535 or > 65535)return;
        if(start)
            _titleOrigin=WindowState==WindowState.Normal && GetWindowRect(_hwnd,out var r)
                ? (r.Left,r.Top,Dpi/96.0) : null;
        if(_titleOrigin is { } a && WindowState==WindowState.Normal)
        {
            const uint NoSizeOrActivation=0x0001|0x0004|0x0010;
            SetWindowPos(_hwnd,IntPtr.Zero,a.X+(int)Math.Round(dx*a.Dpi),
                a.Y+(int)Math.Round(dy*a.Dpi),0,0,NoSizeOrActivation);
        }
        // 真实鼠标由系统处理后续吸附、跨屏与从最大化拖回。异步投递，
        // 避免在 WebMessage 回调内进入系统移动循环。隔离窗口不接管系统鼠标。
        if(!start || _isolated || GetAsyncKeyState(1)>=0 || !GetCursorPos(out var point))return;
        const uint WmNcLButtonDown=0x00a1;
        const int HtCaption=2;
        int xy=unchecked((point.X&0xffff)|((point.Y&0xffff)<<16));
        ReleaseCapture();
        PostNative(_hwnd,WmNcLButtonDown,(IntPtr)HtCaption,(IntPtr)xy);
    }

    // WebView2 是单独的子窗口。把边缘按下交还系统，使用原生八向缩放和最小尺寸约束。
    private void BeginResize(int edge)
    {
        if (_isolated || WindowState!=WindowState.Normal || edge is <1 or >8 ||
            GetAsyncKeyState(1)>=0 || !IsVisible) return;
        ReleaseCapture();
        PostNative(_hwnd,0x0112,(IntPtr)(0xF000+edge),IntPtr.Zero);
    }
}
