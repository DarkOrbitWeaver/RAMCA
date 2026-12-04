using LocalIdeBridge.Core;

namespace Ramca.Desktop;

// No account or external connection is required on first launch.
// The user explicitly confirms the exact folder before granting trust.
internal sealed class SetupDialog:Form
{
    private readonly PortablePaths paths;
    private readonly AppConfig config;
    private readonly TextBox folder=Theme.Input(),alias=Theme.Input();
    private readonly CheckBox trust=new(){Text="I trust this project and authorize its configured engineering tools.",AutoSize=true,ForeColor=Theme.Text};
    private readonly CheckBox push=new(){Text="Allow Git pushes (repository restrictions still apply)",AutoSize=true,ForeColor=Theme.Text};
    private readonly ComboBox theme=Theme.Combo();
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,BackColor=Theme.Raised,ForeColor=Theme.Text};
    private readonly Label error=Theme.Label("",false,Theme.Small);
    private readonly Button finish;
    internal SetupDialog(PortablePaths paths,AppConfig config)
    {
        this.paths=paths;this.config=config;
        Text="Welcome to RAMCA";Size=new Size(700,680);MinimumSize=new Size(600,610);
        StartPosition=FormStartPosition.CenterScreen;BackColor=Theme.Base;ForeColor=Theme.Text;
        Font=Theme.Body;AutoScaleMode=AutoScaleMode.Dpi;MaximizeBox=false;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(65,65,28,38,28,38,42,36,28,36,38,-1,44);rows.Padding=new Padding(22);Controls.Add(rows);
        var intro=Theme.Flow(true);intro.Controls.Add(Theme.Label("Set up your workspace",false,Theme.Heading));
        intro.Controls.Add(Theme.Label("A local engineering host. No account required.",true));rows.Controls.Add(intro,0,0);
        var info=Theme.Label("New installations default to localhost. Existing connection settings are preserved. Public HTTPS invitations are created on demand; state stays inside the portable folder.",true);
        info.MaximumSize=new Size(600,0);rows.Controls.Add(info,0,1);
        rows.Controls.Add(Theme.Label("Project folder",true),0,2);
        var pick=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        pick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folder.Dock=DockStyle.Fill;folder.Text=config.DefaultWorkspace??Path.Combine(paths.SandboxDir,"starter-project");
        pick.Controls.Add(folder,0,0);
        pick.Controls.Add(Theme.Button("Browse",()=>{using var dlg=new FolderBrowserDialog{ShowNewFolderButton=true,Description="Choose a project folder"};if(dlg.ShowDialog(this)==DialogResult.OK)folder.Text=dlg.SelectedPath;},"folder"),1,0);
        rows.Controls.Add(pick,0,3);
        rows.Controls.Add(Theme.Label("Workspace name",true),0,4);alias.Dock=DockStyle.Fill;alias.MaxLength=80;
        alias.Text=Path.GetFileName(folder.Text.TrimEnd(Path.DirectorySeparatorChar));rows.Controls.Add(alias,0,5);
        trust.MaximumSize=new Size(600,0);rows.Controls.Add(trust,0,6);
        push.Checked=config.Autonomy.GitPushPolicy=="allow";rows.Controls.Add(push,0,7);
        rows.Controls.Add(Theme.Label("Appearance",true),0,8);
        theme.Items.AddRange(["Graphite Blue","Deep Violet","Slate Mono","Light"]);
        theme.SelectedIndex=Math.Max(0,Array.IndexOf(new[]{"graphite","violet","mono","light"},config.DesktopTheme));theme.Dock=DockStyle.Fill;rows.Controls.Add(theme,0,9);
        error.AutoSize=false;error.Dock=DockStyle.Fill;error.ForeColor=Theme.ErrorText;rows.Controls.Add(error,0,11);
        var listen=Theme.Flow();listen.Controls.Add(Theme.Label("Listener port (0 = automatic)",true));port.Value=config.Connection.Port;listen.Controls.Add(port);rows.Controls.Add(listen,0,10);
        var actions=Theme.Flow();actions.FlowDirection=FlowDirection.RightToLeft;actions.Dock=DockStyle.Fill;
        finish=Theme.Button("Trust and launch",Finish,"check",true);finish.Enabled=false;
        var cancel=Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();});
        actions.Controls.Add(finish);actions.Controls.Add(cancel);actions.Controls.Add(Theme.Button("Check tools",()=>{using var dlg=new DiagnosticsDialog(paths,config,true);dlg.ShowDialog(this);},"activity"));rows.Controls.Add(actions,0,12);CancelButton=cancel;
        trust.CheckedChanged+=(_,_)=>finish.Enabled=trust.Checked;
        folder.TextChanged+=(_,_)=>{trust.Checked=false;try{alias.Text=Path.GetFileName(folder.Text.TrimEnd(Path.DirectorySeparatorChar));}catch(ArgumentException){alias.Clear();}};
    }
    internal void SmokeFinish(string path,string name,string preset)
    {
        folder.Text=path;alias.Text=name;theme.SelectedIndex=Array.IndexOf(new[]{"graphite","violet","mono","light"},preset);
        trust.Checked=true;finish.PerformClick();
    }
    private void Finish()
    {
        if(!trust.Checked)return;
        try
        {
            var path=folder.Text.Trim().Trim('"');
            if(!Path.IsPathFullyQualified(path))throw new ArgumentException("Choose an absolute project folder.");
            path=WorkspaceGuard.NormalizeRoot(path);
            using var guard=new WorkspaceGuard(paths,config);
            guard.ValidateTrustableDirectory(path);
            if(WorkspaceGuard.IsEqualOrInside(path,Path.Combine(paths.SandboxDir,"ramca-candidates"))||
                WorkspaceGuard.IsEqualOrInside(Path.Combine(paths.SandboxDir,"ramca-candidates"),path))
                throw new ArgumentException("Choose an ordinary project, not the managed candidate area.");
            if(string.IsNullOrWhiteSpace(alias.Text)||alias.Text.Any(char.IsControl))throw new ArgumentException("Enter a valid workspace name.");
            if(!Directory.Exists(path))
            {
                if(!Dialogs.Confirm(this,"Create project folder?",path,"Create folder"))return;
                Directory.CreateDirectory(path);
                guard.ValidateTrustableDirectory(path);
            }
            config.AddTrustedWorkspace(path,alias.Text.Trim(),true);
            config.Autonomy.GitPushPolicy=push.Checked?"allow":"deny";
            config.DesktopTheme=new[]{"graphite","violet","mono","light"}[theme.SelectedIndex];
            config.Connection.Port=(int)port.Value;
            config.SetupCompleted=true;
            config.Save(paths);
            DialogResult=DialogResult.OK;Close();
        }
        catch(Exception ex){error.Text=ex.Message;}
    }
}
