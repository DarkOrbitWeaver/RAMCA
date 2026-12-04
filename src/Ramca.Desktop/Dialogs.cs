using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Execution;

namespace Ramca.Desktop;

internal static class Dialogs
{
    internal static Form Window(string title,Size size)
        =>new(){Text=title,Size=size,MinimumSize=new Size(420,260),StartPosition=FormStartPosition.CenterParent,
            BackColor=Theme.Base,ForeColor=Theme.Text,Font=Theme.Body,AutoScaleMode=AutoScaleMode.Dpi,
            ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false};
    internal static bool Confirm(IWin32Window owner,string title,string message,string accept)
    {
        using var f=Window(title,new Size(620,400));
        var rows=Theme.Rows(48,-1,48);rows.Padding=new Padding(16);f.Controls.Add(rows);
        rows.Controls.Add(Theme.Label(title,false,Theme.Heading),0,0);
        var text=Theme.Reader();text.Text=message;rows.Controls.Add(Theme.Wrap(text),0,1);
        var buttons=Theme.Flow();buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Dock=DockStyle.Fill;
        var yes=Theme.Button(accept,()=>{f.DialogResult=DialogResult.OK;f.Close();},"check",true);
        var no=Theme.Button("Cancel",()=>{f.DialogResult=DialogResult.Cancel;f.Close();},"close");
        buttons.Controls.Add(yes);buttons.Controls.Add(no);rows.Controls.Add(buttons,0,2);f.CancelButton=no;
        return f.ShowDialog(owner)==DialogResult.OK;
    }
    internal static string? Ask(IWin32Window owner,string title,string label,string initial,int max,bool multiline=false)
        =>Fields(owner,title,(label,initial,max,multiline))?.FirstOrDefault();
    internal static string[]? Fields(IWin32Window owner,string title,params (string Label,string Initial,int Max,bool Multi)[] fields)
    {
        using var f=Window(title,new Size(620,Math.Min(760,150+fields.Sum(x=>x.Multi?160:70))));
        var stack=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,Padding=new Padding(16),AutoScroll=true,RowCount=fields.Length*2+2};
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));stack.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        stack.Controls.Add(Theme.Label(title,false,Theme.Heading),0,0);
        var inputs=new List<TextBox>();int row=1;
        foreach(var field in fields)
        {
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,27));stack.Controls.Add(Theme.Label(field.Label,true),0,row++);
            var input=Theme.Input(field.Multi);input.Text=field.Initial;input.MaxLength=field.Max;input.Dock=DockStyle.Fill;
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,field.Multi?112:35));stack.Controls.Add(input,0,row++);inputs.Add(input);
        }
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        var actions=Theme.Flow();actions.Dock=DockStyle.Fill;actions.FlowDirection=FlowDirection.RightToLeft;
        var save=Theme.Button("Save",()=>{f.DialogResult=DialogResult.OK;f.Close();},"check",true);
        var cancel=Theme.Button("Cancel",()=>{f.DialogResult=DialogResult.Cancel;f.Close();},"close");
        actions.Controls.Add(save);actions.Controls.Add(cancel);stack.Controls.Add(actions,0,row);
        f.Controls.Add(stack);f.CancelButton=cancel;f.AcceptButton=save;
        return f.ShowDialog(owner)==DialogResult.OK?inputs.Select(x=>x.Text.Trim()).ToArray():null;
    }
}

