namespace Ramca.Desktop;

// Native controls only. Unlike the system TabControl, the surrounding area
// stays in the active palette, including the unused part of the tab strip.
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
        var rows=Theme.Rows(37,-1);rows.Controls.Add(buttons,0,0);rows.Controls.Add(canvas,0,1);Controls.Add(rows);
    }
    internal void Add(string label,Control view)
    {
        int i=pages.Count;
        var button=(RamcaButton)Theme.Button(label,()=>Select(i));button.Ghost=true;
        buttons.Controls.Add(button);pages.Add((button,view));canvas.Controls.Add(view);view.Dock=DockStyle.Fill;view.Visible=false;
        if(SelectedIndex<0)Select(0);
    }
    private void Select(int i)
    {
        if(i==SelectedIndex)return;
        SelectedIndex=i;
        for(int n=0;n<pages.Count;n++)
        {
            var (button,view)=pages[n];button.Selected=n==i;button.Invalidate();view.Visible=n==i;
            if(n==i)view.BringToFront();
        }
        SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
    }
}
