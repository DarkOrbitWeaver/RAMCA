using LocalIdeBridge.Core;

namespace Ramca.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length is 2 or 3 && args[0] == "--smoke-test")
            return DesktopSmoke.Run(args[1],args.Length==3?args[2]:"graphite");
        var home = Array.IndexOf(args,"--home");
        try
        {
            var paths=new PortablePaths(home>=0 && home+1<args.Length ? args[home+1] : null);
            using(WorkbenchHost.AcquirePortableLease(paths))
            {
                var config=AppConfig.Load(paths);
                RestartPreferences.Apply(paths,config);
                if(WorkspaceRemoval.Apply(paths,config) is {} notice)MessageBox.Show(notice,"Workspace trust",MessageBoxButtons.OK,MessageBoxIcon.Information);
                Theme.ApplyPreset(config.DesktopTheme);
                if(!config.SetupCompleted)
                {
                    using var setup=new SetupDialog(paths,config);
                    if(setup.ShowDialog()!=DialogResult.OK)return 0;
                    Theme.ApplyPreset(config.DesktopTheme);
                }
            }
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
