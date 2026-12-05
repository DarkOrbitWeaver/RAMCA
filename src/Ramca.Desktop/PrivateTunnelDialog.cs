namespace Ramca.Desktop;

internal sealed class PrivateTunnelDialog:Form
{
    private readonly TextBox id=Theme.Input(),key=Theme.Input();
    internal string TunnelId=>id.Text.Trim();
    internal string RuntimeKey=>key.Text.Trim();
    internal void ClearKey()=>key.Clear();
    internal PrivateTunnelDialog(string? existingId=null)
    {
        Text="Private ChatGPT connection";Size=new Size(630,430);StartPosition=FormStartPosition.CenterParent;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(48,82,26,36,26,36,-1,45);rows.Padding=new Padding(16);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Configure private tunnel",false,Theme.Heading),0,0);
        var note=Theme.Label("1. Create a tunnel in OpenAI Platform → Tunnels. 2. Create a restricted runtime key for it. 3. Paste both below. Then select the tunnel in ChatGPT.",true);
        note.MaximumSize=new Size(565,0);rows.Controls.Add(note,0,1);
        rows.Controls.Add(Theme.Label("Tunnel ID",true),0,2);id.Dock=DockStyle.Fill;id.MaxLength=100;id.Text=existingId??"";rows.Controls.Add(id,0,3);
        rows.Controls.Add(Theme.Label("Runtime API key (hidden)",true),0,4);
        key.UseSystemPasswordChar=true;key.MaxLength=1024;key.Dock=DockStyle.Fill;rows.Controls.Add(key,0,5);
        var info=Theme.Label("The key is saved locally with restricted Windows permissions, never in copied instructions.",true);info.MaximumSize=new Size(565,0);rows.Controls.Add(info,0,6);
        var buttons=Theme.Flow();buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Dock=DockStyle.Fill;
        var save=Theme.Button("Save and connect",()=>{
            if(!LocalIdeBridge.Execution.ChatGptTunnelSetup.IsValidTunnelId(TunnelId)||!RuntimeKey.StartsWith("sk-")||RuntimeKey.Length<25||RuntimeKey.Any(char.IsWhiteSpace))
            {MessageBox.Show(this,"Check the tunnel ID and runtime key format.","Private tunnel");return;}
            DialogResult=DialogResult.OK;Close();
        },"connect",true);
        var cancel=Theme.Button("Cancel",()=>{ClearKey();DialogResult=DialogResult.Cancel;Close();});
        buttons.Controls.Add(save);buttons.Controls.Add(cancel);rows.Controls.Add(buttons,0,7);CancelButton=cancel;
    }
}
