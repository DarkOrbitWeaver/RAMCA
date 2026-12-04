using LocalIdeBridge.Storage;

namespace Ramca.Desktop;

internal sealed record Recipient(string? Id,string Name)
{
    public override string ToString()=>Name;
}

internal sealed class ChatPane:UserControl
{
    private readonly ComboBox target=Theme.Combo();
    private readonly RichTextBox history=Theme.Reader();
    private readonly TextBox input=Theme.Input(true);
    private readonly Button send;
    private readonly Label status=Theme.Label("",true,Theme.Small);
    private readonly Dictionary<string,string> drafts=new();
    private readonly List<BoardEvent> older=[];
    private readonly Func<BoardRoom,string,string?,Task<bool>> post;
    private readonly Func<BoardRoom,int,Task<IReadOnlyList<BoardEvent>>> loadOlder;
    private BoardRoom? room;
    private string? previousTarget;
    private IReadOnlyList<BoardAgent> agents=[];
    private IReadOnlyList<BoardEvent> latest=[];
    private IReadOnlyDictionary<string,long> acks=new Dictionary<string,long>();
    private string rendered="";
    private bool switching,sending;
    private int olderOffset;
    internal ChatPane(Func<BoardRoom,string,string?,Task<bool>> post,Func<BoardRoom,int,Task<IReadOnlyList<BoardEvent>>> loadOlder,Action split,bool secondary=false)
    {
        this.post=post;this.loadOlder=loadOlder;
        Dock=DockStyle.Fill;BackColor=Theme.Panel;Padding=new Padding(12);
        var rows=Theme.Rows(40,-1,23,72,38);Controls.Add(rows);
        var head=Theme.Flow();head.Dock=DockStyle.Fill;target.Width=210;head.Controls.Add(target);
        head.Controls.Add(Theme.Button("Earlier",async()=>await Earlier(),""));
        head.Controls.Add(Theme.Button(secondary?"Close":"Split",split,secondary?"close":"split"));
        rows.Controls.Add(head,0,0);rows.Controls.Add(history,0,1);
        rows.Controls.Add(status,0,2);input.Dock=DockStyle.Fill;input.MaxLength=4000;rows.Controls.Add(input,0,3);
        var actions=Theme.Flow();actions.Dock=DockStyle.Fill;
        actions.Controls.Add(Theme.Label("Enter to send · Shift+Enter for newline",true,Theme.Small));
        send=Theme.Button("Send",async()=>await Send(),"send",true);actions.Controls.Add(send);rows.Controls.Add(actions,0,4);
        target.SelectedIndexChanged+=(_,_)=>{if(!switching)ChangeChannel();};
        input.TextChanged+=(_,_)=>UpdateSend();
        input.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter&&!e.Shift){e.SuppressKeyPress=true;await Send();}};
        target.Items.Add(new Recipient(null,"Everyone"));target.SelectedIndex=0;UpdateSend();
    }
    internal void UpdateState(BoardRoom? nextRoom,IReadOnlyList<BoardAgent> nextAgents,IReadOnlyList<BoardEvent> events,IReadOnlyDictionary<string,long> acknowledged)
    {
        bool roomChanged=room?.Id!=nextRoom?.Id;
        if(roomChanged){SaveDraft();older.Clear();olderOffset=0;previousTarget=null;rendered="";}
        room=nextRoom;latest=events;acks=acknowledged;
        if(roomChanged||!agents.SequenceEqual(nextAgents))
        {
            var id=roomChanged?null:(target.SelectedItem as Recipient)?.Id;
            agents=nextAgents;switching=true;
            target.Items.Clear();target.Items.Add(new Recipient(null,"Everyone"));
            foreach(var a in agents)target.Items.Add(new Recipient(a.Id,a.Name));
            target.SelectedIndex=0;
            for(int i=1;i<target.Items.Count;i++)if((target.Items[i] as Recipient)?.Id==id){target.SelectedIndex=i;break;}
            switching=false;
            if(roomChanged)input.Text=drafts.GetValueOrDefault(Key(null),"");
        }
        Render();UpdateSend();
    }
    internal void SelectAgent(string id)
    {
        for(int i=0;i<target.Items.Count;i++)if((target.Items[i] as Recipient)?.Id==id){target.SelectedIndex=i;return;}
    }
    internal async Task SmokeSend(string recipient,string message)
    {
        SelectAgent(recipient);input.Text=message;await Send();
        if(input.Text.Length!=0)throw new InvalidOperationException("UI composer did not confirm save.");
    }
    internal string SmokeHistory=>history.Text;
    private string Key(string? id)=>(room?.Id??"none")+":"+(id??"everyone");
    private void SaveDraft(){drafts[Key(previousTarget)]=input.Text;if(drafts.Count>128)drafts.Remove(drafts.Keys.First());}
    private void ChangeChannel(){SaveDraft();previousTarget=(target.SelectedItem as Recipient)?.Id;input.Text=drafts.GetValueOrDefault(Key(previousTarget),"");rendered="";Render();UpdateSend();}
    private void UpdateSend(){send.Enabled=room is not null&&!sending&&!string.IsNullOrWhiteSpace(input.Text);input.Enabled=room is not null&&!sending;}
    private async Task Send()
    {
        if(room is not {} r||sending||string.IsNullOrWhiteSpace(input.Text))return;
        var message=input.Text.Trim();var id=(target.SelectedItem as Recipient)?.Id;sending=true;UpdateSend();
        try{if(await post(r,message,id)){if(room?.Id==r.Id&&(target.SelectedItem as Recipient)?.Id==id)input.Clear();else drafts[r.Id+":"+(id??"everyone")]="";}}
        finally{sending=false;UpdateSend();}
    }
    private async Task Earlier()
    {
        if(room is not {} r)return;
        var page=await loadOlder(r,latest.Count+olderOffset);
        if(room?.Id!=r.Id||page.Count==0)return;
        olderOffset+=page.Count;older.InsertRange(0,page);
        if(older.Count>400)older.RemoveRange(0,older.Count-400);
        rendered="";Render(false);
    }
    private void Render(bool bottom=true)
    {
        var id=(target.SelectedItem as Recipient)?.Id;
        var visible=older.Concat(latest).DistinctBy(e=>e.Sequence).OrderBy(e=>e.Sequence)
            .Where(e=>id is null?e.Target is null:
                (e.Author=="owner"&&e.Target==id)||(e.Author==id&&e.Target=="owner")).ToArray();
        var sig=(room?.Id??"")+":"+id+":"+string.Join(",",visible.Select(e=>e.Sequence))+":"+string.Join(",",acks.OrderBy(p=>p.Key).Select(p=>p.Value));
        if(sig==rendered)return;
        var scroll=NativeAppearance.ReadScroll(history);var wasAtEnd=history.GetCharIndexFromPosition(new Point(4,Math.Max(0,history.ClientSize.Height-5)))>=Math.Max(0,history.TextLength-80);
        bool preserve=rendered.Length>0&&!wasAtEnd;rendered=sig;history.SuspendLayout();history.Clear();
        if(room is null)history.Text="Select a workspace and create or join its Engineering room.";
        else if(visible.Length==0)history.Text="No messages in this conversation yet.";
        else foreach(var e in visible)
        {
            var author=e.Author=="owner"?"YOU":agents.FirstOrDefault(a=>a.Id==e.Author)?.Name??e.Author;
            history.SelectionFont=Theme.Bold;history.SelectionColor=e.Author=="owner"?Theme.AccentText:Theme.Text;
            history.AppendText(author+"   ");
            history.SelectionFont=Theme.Small;history.SelectionColor=Theme.Muted;
            history.AppendText(e.CreatedAt.ToLocalTime().ToString("HH:mm")+"  ·  "+e.Kind+(e.Target is not null?"  ·  private":"")+"\n");
            history.SelectionFont=Theme.Body;history.SelectionColor=Theme.Text;
            history.AppendText(e.Body+"\n");
            if(e.Author=="owner")
            {
                history.SelectionFont=Theme.Small;history.SelectionColor=Theme.Muted;
                var count=agents.Count(a=>acks.GetValueOrDefault(a.Id)>=e.Sequence);
                history.AppendText(e.Target is not null?(acks.GetValueOrDefault(e.Target)>=e.Sequence?"Acknowledged":"Saved · not acknowledged"):"Saved · "+count+" agent acknowledgments");
                history.AppendText("\n");
            }
            history.AppendText("\n");
        }
        history.SelectionStart=bottom&&!preserve?history.TextLength:0;history.ScrollToCaret();history.ResumeLayout();if(preserve)NativeAppearance.RestoreScroll(history,scroll);
        status.Text=room is null?"No room":room.Name+" · "+visible.Length+" displayed events · persisted locally";
    }
}