internal sealed class PinsDialog:Form
{
    private readonly WorkbenchHost host;private readonly BoardRoom room;
    private readonly DataList<BoardPin> list=new(p=>[p.Key,p.Title,p.Revision.ToString()],("Key",110),("Title",270),("Rev",55));
    private readonly RichTextBox detail=Theme.Reader();
    internal PinsDialog(WorkbenchHost host,BoardRoom room)
    {
        this.host=host;this.room=room;
        Text="Pinned decisions · "+room.Name;Size=new Size(940,570);StartPosition=FormStartPosition.CenterParent;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;
        var rows=Theme.Rows(46,-1,48);rows.Padding=new Padding(12);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Pinned decisions",false,Theme.Heading),0,0);
        var split=Theme.Split(first:420);split.Panel1.Controls.Add(list);split.Panel2.Controls.Add(Theme.Wrap(detail));rows.Controls.Add(split,0,1);
        var actions=Theme.Flow();actions.Controls.Add(Theme.Button("New pin",()=>Edit(null),"plus",true));
        actions.Controls.Add(Theme.Button("Edit",()=>{if(list.Current is {} p)Edit(p);},"changes"));
        actions.Controls.Add(Theme.Button("Remove",Remove,"close"));rows.Controls.Add(actions,0,2);
        list.SelectedIndexChanged+=(_,_)=>detail.Text=list.Current is {} p?$"{p.Title}\n\n{p.Body}\n\nRevision {p.Revision}":"No pin selected";
        Reload();
    }
    private void Reload()=>list.SetRows(host.Board.ListPins(room,100),p=>p.Id);
    private void Edit(BoardPin? p)
    {
        var values=Dialogs.Fields(this,"Save pinned decision",("Key",p?.Key??"",64,false),("Title",p?.Title??"",120,false),("Content",p?.Body??"",4000,true));
        if(values is null)return;
        try{host.Board.SaveSupervisorPin(room,values[0],values[1],values[2]);Reload();}
        catch(Exception ex){MessageBox.Show(this,host.Credentials.Redact(ex.Message),"Pin not saved");}
    }
    private void Remove()
    {
        if(list.Current is not {} p||!Dialogs.Confirm(this,"Remove pinned decision?",p.Title,"Remove"))return;
        try{host.Board.DeleteSupervisorPin(room,p.Key);Reload();}catch(Exception ex){MessageBox.Show(this,host.Credentials.Redact(ex.Message),"Pin not removed");}
    }
}

