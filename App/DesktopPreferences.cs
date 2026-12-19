using Microsoft.Win32;
using System.Windows.Threading;

namespace PokeDesk;

internal static class LoginStart
{
    private const string PathKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static string Command(string path)=>$"\"{path}\" --tray";
    internal static void Set(bool enabled)
    {
        using var run=Registry.CurrentUser.CreateSubKey(PathKey);
        if(enabled)run.SetValue("iLink",Command(Environment.ProcessPath!));
        else run.DeleteValue("iLink",false);
    }
    internal static void RemoveIfOwned(string file)
    {
        using var run=Registry.CurrentUser.OpenSubKey(PathKey,true);
        if(string.Equals(run?.GetValue("iLink") as string,Command(file),StringComparison.OrdinalIgnoreCase))
            run!.DeleteValue("iLink",false);
    }
    internal static void Refresh()
    {
        using var run=Registry.CurrentUser.OpenSubKey(PathKey);
        if(run?.GetValue("iLink") as string!=Command(Environment.ProcessPath!))Set(true);
    }
}

internal sealed partial class DeskWindow
{
    private DispatcherTimer? _retention;
    private void StartRetention()
    {
        if(_settings.Value.AutoStart)LoginStart.Refresh();
        _=Task.Run(AlertImages.Prune);
        _retention=new(){Interval=TimeSpan.FromMinutes(5)};
        _retention.Tick+=async (_,_)=>{
            _retention.Stop();
            try
            {
                _alerts.ExpireActions();
                var affected=await Task.Run(()=>{
                    AlertImages.Prune();
                    return _book.Expire(DateTimeOffset.UtcNow);
                });
                if(_exiting||affected.Length==0)return;
                foreach(int id in affected)if(_book.Get(id)?.Unread==0)_alerts.Remove("m-"+id);
                PublishInbox();
                if(affected.Contains(_shown)){_through=_focus=0;PublishMessages();}
                Tell("expired",affected);
            }
            catch(Microsoft.Data.Sqlite.SqliteException){ /* 数据库忙时下轮再试 */ }
            finally{if(!_exiting)_retention.Start();}
        };
        _retention.Start();
    }
}
