using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Execution;

namespace Ramca.Desktop;

internal static class Dialogs
{
    internal static Form Window(string title,Size size)
    {
        var f=new Form{Text=title,Size=size,MinimumSize=new Size(420,260),StartPosition=FormStartPosition.CenterParent,
            BackColor=Theme.Base,ForeColor=Theme.Text,Font=Theme.Body,AutoScaleMode=AutoScaleMode.Dpi,
            ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false,KeyPreview=true};
        f.Shown+=(_,_)=>NativeAppearance.Apply(f);
        return f;
    }
    /// <summary>Confirmation with an intent icon. Danger confirmations never accept on Enter.</summary>
    internal static bool Confirm(IWin32Window owner,string title,string message,string accept,Tone tone=Tone.Accent)
    {
        using var f=Window(title,new Size(600,Math.Clamp(250+message.Length/3,300,580)));
        var rows=Theme.Rows(58,-1,56);rows.Padding=new Padding(18,14,18,12);f.Controls.Add(rows);
        var head=Theme.Flow();head.Controls.Add(new IconView(tone==Tone.Danger?"warning":tone==Tone.Warning?"shield":"info",tone,32));
        var heading=Theme.Label(title,false,Theme.Heading);heading.Margin=new Padding(0,3,0,0);head.Controls.Add(heading);
        rows.Controls.Add(head,0,0);
        var text=Theme.Reader();text.Text=message;rows.Controls.Add(Theme.Wrap(text,12),0,1);
        var buttons=Theme.Flow();buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Dock=DockStyle.Fill;buttons.Padding=new Padding(0,12,0,0);
        var kind=tone switch{Tone.Danger=>ButtonKind.Danger,Tone.Warning=>ButtonKind.Warning,Tone.Success=>ButtonKind.Success,_=>ButtonKind.Primary};
        var yes=Theme.Button(accept,()=>{f.DialogResult=DialogResult.OK;f.Close();},tone==Tone.Danger?"close":"check",kind);
        var no=Theme.Button("Cancel",()=>{f.DialogResult=DialogResult.Cancel;f.Close();},"",ButtonKind.Ghost,"Close without changing anything (Esc)");
        buttons.Controls.Add(yes);buttons.Controls.Add(no);rows.Controls.Add(buttons,0,2);
        f.CancelButton=no;
        if(tone==Tone.Danger)f.Shown+=(_,_)=>no.Focus();else f.AcceptButton=yes;
        return f.ShowDialog(owner)==DialogResult.OK;
    }
    internal static string? Ask(IWin32Window owner,string title,string label,string initial,int max,bool multiline=false,bool allowEmpty=false)
        =>FieldsCore(owner,title,!allowEmpty,[(label,initial,max,multiline)])?.FirstOrDefault();
    internal static string[]? Fields(IWin32Window owner,string title,params (string Label,string Initial,int Max,bool Multi)[] fields)=>FieldsCore(owner,title,true,fields);
    /// <summary>Form dialog. Required fields are marked and Save explains what is missing.</summary>
    private static string[]? FieldsCore(IWin32Window owner,string title,bool required,(string Label,string Initial,int Max,bool Multi)[] fields)
    {
        using var f=Window(title,new Size(620,Math.Min(800,176+fields.Sum(x=>x.Multi?178:76))));
        var stack=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,Padding=new Padding(18,14,18,12),AutoScroll=true,RowCount=fields.Length*2+2};
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));stack.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
        stack.Controls.Add(Theme.Label(title,false,Theme.Heading),0,0);
        var inputs=new List<(TextBox Box,string Label,bool Required)>();int row=1;
        foreach(var field in fields)
        {
            bool need=required&&!field.Label.Contains("optional",StringComparison.OrdinalIgnoreCase);
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
            stack.Controls.Add(Theme.Label(field.Label+(need?"  *":""),true),0,row++);
            var input=Theme.Input(field.Multi);input.Text=field.Initial;input.MaxLength=field.Max;input.Dock=DockStyle.Fill;input.AcceptsReturn=field.Multi;
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute,field.Multi?132:36));stack.Controls.Add(input,0,row++);inputs.Add((input,field.Label,need));
        }
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
        var actions=Theme.Flow();actions.Dock=DockStyle.Fill;actions.FlowDirection=FlowDirection.RightToLeft;actions.Padding=new Padding(0,12,0,0);
        var save=Theme.Button("Save",()=>{f.DialogResult=DialogResult.OK;f.Close();},"check",ButtonKind.Primary,"Save (Enter)");
        var cancel=Theme.Button("Cancel",()=>{f.DialogResult=DialogResult.Cancel;f.Close();},"",ButtonKind.Ghost,"Close without saving (Esc)");
        actions.Controls.Add(save);actions.Controls.Add(cancel);stack.Controls.Add(actions,0,row);
        void Validate()
        {
            var missing=inputs.FirstOrDefault(x=>x.Required&&string.IsNullOrWhiteSpace(x.Box.Text));
            save.BlockedReason=missing.Box is null?null:"Enter "+missing.Label.ToLowerInvariant().TrimEnd(':')+" first.";
        }
        foreach(var i in inputs)i.Box.TextChanged+=(_,_)=>Validate();
        Validate();
        f.Controls.Add(stack);f.CancelButton=cancel;f.AcceptButton=save;
        return f.ShowDialog(owner)==DialogResult.OK?inputs.Select(x=>x.Box.Text.Trim()).ToArray():null;
    }
    /// <summary>Pick one of a few clearly described options (e.g. role presets).</summary>
    internal static string? Choose(IWin32Window owner,string title,string prompt,(string Value,string Label,string Description)[] options,string? current)
    {
        using var f=Window(title,new Size(600,220+options.Length*58));
        var rows=Theme.Rows(46,32,-1,56);rows.Padding=new Padding(18,14,18,12);f.Controls.Add(rows);
        rows.Controls.Add(Theme.Label(title,false,Theme.Heading),0,0);
        rows.Controls.Add(Theme.Label(prompt,true,Theme.Small),0,1);
        var stack=new StackPanel{BackColor=Theme.Base};
        string? chosen=current;var buttons=new List<(RamcaButton Button,string Value)>();
        RamcaButton? apply=null;
        void Refresh()
        {
            foreach(var (b,v) in buttons){b.Selected=v==chosen;b.Invalidate();}
            if(apply is not null)apply.BlockedReason=chosen is null||chosen==current?"Choose a different option first.":null;
        }
        foreach(var o in options)
        {
            var value=o.Value;
            var b=Theme.Button(o.Label+"   —   "+o.Description,()=>{chosen=value;Refresh();},value==current?"check":"",ButtonKind.Secondary,o.Description);
            b.AutoSize=false;b.Height=46;b.Margin=new Padding(0,0,0,8);buttons.Add((b,value));stack.Controls.Add(b);
        }
        rows.Controls.Add(stack,0,2);
        var actions=Theme.Flow();actions.Dock=DockStyle.Fill;actions.FlowDirection=FlowDirection.RightToLeft;actions.Padding=new Padding(0,12,0,0);
        apply=Theme.Button("Apply",()=>{f.DialogResult=DialogResult.OK;f.Close();},"check",ButtonKind.Primary);
        var cancel=Theme.Button("Cancel",()=>{f.DialogResult=DialogResult.Cancel;f.Close();},"",ButtonKind.Ghost);
        actions.Controls.Add(apply);actions.Controls.Add(cancel);rows.Controls.Add(actions,0,3);
        f.CancelButton=cancel;Refresh();
        return f.ShowDialog(owner)==DialogResult.OK?chosen:null;
    }
}

