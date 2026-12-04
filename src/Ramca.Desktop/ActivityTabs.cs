namespace Ramca.Desktop;

// Native controls only. Unlike the system TabControl, the surrounding area
// stays in the active palette, including the unused part of the tab strip.
// Tabs carry live count badges (e.g. red error count) and can be selected
// programmatically so Home can deep-link into a specific tab and row.
internal sealed class ActivityTabs:UserControl
{
    private readonly FlowLayoutPanel buttons=Theme.Flow();
    private readonly Panel canvas=Theme.Surface();
    private readonly List<(RamcaButton Button,Control View)> pages=[];
    internal int SelectedIndex{get;private set;}=-1;
    internal event EventHandler? SelectedIndexChanged;
    internal ActivityTabs()
    {
        Dock=DockStyle.Fill;BackColor=Theme.Panel;
        var rows=Theme.Rows(42,-1);buttons.Padding=new Padding(4,4,0,0);
        rows.Controls.Add(buttons,0,0);rows.Controls.Add(canvas,0,1);Controls.Add(rows);
    }
    internal void Add(string label,Control view,string icon="",string? tip=null)
    {
        int i=pages.Count;
        var button=Theme.Button(label,()=>Select(i),icon,ButtonKind.Ghost,tip);
        buttons.Controls.Add(button);pages.Add((button,view));canvas.Controls.Add(view);view.Dock=DockStyle.Fill;view.Visible=false;
        if(SelectedIndex<0)Select(0);
    }
    internal void SetBadge(int index,int count,Tone tone)
    {
        if(index<0||index>=pages.Count)return;
        var b=pages[index].Button;var text=count>0?(count>99?"99+":count.ToString()):null;
        if(b.Badge==text&&b.BadgeTone==tone)return;
        b.Badge=text;b.BadgeTone=tone;b.AutoSize=false;b.Size=b.GetPreferredSize(Size.Empty);b.Invalidate();
    }
    internal void Select(int i)
    {
        if(i==SelectedIndex||i<0||i>=pages.Count)return;
        SelectedIndex=i;
        for(int n=0;n<pages.Count;n++)
        {
            var (button,view)=pages[n];button.Selected=n==i;button.Invalidate();view.Visible=n==i;
            if(n==i)view.BringToFront();
        }
        SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
    }
}
