using LocalIdeBridge.Storage;
namespace Ramca.Desktop;

internal sealed class TaskManageDialog:Form
{
    private readonly ComboBox action=Theme.Combo(),assignee=Theme.Combo();
    private readonly NumericUpDown lease=new(){Minimum=1,Maximum=60,Value=15,BackColor=Theme.Raised,ForeColor=Theme.Text};
    private readonly TextBox evidence=Theme.Input(true),title=Theme.Input(),details=Theme.Input(true);
    internal string Action= "assign";
    internal string? Assignee= null;
    internal string? Evidence=>string.IsNullOrWhiteSpace(evidence.Text)?null:evidence.Text.Trim();
    internal int Lease=15;
    internal string TaskTitle=>title.Text.Trim();
    internal string TaskDetails=>details.Text.Trim();
    internal TaskManageDialog(BoardTask task,IReadOnlyList<BoardAgent> agents)
    {
        Text="Manage task";Size=new Size(650,690);MinimumSize=new Size(510,550);StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(47,26,34,26,34,26,34,26,36,26,95,26,-1,45);
        rows.Padding=new Padding(14);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Task · revision "+task.Revision,false,Theme.Heading),0,0);
        rows.Controls.Add(Theme.Label("Action",true),0,1);action.Dock=DockStyle.Fill;
        action.Items.AddRange(["assign","revise","reopen","complete","block"]);action.SelectedIndex=0;rows.Controls.Add(action,0,2);
        rows.Controls.Add(Theme.Label("Assignee",true),0,3);assignee.Dock=DockStyle.Fill;
        foreach(var agent in agents)assignee.Items.Add(new Recipient(agent.Id,agent.Name));
        if(assignee.Items.Count>0)assignee.SelectedIndex=0;
        rows.Controls.Add(assignee,0,4);rows.Controls.Add(Theme.Label("Lease (minutes)",true),0,5);
        lease.Dock=DockStyle.Left;rows.Controls.Add(lease,0,6);
        rows.Controls.Add(Theme.Label("Title",true),0,7);title.Text=task.Title;title.MaxLength=180;title.Dock=DockStyle.Fill;rows.Controls.Add(title,0,8);
        rows.Controls.Add(Theme.Label("Details",true),0,9);details.Text=task.Details;details.MaxLength=4000;details.Dock=DockStyle.Fill;rows.Controls.Add(details,0,10);
        rows.Controls.Add(Theme.Label("Evidence / reconciliation reason",true),0,11);evidence.Dock=DockStyle.Fill;evidence.MaxLength=2000;rows.Controls.Add(evidence,0,12);
        var buttons=Theme.Flow();buttons.Dock=DockStyle.Fill;buttons.FlowDirection=FlowDirection.RightToLeft;
        var save=Theme.Button("Apply revision",()=>{
            Action=action.SelectedItem?.ToString()??"assign";Assignee=(assignee.SelectedItem as Recipient)?.Id;Lease=(int)lease.Value;
            if(Action=="assign"&&(Assignee is null||task.OwnerId is not null&&Evidence is null)||
                Action is "complete" or "block"&&Evidence is null||
                Action=="revise"&&(TaskTitle.Length==0||TaskDetails.Length==0))
            {MessageBox.Show(this,"Provide the required assignee, reconciliation evidence or task content.","Task");return;}
            DialogResult=DialogResult.OK;Close();
        },"check",true);
        var cancel=Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();});
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);rows.Controls.Add(buttons,0,13);CancelButton=cancel;
        void Update(){var a=action.SelectedItem?.ToString();assignee.Enabled=lease.Enabled=a=="assign";title.ReadOnly=details.ReadOnly=a!="revise";}
        action.SelectedIndexChanged+=(_,_)=>Update();Update();
    }
}