internal sealed class PinsDialog:Form
{
    private readonly WorkbenchHost host;private readonly BoardRoom room;
    private readonly DataList<BoardPin> list=new(p=>[p.Key,p.Title,"rev "+p.Revision,Fmt.Ago(p.UpdatedAt)],("Key",110),("Title",250),("Revision",70),("Updated",90));
    private readonly RichTextBox detail=Theme.Reader();
    private readonly RamcaButton edit,remove;
    internal PinsDialog(WorkbenchHost host,BoardRoom room)
    {
        this.host=host;this.room=room;
        Text="Pinned decisions · "+room.Name;Size=new Size(980,600);MinimumSize=new Size(720,440);StartPosition=FormStartPosition.CenterParent;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;KeyPreview=true;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(60,-1,56);rows.Padding=new Padding(16,12,16,12);Controls.Add(rows);
        var head=Theme.Flow();head.Controls.Add(new IconView("pin",Tone.Accent,32));
        var titles=Theme.Flow(true);titles.Controls.Add(Theme.Label("Pinned decisions",false,Theme.Heading));
        titles.Controls.Add(Theme.Label("Rules and decisions every agent in "+room.Name+" reads before working.",true,Theme.Small));head.Controls.Add(titles);
        rows.Controls.Add(head,0,0);
        list.Style=(p,col)=>col switch{0=>new CellStyle(Icon:"pin",IconTone:Tone.Accent,Bold:true),1=>default,_=>new CellStyle(Tone:Tone.Muted)};
        list.EmptyText="No pins yet";list.EmptyHint="Pin decisions, conventions and rules so every agent follows them.";
        var split=Theme.Split(first:520);split.Panel1.Controls.Add(Theme.Wrap(list,6));split.Panel2.Controls.Add(Theme.Wrap(detail));rows.Controls.Add(split,0,1);
        var actions=Theme.Flow();actions.Padding=new Padding(0,12,0,0);
        edit=Theme.Button("Edit",()=>{if(list.Current is {} p)Edit(p);},"file-edit",ButtonKind.Secondary,"Edit the selected pin (double-click)");
        remove=Theme.Button("Remove",Remove,"trash",ButtonKind.Danger,"Remove the selected pin (Delete)");
        actions.Controls.Add(Theme.Button("New pin",()=>Edit(null),"plus",ButtonKind.Primary,"Pin a new decision or rule"));
        actions.Controls.Add(edit);actions.Controls.Add(remove);actions.Controls.Add(Theme.Button("Close",Close,"",ButtonKind.Ghost));
        rows.Controls.Add(actions,0,2);
        list.SelectedIndexChanged+=(_,_)=>ShowPin();
        list.ItemActivate+=(_,_)=>{if(list.Current is {} p)Edit(p);};
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Delete&&list.Focused){e.Handled=true;Remove();}};
        Reload();
    }
    private void ShowPin()
    {
        var p=list.Current;
        edit.BlockedReason=remove.BlockedReason=p is null?"Select a pin first.":null;
        if(p is null)RichWriter.Show(detail,"none",x=>x.Title("No pin selected").Note("Select a pin to read it, or create a new one."));
        else RichWriter.Show(detail,p.Id+p.Revision,x=>x.Title(p.Title).Subtitle(p.Key+"  ·  revision "+p.Revision+"  ·  updated "+Fmt.Ago(p.UpdatedAt)).Gap().Line(p.Body));
    }
    private void Reload(){list.SetRows(host.Board.ListPins(room,100).ToArray(),p=>p.Id);ShowPin();}
    private void Edit(BoardPin? p)
    {
        var values=Dialogs.Fields(this,p is null?"New pinned decision":"Edit pinned decision",("Key",p?.Key??"",64,false),("Title",p?.Title??"",120,false),("Content",p?.Body??"",4000,true));
        if(values is null)return;
        try{host.Board.SaveSupervisorPin(room,values[0],values[1],values[2]);Reload();}
        catch(Exception ex){MessageBox.Show(this,host.Credentials.Redact(ex.Message),"Pin not saved");}
    }
    private void Remove()
    {
        if(list.Current is not {} p||!Dialogs.Confirm(this,"Remove pinned decision?",p.Title+"\n\nAgents will no longer see this pin.","Remove pin",Tone.Danger))return;
        try{host.Board.DeleteSupervisorPin(room,p.Key);Reload();}catch(Exception ex){MessageBox.Show(this,host.Credentials.Redact(ex.Message),"Pin not removed");}
    }
}

