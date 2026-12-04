using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

/// <summary>Task revision dialog. Opens on the chosen action and shows only the fields that action needs.</summary>
internal sealed class TaskManageDialog:Form
{
    private readonly ComboBox assignee=Theme.Combo();
    private readonly NumericUpDown lease=new(){Minimum=1,Maximum=60,Value=15,BackColor=Theme.Raised,ForeColor=Theme.Text,Width=80};
    private readonly TextBox evidence=Theme.Input(true),title=Theme.Input(),details=Theme.Input(true);
    private readonly Dictionary<string,RamcaButton> actionButtons=new();
    private readonly Panel assignGroup,titleGroup,detailsGroup,evidenceGroup;
    private readonly Label heading=Theme.Label("",false,Theme.Heading),evidenceLabel;
    private readonly RamcaButton save;
    private readonly StackPanel stack=new(){BackColor=Theme.Base};
    private readonly BoardTask task;
    internal string Action="assign";
    internal string? Assignee;
    internal string? Evidence=>string.IsNullOrWhiteSpace(evidence.Text)?null:evidence.Text.Trim();
    internal int Lease=15;
    internal string TaskTitle=>title.Text.Trim();
    internal string TaskDetails=>details.Text.Trim();
    private static readonly (string Id,string Label,string Icon)[] Actions=[("assign","Assign","user"),("complete","Complete","check"),("block","Block","warning"),("reopen","Reopen","refresh"),("revise","Edit","file-edit")];
    internal TaskManageDialog(BoardTask task,IReadOnlyList<BoardAgent> agents,string initialAction="assign")
    {
        this.task=task;
        Text="Manage task";Size=new Size(700,720);MinimumSize=new Size(560,560);StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(72,48,-1,56);rows.Padding=new Padding(18,12,18,12);Controls.Add(rows);
        var head=Theme.Flow(true);head.Controls.Add(heading);
        var sub=Theme.Label(task.Title+"  ·  revision "+task.Revision+"  ·  "+Fmt.TaskStatus(task.Status).Label,true,Theme.Small);sub.MaximumSize=new Size(Theme.Dpi(640),0);head.Controls.Add(sub);
        rows.Controls.Add(head,0,0);
        var tabs=Theme.Flow();
        foreach(var a in Actions){var id=a.Id;var b=Theme.Button(a.Label,()=>UseAction(id),a.Icon,ButtonKind.Ghost);actionButtons[id]=b;tabs.Controls.Add(b);}
        rows.Controls.Add(tabs,0,1);
        foreach(var agent in agents)assignee.Items.Add(new Recipient(agent.Id,agent.Name+"  ·  "+Fmt.Role(agent.Role)));
        if(assignee.Items.Count>0)assignee.SelectedIndex=Math.Max(0,agents.ToList().FindIndex(a=>a.Id==task.OwnerId));
        var assignRow=Theme.Cols(-1,Theme.Auto,Theme.Auto);assignRow.BackColor=Theme.Base;assignee.Dock=DockStyle.Fill;assignee.Margin=new Padding(0,0,10,0);
        var leaseLabel=Theme.Label("Lease (minutes)",true);leaseLabel.Margin=new Padding(0,5,6,0);
        assignRow.Controls.Add(assignee,0,0);assignRow.Controls.Add(leaseLabel,1,0);assignRow.Controls.Add(lease,2,0);
        assignGroup=Group("Assignee  *",assignRow,64,out _);
        title.Text=task.Title;title.MaxLength=180;titleGroup=Group("Title  *",title,66,out _);
        details.Text=task.Details;details.MaxLength=4000;details.AcceptsReturn=true;detailsGroup=Group("Details  *",details,180,out _);
        evidence.MaxLength=2000;evidence.AcceptsReturn=true;evidenceGroup=Group("Evidence",evidence,170,out evidenceLabel);
        stack.Controls.Add(assignGroup);stack.Controls.Add(titleGroup);stack.Controls.Add(detailsGroup);stack.Controls.Add(evidenceGroup);
        rows.Controls.Add(stack,0,2);
        var buttons=Theme.Flow();buttons.Dock=DockStyle.Fill;buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Padding=new Padding(0,12,0,0);
        save=Theme.Button("Apply",Apply,"check",ButtonKind.Primary);
        var cancel=Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();},"",ButtonKind.Ghost);
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);rows.Controls.Add(buttons,0,3);CancelButton=cancel;
        assignee.SelectedIndexChanged+=(_,_)=>Revalidate();
        foreach(var box in new[]{evidence,title,details})box.TextChanged+=(_,_)=>Revalidate();
        UseAction(Actions.Any(a=>a.Id==initialAction)?initialAction:"assign");
    }
    private static Panel Group(string label,Control control,int height,out Label caption)
    {
        var p=new BufferedPanel{Height=Theme.Dpi(height),BackColor=Theme.Base,Margin=new Padding(0,0,0,8)};
        caption=Theme.Label(label,true);caption.Dock=DockStyle.Top;caption.AutoSize=false;caption.Height=Theme.Dpi(24);
        control.Dock=DockStyle.Fill;p.Controls.Add(control);p.Controls.Add(caption);
        return p;
    }
    private void UseAction(string id)
    {
        Action=id;
        foreach(var (k,b) in actionButtons){b.Selected=k==id;b.Invalidate();}
        assignGroup.Visible=id=="assign";
        titleGroup.Visible=detailsGroup.Visible=id=="revise";
        evidenceGroup.Visible=id!="revise";
        evidenceLabel.Text=id switch
        {
            "complete"=>"Evidence  *   — what was done and how it was verified",
            "block"=>"Reason  *   — what is blocking progress",
            "assign"=>task.OwnerId is not null?"Reconciliation reason  *   — required when reassigning":"Note (optional)",
            _=>"Note (optional)"
        };
        heading.Text=id switch{"assign"=>"Assign task","complete"=>"Complete task","block"=>"Block task","reopen"=>"Reopen task",_=>"Edit task"};
        save.Text=id switch{"assign"=>"Assign","complete"=>"Mark done","block"=>"Mark blocked","reopen"=>"Reopen",_=>"Save changes"};
        save.Kind=id switch{"complete"=>ButtonKind.Success,"block"=>ButtonKind.Danger,_=>ButtonKind.Primary};
        save.Invalidate();Revalidate();stack.Fit();
    }
    private void Revalidate()
    {
        var who=(assignee.SelectedItem as Recipient)?.Id;
        save.BlockedReason=Action switch
        {
            "assign" when who is null=>"Choose an assignee (agents appear after they join the room).",
            "assign" when task.OwnerId is not null&&Evidence is null=>"Explain why the task is being reassigned.",
            "complete" when Evidence is null=>"Describe the evidence first.",
            "block" when Evidence is null=>"Describe the blocker first.",
            "revise" when TaskTitle.Length==0||TaskDetails.Length==0=>"Title and details are required.",
            _=>null
        };
    }
    private void Apply()
    {
        Assignee=(assignee.SelectedItem as Recipient)?.Id;Lease=(int)lease.Value;
        DialogResult=DialogResult.OK;Close();
    }
}
