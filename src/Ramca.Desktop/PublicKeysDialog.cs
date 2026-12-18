using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;

namespace Ramca.Desktop;

internal sealed class PublicKeysDialog : Form
{
    private readonly WorkbenchHost host;
    private readonly DataList<PublicInvitationInfo> list;
    private readonly Label status=Theme.Label("",true);
    private readonly RichTextBox detail=Theme.Reader();
    private readonly RamcaButton revoke,toggle;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    private bool busy,updating;
    private PublicInvitationInfo? displayed;

    internal PublicKeysDialog(WorkbenchHost host)
    {
        this.host=host;
        Text="Public access";Size=new Size(940,640);MinimumSize=new Size(720,500);
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;AutoScaleMode=AutoScaleMode.Dpi;
        Shown+=(_,_)=>{NativeAppearance.Apply(this);RefreshKeys();timer.Start();};
        var rows=Theme.Rows(68,36,-1,108,48);rows.Padding=new Padding(16);
        var header=Theme.Flow(true);
        header.Controls.Add(Theme.Label("Public invitation keys",false,Theme.Heading));
        header.Controls.Add(Theme.Label("Separate from the private ChatGPT tunnel and local owner access.",true));
        rows.Controls.Add(header,0,0);
        status.AutoSize=false;status.Dock=DockStyle.Fill;rows.Controls.Add(status,0,1);
        list=new DataList<PublicInvitationInfo>(x=>[
            x.EnrollmentCapacity > 0 ? $"Team enrollment ({x.EnrolledCount}/{x.EnrollmentCapacity})" : x.Username??(x.Collaborative?"Unclaimed agent":"Solo"),
            x.AuthorizedWorkspaces.Count > 1 ? $"{x.AuthorizedWorkspaces.Count} projects" : Path.GetFileName(x.Workspace),x.ExpiresUtc.ToLocalTime().ToString("g"),
            x.LastRequestUtc?.ToLocalTime().ToString("g")??"None"
        ],("Invitation / agent",190),("Project",170),("Expires",160),("Last request",160));
        list.EmptyText="No active public keys";list.EmptyHint="New invitations appear here. Revoked or expired keys cannot be used.";
        list.SelectedIndexChanged+=(_,_)=>{if(!updating)ShowSelection();};
        rows.Controls.Add(list,0,2);rows.Controls.Add(Theme.Wrap(detail),0,3);
        var actions=Theme.Flow();actions.Dock=DockStyle.Fill;
        toggle=Theme.Button("Turn public access off",()=>_=ToggleAsync(),"lock",ButtonKind.Danger);
        revoke=Theme.Button("Revoke selected",RevokeSelected,"close",ButtonKind.Warning);
        actions.Controls.Add(toggle);actions.Controls.Add(revoke);
        actions.Controls.Add(Theme.Button("Close",Close));
        rows.Controls.Add(actions,0,4);Controls.Add(rows);
        timer.Tick+=(_,_)=>RefreshKeys();
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;};
        FormClosed+=(_,_)=>timer.Dispose();
        RefreshKeys();
    }

    private void RefreshKeys()
    {
        if(IsDisposed)return;
        var keys=host.Universal.ListActiveInvitations();
        updating=true;
        try{list.SetRows(keys,x=>x.Id);if(list.Current is null&&keys.Length>0)list.SelectedIndices.Add(0);}
        finally{updating=false;}
        var enabled=host.Universal.PublicEnabled;
        status.Text=enabled?$"Public invitations enabled · {keys.Length} active keys (not a live connection count)":"Public access OFF · new invitations blocked";
        status.ForeColor=enabled&&keys.Length>0?Theme.WarningText:Theme.Text;
        var label=enabled?"Turn public access off":"Enable public invitations";
        if(toggle.Text!=label){toggle.Text=label;toggle.Kind=enabled?ButtonKind.Danger:ButtonKind.Secondary;toggle.Invalidate();}
        toggle.BlockedReason=busy?"Updating access…":null;
        ShowSelection();
    }

    private void ShowSelection()
    {
        var item=list.Current;
        revoke.BlockedReason=busy?"Updating access…":item is null?"Select an active key first.":null;
        if(displayed==item&&detail.Text.Length>0)return;
        displayed=item;
        detail.Text=item is null?"Keys are never displayed or recovered here. Turning access off revokes all keys; enabling it does not restore them.":
            $"Invitation ID: {item.Id}\n{(item.EnrollmentCapacity>0?$"Team seats: {item.EnrolledCount}/{item.EnrollmentCapacity} · revoking this key revokes its issued agents.\n":item.EnrollmentParentId is not null?$"Enrollment: {item.EnrollmentParentId}\n":"")}Authorized projects: {string.Join(", ", item.AuthorizedWorkspaces)}\nMode: {(item.Collaborative?"Team · "+item.RoomName:"Solo")}   |   Created: {item.CreatedUtc.ToLocalTime():g}\nLast request includes invitation verification; it does not prove an AI chat is active.";
    }

    private void RevokeSelected()
    {
        if(busy||list.Current is not {} item)return;
        if(!Dialogs.Confirm(this,"Revoke this invitation?",item.EnrollmentCapacity>0?"This team invitation and all keys issued through it will stop working. Durable agent identities, tasks and candidates remain.":"This key will stop working. Other invitations and the private tunnel remain unaffected.","Revoke key",Tone.Danger))return;
        host.Universal.RevokeInvitation(item.Id);
        RefreshKeys();
    }

    private async Task ToggleAsync()
    {
        if(busy)return;
        busy=true;RefreshKeys();
        try{await host.Universal.SetPublicEnabledAsync(!host.Universal.PublicEnabled);}
        catch(Exception ex){MessageBox.Show(this,host.Credentials.Redact(ex.Message),"Public access");}
        finally{busy=false;RefreshKeys();}
    }
}
