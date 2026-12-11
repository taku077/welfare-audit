using System.Windows;
namespace WelfareAudit.Desktop;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try { new MainWindow(e.Args).Show(); }
        catch (Exception ex) { MessageBox.Show(ex.Message,"起動できませんでした",MessageBoxButton.OK,MessageBoxImage.Error); Shutdown(1); }
    }
}