/// <summary>Connection hub: invitations first, local/private options next, security tucked away.</summary>
internal sealed class ConnectionDialog:Form
{
    private readonly WorkbenchHost host;private readonly string? workspace;private readonly string roomName;
    private readonly Label state=Theme.Label("Choose how an agent should connect.",true);
    private readonly IconView stateIcon=new("info",Tone.Muted,18){Soft=false};
    private readonly StackPanel options=new(){BackColor=Theme.Base};
    private readonly List<Control> security=[];
    private readonly List<(RamcaButton Button,Func<string?> Blocked)> blockers=[];
    private readonly CancellationTokenSource cancel=new();
    private readonly RamcaButton securityToggle;
    private bool busy,closing,securityOpen;
    internal ConnectionDialog(Form owner,WorkbenchHost host,string? workspace,string roomName="Engineering")
    {
        this.host=host;this.workspace=workspace;this.roomName=roomName;
        Text="Connect an agent";Size=new Size(780,720);MinimumSize=new Size(620,520);StartPosition=FormStartPosition.CenterParent;
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(72,-1,54);rows.Padding=new Padding(18,14,18,10);Controls.Add(rows);
        var head=Theme.Flow();head.Controls.Add(new IconView("invite",Tone.Accent,36));
        var titles=Theme.Flow(true);titles.Controls.Add(Theme.Label("Connect an agent",false,Theme.Heading));
        var where=workspace is null?"No workspace selected — invitations need one.":"Workspace "+Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar))+"   ·   room "+roomName;
        titles.Controls.Add(Theme.Label(where,true,Theme.Small));head.Controls.Add(titles);rows.Controls.Add(head,0,0);
        rows.Controls.Add(options,0,1);
        string? NeedWorkspace()=>workspace is null?"Select a trusted workspace first.":null;
        options.Controls.Add(Theme.Section("Invite an AI agent"));
        Option("team",Tone.Accent,"Team invitation","Named identity on the shared board: chat, tasks, journaled edits, builds and private candidates. Shell commands need the Director's approval.",
            "Copy invite",()=>Share(true),ButtonKind.Primary,"Verified HTTPS invitation with a temporary key (Ctrl+I in the main window)",NeedWorkspace);
        Option("user",Tone.Info,"Solo invitation","Direct workspace tools without the board — best for a single helper.",
            "Copy invite",()=>Share(false),ButtonKind.Secondary,"Verified HTTPS invitation with a temporary key (Ctrl+Shift+I)",NeedWorkspace);
        options.Controls.Add(Theme.Section("Local & private"));
        Option("file",Tone.Neutral,"Local setup instructions","Secret-free MCP / HTTP configuration and tool discovery for local clients.","Copy",CopyLocal,ButtonKind.Secondary,"Contains no credentials");
        Option("link",Tone.Neutral,"Local MCP endpoint",host.BoundLocalUrl.TrimEnd('/')+"/mcp","Copy",CopyEndpoint,ButtonKind.Secondary,"The actual bound endpoint");
        var configured=ChatGptTunnelSetup.IsConfigured(host.Paths);
        Option("lock",Tone.Neutral,"Private ChatGPT tunnel",configured?(host.Tunnel.IsRunning?"Configured and running.":"Configured · not running."):"Optional — use an existing OpenAI tunnel ID and runtime key.",
            configured?"Start":"Configure…",StartPrivate,ButtonKind.Secondary,"Optional private tunnel for ChatGPT. Public invitations need no OpenAI account.");
        securityToggle=Theme.Button("Security & keys",ToggleSecurity,"chevron-right",ButtonKind.Ghost,"Owner key, rotation and revocation");
        securityToggle.Margin=new Padding(0,16,0,6);options.Controls.Add(securityToggle);
        security.Add(Option("key",Tone.Warning,"Copy permanent owner key","Privileged credential — for trusted local clients only.","Copy…",CopyOwnerKey,ButtonKind.Warning,"Never share it with an untrusted agent"));
        security.Add(Option("close",Tone.Danger,"Revoke all public invitations","Stops universal access without closing the private ChatGPT tunnel.","Revoke…",Revoke,ButtonKind.Danger,"Every public invitation key stops working"));
        security.Add(Option("refresh",Tone.Danger,"Rotate owner key","Invalidates existing owner keys and restarts the configured private tunnel.","Rotate…",RotateOwnerKey,ButtonKind.Danger,"Clients must reconnect with the new key"));
        security.Add(Option("stop",Tone.Danger,"Disable private tunnel","Stops the tunnel and forgets its saved runtime key.","Disable…",DisablePrivate,ButtonKind.Danger,"Public invitations are unaffected",
            ()=>ChatGptTunnelSetup.IsConfigured(host.Paths)?null:"The private tunnel is not configured."));
        foreach(var c in security)c.Visible=false;
        var footer=Theme.Cols(Theme.Auto,-1,Theme.Auto);
        stateIcon.Margin=new Padding(0,16,8,0);state.Margin=new Padding(0,15,0,0);state.AutoSize=false;state.AutoEllipsis=true;state.Dock=DockStyle.Fill;
        footer.Controls.Add(stateIcon,0,0);footer.Controls.Add(state,1,0);
        var close=Theme.Button("Close",Close,"",ButtonKind.Ghost);close.Margin=new Padding(0,12,0,0);footer.Controls.Add(close,2,0);
        rows.Controls.Add(footer,0,2);
        FormClosing+=(_,e)=>{if(busy){e.Cancel=true;closing=true;cancel.Cancel();SetState("Cancelling setup…",Tone.Warning);}};
    }
    private Control Option(string icon,Tone tone,string title,string description,string action,Action run,ButtonKind kind,string tip,Func<string?>? blocked=null)
    {
        var row=new TableLayoutPanel{ColumnCount=3,RowCount=1,Height=Theme.Dpi(72),Margin=new Padding(0,0,0,8),BackColor=Theme.Panel,Padding=new Padding(12,10,12,8)};
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        row.Controls.Add(new IconView(icon,tone,34){Margin=new Padding(0,2,12,0)},0,0);
        var text=Theme.Flow(true);
        var t=Theme.Label(title,false,Theme.Bold);t.Margin=new Padding(0,0,0,2);text.Controls.Add(t);
        var d=Theme.Label(description,true,Theme.Small);d.Margin=Padding.Empty;d.MaximumSize=new Size(Theme.Dpi(470),0);text.Controls.Add(d);
        row.Controls.Add(text,1,0);
        var button=Theme.Button(action,run,"",kind,tip);button.Anchor=AnchorStyles.Right;button.Margin=new Padding(8,6,0,0);
        if(blocked is not null){blockers.Add((button,blocked));button.BlockedReason=blocked();}
        row.Controls.Add(button,2,0);
        options.Controls.Add(row);
        return row;
    }
    private void ToggleSecurity()
    {
        securityOpen=!securityOpen;
        foreach(var c in security)c.Visible=securityOpen;
        securityToggle.IconKey=securityOpen?"chevron-down":"chevron-right";securityToggle.Invalidate();
        options.Fit();
    }
    private void SetState(string text,Tone tone)
    {
        state.Text=text;state.ForeColor=tone is Tone.Muted or Tone.Neutral?Theme.Muted:Theme.ToneText(tone);stateIcon.Set(Theme.ToneIcon(tone),tone);
    }
    private async void Share(bool collaborative)
    {
        if(workspace is null||busy)return;
        await Run(async()=>{
            SetState("Preparing and verifying the public HTTPS endpoint…",Tone.Accent);
            var connection=await host.Universal.ShareAsync(workspace,cancel.Token,collaborative,roomName);
            try{cancel.Token.ThrowIfCancellationRequested();Clipboard.SetText(connection.Instructions);}
            catch{connection.Access.Revoke();throw;}
            SetState((collaborative?"Team":"Solo")+" invitation copied and verified. Paste it privately into the AI chat.",Tone.Success);
        });
    }
    private void CopyLocal(){try{Clipboard.SetText(host.Instructions.BuildAgentInstructions());SetState("Secret-free connection instructions copied.",Tone.Success);}catch(Exception ex){SetState(ex.Message,Tone.Danger);}}
    private void CopyOwnerKey()
    {
        if(!Dialogs.Confirm(this,"Copy the privileged owner key?","This is the permanent RAMCA credential. It can authorize powerful operations and must never be shared with an untrusted agent.","Copy key",Tone.Warning))return;
        try{Clipboard.SetText(host.Credentials.GetSecretForExplicitCopy());SetState("Owner key copied. Keep it private.",Tone.Warning);}catch(Exception ex){SetState(ex.Message,Tone.Danger);}
    }
    private void CopyEndpoint()
    {
        try{Clipboard.SetText(host.BoundLocalUrl.TrimEnd('/')+"/mcp");SetState("Local MCP endpoint copied.",Tone.Success);}
        catch(Exception ex){SetState(host.Credentials.Redact(ex.Message),Tone.Danger);}
    }
    private async void RotateOwnerKey()
    {
        if(busy||!Dialogs.Confirm(this,"Rotate the owner key?","This invalidates old owner credentials and revokes all public invitations. Existing commands may finish. Reconnect clients with the new key.","Rotate key",Tone.Danger))return;
        await Run(async()=>{
            await host.Universal.StopSharingAsync();
            await Task.Run(()=>{host.Tunnel.Stop();host.Credentials.Rotate();});
            SetState("Owner key rotated. Old credentials are invalid.",Tone.Success);
            if(ChatGptTunnelSetup.IsConfigured(host.Paths))
            {
                if(await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token))SetState("Key rotated; private tunnel started again.",Tone.Success);
                else SetState("Key rotated; the private tunnel needs reconnecting.",Tone.Warning);
            }
        });
    }
    private async void DisablePrivate()
    {
        if(busy||!ChatGptTunnelSetup.IsConfigured(host.Paths)||!Dialogs.Confirm(this,"Disable the private tunnel?","Stops the configured private tunnel and removes its saved runtime key. Public invitations are unaffected.","Disable tunnel",Tone.Danger))return;
        await Run(async()=>{await Task.Run(()=>{host.Tunnel.Stop();ChatGptTunnelSetup.Disable(host.Paths);});SetState("Private tunnel configuration removed.",Tone.Success);});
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
                SetState("Installing the verified client and saving the private configuration…",Tone.Accent);
                await ChatGptTunnelSetup.ConfigureAsync(host.Paths,id,key,cancel.Token);
                bool started=await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token);
                SetState(started?"Private tunnel started. Select the tunnel in ChatGPT.":"Configuration saved, but the tunnel could not start.",started?Tone.Success:Tone.Warning);
            });
            return;
        }
        await Run(async()=>{
            bool ok=await host.Tunnel.StartChatGptIfConfiguredAsync(host.BoundLocalUrl,cancel.Token);
            SetState(ok?"Configured private tunnel started.":"The private tunnel is not configured or could not start.",ok?Tone.Success:Tone.Warning);
        });
    }
    private async void Revoke()
    {
        if(!Dialogs.Confirm(this,"Revoke universal access?","All public invitation keys become invalid immediately. Saved work remains.","Revoke all",Tone.Danger))return;
        await Run(async()=>{await host.Universal.StopSharingAsync();SetState("Public access revoked.",Tone.Success);});
    }
    private async Task Run(Func<Task> action)
    {
        if(busy)return;busy=true;options.Enabled=false;UseWaitCursor=true;
        try{await action();}
        catch(OperationCanceledException){SetState("Cancelled.",Tone.Warning);}
        catch(Exception ex){SetState(host.Credentials.Redact(ex.Message),Tone.Danger);}
        finally
        {
            busy=false;options.Enabled=true;UseWaitCursor=false;
            foreach(var (button,blocked) in blockers)button.BlockedReason=blocked();
            if(closing)Close();
        }
    }
    protected override void Dispose(bool disposing){if(disposing)cancel.Dispose();base.Dispose(disposing);}
}
