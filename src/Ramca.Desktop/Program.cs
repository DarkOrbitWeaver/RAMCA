using LocalIdeBridge.Core;

namespace Ramca.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0] == "--smoke-test")
            return DesktopSmoke.Run(args[1]);
        var home = Array.IndexOf(args,"--home");
        try
        {
            var paths=new PortablePaths(home>=0 && home+1<args.Length ? args[home+1] : null);
            using var form=new MainWindow(paths);
            Application.Run(form);
            return form.ExitCode;
        }
        catch(Exception ex)
        {
            MessageBox.Show("RAMCA could not start. "+ex.GetType().Name+": "+ex.Message,"RAMCA",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}
