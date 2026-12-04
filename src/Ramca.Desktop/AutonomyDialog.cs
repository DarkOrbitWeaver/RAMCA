using System.Text.Json;
using LocalIdeBridge.Core;
namespace Ramca.Desktop;

internal sealed class AutonomyDialog:Form
{
    internal readonly AutonomySettings Result;
    internal AutonomyDialog(AutonomySettings original)
    {
        Result=JsonSerializer.Deserialize<AutonomySettings>(JsonSerializer.Serialize(original,AppConfig.JsonOptions),AppConfig.JsonOptions)!;
        Text="Host autonomy";Size=new Size(640,620);MinimumSize=new Size(500,480);
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(65,-1,72,46);rows.Padding=new Padding(16);Controls.Add(rows);
        var h=Theme.Flow(true);h.Controls.Add(Theme.Label("Host autonomy",false,Theme.Heading));
        h.Controls.Add(Theme.Label("Owner ceiling for all transports",true));rows.Controls.Add(h,0,0);
        var scroll=Theme.Surface();scroll.AutoScroll=true;var stack=Theme.Flow(true);stack.Dock=DockStyle.Top;scroll.Controls.Add(stack);rows.Controls.Add(scroll,0,1);
        void Add(string label,bool value,Action<bool> set)
        {
            var check=new CheckBox{Text=label,Checked=value,AutoSize=false,Width=480,Height=32,ForeColor=Theme.Text,BackColor=Theme.Panel};
            check.CheckedChanged+=(_,_)=>set(check.Checked);stack.Controls.Add(check);
        }
        Add("Allow file writes",Result.AllowFileWrites,v=>Result.AllowFileWrites=v);
        Add("Allow file deletions",Result.AllowFileDeletes,v=>Result.AllowFileDeletes=v);
        Add("Allow commands",Result.AllowCommands,v=>Result.AllowCommands=v);
        Add("Allow shell scripts (trusted agents only)",Result.AllowShellScripts,v=>Result.AllowShellScripts=v);
        Add("Allow dependency installation",Result.AllowDependencyInstall,v=>Result.AllowDependencyInstall=v);
        Add("Allow Git commits",Result.AllowGitCommits,v=>Result.AllowGitCommits=v);
        Add("Allow Git pushes",Result.GitPushPolicy=="allow",v=>Result.GitPushPolicy=v?"allow":"deny");
        Add("Allow ordinary Git worktrees",Result.AllowGitWorktrees,v=>Result.AllowGitWorktrees=v);
        Add("Allow branch changes",Result.AllowGitBranchChanges,v=>Result.AllowGitBranchChanges=v);
        Add("Redirect child temporary files to portable home",Result.RedirectChildTempToPortable,v=>Result.RedirectChildTempToPortable=v);
        var note=Theme.Label("Changes affect new calls. Existing operations may finish. Repository and named-agent restrictions still apply. Trusted executable code is not isolated by these settings.",true);
        note.MaximumSize=new Size(570,0);rows.Controls.Add(note,0,2);
        var buttons=Theme.Flow();buttons.Dock=DockStyle.Fill;buttons.FlowDirection=FlowDirection.RightToLeft;
        var save=Theme.Button("Save policy",()=>{
            if(!Dialogs.Confirm(this,"Apply host policy?","The new owner ceiling applies to all clients. Review any broadened permissions before saving.","Apply"))return;
            DialogResult=DialogResult.OK;Close();
        },"check",true);
        var cancel=Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();});
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);rows.Controls.Add(buttons,0,3);CancelButton=cancel;
    }
}