internal sealed class ConnectionDialog:Form
{
    private readonly WorkbenchHost host;private readonly string? workspace;private readonly string roomName;
    private readonly Label state=Theme.Label("Choose a connection type.",true);
    private readonly FlowLayoutPanel actions=Theme.Flow(true);
    private readonly CancellationTokenSource cancel=new();
    private bool busy,closing;
    internal ConnectionDialog(Form owner,WorkbenchHost host,string? workspace,string roomName="Engineering")
    {
        this.host=host;this.workspace=workspace;this.roomName=roomName;
        Text="Connect an agent";Size=new Size(720,560);MinimumSize=new Size(560,480);StartPosition=FormStartPosition.CenterParent;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;
        var rows=Theme.Rows(46,68,-1,55);rows.Padding=new Padding(18);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Connect an agent",false,Theme.Heading),0,0);
        var intro=Theme.Label("Workspace: "+(workspace??"No workspace selected")+"\nOne-click HTTPS invitations contain temporary credentials. Share them privately.",true);intro.MaximumSize=new Size(630,0);
        rows.Controls.Add(intro,0,1);
        var scroll=Theme.Surface();scroll.AutoScroll=true;actions.Dock=DockStyle.Top;scroll.Controls.Add(actions);rows.Controls.Add(scroll,0,2);
        Add("Collaborative invitation","Named identity · shared board · versioned edits · private candidates",()=>Share(true),true,workspace is not null);
        Add("Solo invitation","Direct authorized workspace tools without named collaboration",()=>Share(false),false,workspace is not null);
        Add("Local MCP / HTTP instructions","Secret-free configuration and tool discovery instructions",()=>CopyLocal(),false,true);
        Add("Copy permanent owner key","Privileged credential for trusted local clients only",()=>CopyOwnerKey(),false,true);
                Add("Private ChatGPT tunnel","Configure or start the optional OpenAI tunnel",()=>StartPrivate(),false,true);
        Add("Copy local endpoint","Copy the actual bound MCP endpoint",()=>CopyEndpoint(),false,true);
        Add("Rotate owner key","Invalidate existing keys and restart the configured private tunnel",()=>RotateOwnerKey(),false,true);
        Add("Disable private tunnel","Stop and forget its local runtime configuration",()=>DisablePrivate(),false,true);
        Add("Revoke all public invitations","Stop universal access without closing the private ChatGPT tunnel",()=>Revoke(),false,true);
        var footer=Theme.Flow();footer.Controls.Add(state);rows.Controls.Add(footer,0,3);
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;closing=true;cancel.Cancel();state.Text="Cancelling setup…";}};
    }
    private void Add(string title,string description,Action action,bool primary,bool enabled)
    {
        var b=Theme.Button(title,action,"connect",primary);b.Enabled=enabled;b.AutoSize=false;b.Width=620;b.Height=35;
        actions.Controls.Add(b);var l=Theme.Label(description,true,Theme.Small);l.Margin=new Padding(5,0,0,10);actions.Controls.Add(l);
    }
    private async void Share(bool collaborative)
    {
        if(workspace is null||busy)return;
        await Run(async()=>{
            state.Text="Preparing and verifying public HTTPS endpoint…";
            var connection=await host.Universal.ShareAsync(workspace,cancel.Token,collaborative,roomName);
            try{cancel.Token.ThrowIfCancellationRequested();Clipboard.SetText(connection.Instructions);}
            catch{connection.Access.Revoke();throw;}
            state.Text="Copied verified invitation. Paste into the AI chat.";
        });
    }
    private void CopyLocal(){try{Clipboard.SetText(host.Instructions.BuildAgentInstructions());state.Text="Copied secret-free connection instructions.";}catch(Exception ex){state.Text=ex.Message;}}
    private void CopyOwnerKey()
    {
        if(!Dialogs.Confirm(this,"Copy privileged owner key?","This is the permanent RAMCA credential. It can authorize powerful operations and must never be shared with an untrusted agent.","Copy key"))return;
        try{Clipboard.SetText(host.Credentials.GetSecretForExplicitCopy());state.Text="Owner key copied privately.";}catch(Exception ex){state.Text=ex.Message;}
    }
    private void CopyEndpoint()
    {
        try{Clipboard.SetText(host.BoundLocalUrl.TrimEnd('/')+"/mcp");state.Text="Local MCP endpoint copied.";}
        catch(Exception ex){state.Text=host.Credentials.Redact(ex.Message);}
    }
    private async void RotateOwnerKey()
    {
        if(busy||!Dialogs.Confirm(this,"Rotate owner key?","This invalidates old owner credentials and revokes all public invitations. Existing commands may finish. Reconnect clients with the new key.","Rotate key"))return;
        await Run(async()=>{
            await host.Universal.StopSharingAsync();
            await Task.Run(()=>{host.Tunnel.Stop();host.Credentials.Rotate();});
            state.Text="Owner key rotated. Old credentials are invalid.";
            if(ChatGptTunnelSetup.IsConfigured(host.Paths))
            {
                if(await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token))state.Text="Key rotated; private tunnel started again.";
                else state.Text="Key rotated; private tunnel needs reconnecting.";
            }
        });
    }
    private async void DisablePrivate()
    {
        if(busy||!ChatGptTunnelSetup.IsConfigured(host.Paths)||!Dialogs.Confirm(this,"Disable private tunnel?","Stops the configured private tunnel and removes its saved runtime key. Public invitations are unaffected.","Disable"))return;
        await Run(async()=>{await Task.Run(()=>{host.Tunnel.Stop();ChatGptTunnelSetup.Disable(host.Paths);});state.Text="Private tunnel configuration removed.";});
    }
    private async void StartPrivate()
    {
        if(busy)return;
        if(!ChatGptTunnelSetup.IsConfigured(host.Paths))
        {
            using var dialog=new PrivateTunnelDialog();
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            var id=dialog.TunnelId;var key=dialog.RuntimeKey;dialog.ClearKey();
            await Run(async()=>{
                state.Text="Installing verified client and saving private configuration…";
                await ChatGptTunnelSetup.ConfigureAsync(host.Paths,id,key,cancel.Token);
                bool started=await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token);
                state.Text=started?"Private tunnel process started. Select the tunnel in ChatGPT.":"Configuration saved; tunnel could not start.";
            });
            return;
        }
        await Run(async()=>{
            bool ok=await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token);
            state.Text=ok?"Configured private tunnel process started.":"Private tunnel is not configured or could not start.";
        });
    }
    private async void Revoke()
    {
        if(!Dialogs.Confirm(this,"Revoke universal access?","All public invitation keys will become invalid. Saved work remains.","Revoke"))return;
        await Run(async()=>{await host.Universal.StopSharingAsync();state.Text="Public access revoked.";});
    }
    private async Task Run(Func<Task> action)
    {
        if(busy)return;busy=true;actions.Enabled=false;UseWaitCursor=true;
        try{await action();}catch(OperationCanceledException){state.Text="Cancelled.";}
        catch(Exception ex){state.Text=host.Credentials.Redact(ex.Message);}
        finally{busy=false;actions.Enabled=true;UseWaitCursor=false;if(closing)Close();}
    }
    protected override void Dispose(bool disposing){if(disposing)cancel.Dispose();base.Dispose(disposing);}
}
