using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

internal sealed class PolicyDialog:Form
{
    private readonly List<(string Group,CheckBox Deny)> items=[];
    internal string[] Denied=>items.Where(x=>x.Deny.Checked).Select(x=>x.Group).ToArray();
    internal PolicyDialog(BoardAgent agent,AgentPolicy policy)
    {
        Text="Permissions · "+agent.Name;Size=new Size(650,640);MinimumSize=new Size(520,520);
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(65,-1,65,45);rows.Padding=new Padding(16);Controls.Add(rows);
        var head=Theme.Flow(true);head.Controls.Add(Theme.Label(agent.Name+" · "+agent.Role,false,Theme.Heading));
        head.Controls.Add(Theme.Label("Owner ceiling · revision "+policy.Revision,true));rows.Controls.Add(head,0,0);
        var scroll=Theme.Surface();scroll.AutoScroll=true;
        var stack=Theme.Flow(true);stack.Dock=DockStyle.Top;scroll.Controls.Add(stack);rows.Controls.Add(scroll,0,1);
        foreach(var group in AgentBoardStore.CapabilityGroups)
        {
            var row=Theme.Flow();
            var box=new CheckBox{Text="Restrict "+group.Replace('_',' '),AutoSize=false,Width=250,Height=32,
                ForeColor=Theme.Text,BackColor=Theme.Panel,Checked=policy.OwnerDenied.Contains(group)};
            row.Controls.Add(box);
            row.Controls.Add(Theme.Label(policy.DirectorDenied.Contains(group)?"Also restricted by Director":"Director allows",true,Theme.Small));
            stack.Controls.Add(row);items.Add((group,box));
        }
        var warning=Theme.Label("Restrictions apply to named tool calls. They cannot expand host permissions or sandbox trusted build code. Running operations may finish; use job cancellation where supported.",true);
        warning.MaximumSize=new Size(585,0);rows.Controls.Add(warning,0,2);
        var buttons=Theme.Flow();buttons.Dock=DockStyle.Fill;buttons.FlowDirection=FlowDirection.RightToLeft;
        var save=Theme.Button("Save restrictions",()=>{DialogResult=DialogResult.OK;Close();},"check",true);
        var cancel=Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();});
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);rows.Controls.Add(buttons,0,3);CancelButton=cancel;
    }
}
