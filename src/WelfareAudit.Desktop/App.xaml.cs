using System.Windows;
namespace WelfareAudit.Desktop;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if(Array.IndexOf(e.Args,"--create-sqlite-candidate") is int migration && migration>=0)
            {
                int target=Array.IndexOf(e.Args,"--data-dir");
                if(migration+1>=e.Args.Length||target<0||target+1>=e.Args.Length||
                   e.Args[migration+1].StartsWith("--")||e.Args[target+1].StartsWith("--"))
                    throw new ArgumentException("移行元と新規保存先の指定が必要です。");
                Store.CreateDatabaseCandidate(e.Args[migration+1],e.Args[target+1]);
                Shutdown(0);return;
            }
            // Explicit opt-in offline import; never replace an existing data directory.
            // No change to the approved application screens or ordinary startup.
            if(Array.IndexOf(e.Args,"--import-legacy") is int index && index>=0)
            {
                int target=Array.IndexOf(e.Args,"--data-dir");
                if(index+1>=e.Args.Length||target<0||target+1>=e.Args.Length||
                   e.Args[index+1].StartsWith("--")||e.Args[target+1].StartsWith("--"))
                    throw new ArgumentException("移行元と新規保存先の指定が必要です。");
                LegacyImport.CreateCandidate(e.Args[index+1],e.Args[target+1]);
                Shutdown(0);return;
            }
            if(Array.IndexOf(e.Args,"--restore-backup") is int restore && restore>=0)
            {
                int target=Array.IndexOf(e.Args,"--data-dir");
                if(restore+1>=e.Args.Length||target<0||target+1>=e.Args.Length||
                   e.Args[restore+1].StartsWith("--")||e.Args[target+1].StartsWith("--"))
                    throw new ArgumentException("復元元と新規保存先の指定が必要です。");
                Store.RestoreBackupCandidate(e.Args[restore+1],e.Args[target+1]);
                Shutdown(0);return;
            }
            new MainWindow(e.Args).Show();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message,"起動できませんでした",MessageBoxButton.OK,MessageBoxImage.Error); Shutdown(1); }
    }
}
