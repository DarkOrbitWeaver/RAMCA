using System.Runtime.InteropServices;

namespace Ramca.Desktop;

internal static class NativeAppearance
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd,string? subApp,string? subId);
    [DllImport("user32.dll")]
    private static extern int SendMessage(IntPtr hwnd,int message,IntPtr wParam,ref Point lParam);
    [DllImport("user32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action,uint parameter,[MarshalAs(UnmanagedType.Bool)]out bool value,uint flags);
    private static readonly Icon AppIcon = LoadIcon("Ramca.AppIcon");
    private static readonly Icon WindowIcon = LoadIcon("Ramca.WindowIcon");
    private static Icon LoadIcon(string name)
    {
        using var stream = typeof(NativeAppearance).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing icon resource: " + name);
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }
    [DllImport("user32.dll", EntryPoint="SendMessageW")]
    private static extern IntPtr SetWindowIcon(IntPtr hwnd, uint message, IntPtr kind, IntPtr icon);
    internal static bool MotionEnabled=>SystemParametersInfo(0x1042,0,out var enabled,0)&&enabled;
    internal static void Apply(Form form)
    {
        form.Icon = AppIcon;
        SetWindowIcon(form.Handle, 0x0080, IntPtr.Zero, WindowIcon.Handle);
        int enabled=Theme.Light?0:1;
        DwmSetWindowAttribute(form.Handle,20,ref enabled,sizeof(int));
        int caption=ColorTranslator.ToWin32(Theme.Bar),text=ColorTranslator.ToWin32(Theme.Text),border=ColorTranslator.ToWin32(Theme.Border);
        DwmSetWindowAttribute(form.Handle,35,ref caption,sizeof(int));DwmSetWindowAttribute(form.Handle,36,ref text,sizeof(int));DwmSetWindowAttribute(form.Handle,34,ref border,sizeof(int));
    }
    internal static void DarkControl(Control c)
    {
        c.HandleCreated+=(_,_)=>SetWindowTheme(c.Handle,Theme.Light?"Explorer":"DarkMode_Explorer",null);
        if(c.IsHandleCreated)SetWindowTheme(c.Handle,Theme.Light?"Explorer":"DarkMode_Explorer",null);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        internal uint Size,Mask;
        internal int Min,Max;
        internal uint Page;
        internal int Position,TrackPosition;
    }
    [DllImport("user32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(IntPtr hwnd,int bar,ref ScrollInfo info);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern IntPtr SendMessageValue(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    internal static bool IsAtVerticalEnd(RichTextBox box)
    {
        var info=new ScrollInfo{Size=(uint)Marshal.SizeOf<ScrollInfo>(),Mask=7};
        return !GetScrollInfo(box.Handle,1,ref info)||(long)info.Position+Math.Max(1L,info.Page)>=info.Max;
    }
    internal static void ScrollToBottom(RichTextBox box)=>SendMessageValue(box.Handle,0x0115,new IntPtr(7),IntPtr.Zero);
    internal static Point ReadScroll(RichTextBox box){Point p=default;SendMessage(box.Handle,0x04DD,IntPtr.Zero,ref p);return p;}
    internal static void RestoreScroll(RichTextBox box,Point p)=>SendMessage(box.Handle,0x04DE,IntPtr.Zero,ref p);
}

internal sealed class DarkCombo:ComboBox
{
    internal DarkCombo()
    {
        DrawMode=DrawMode.OwnerDrawFixed;ItemHeight=24;IntegralHeight=false;
        NativeAppearance.DarkControl(this);
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg is 0x000F or 0x0318 && IsHandleCreated && !DroppedDown)
        {
            // Keep native dropdown, keyboard and accessibility behavior; paint the
            // closed selector chrome to avoid a white Windows arrow in dark mode.
            using var g=m.Msg==0x0318&&m.WParam!=IntPtr.Zero?Graphics.FromHdc(m.WParam):Graphics.FromHwnd(Handle);
            var r=ClientRectangle;using var brush=new SolidBrush(Theme.Raised);g.FillRectangle(brush,r);
            using var pen=new Pen(Focused?Theme.AccentText:Theme.Border);g.DrawRectangle(pen,0,0,r.Width-1,r.Height-1);
            var arrowX=r.Right-14;var mid=r.Height/2;
            using var arrow=new Pen(Theme.Muted,1.5f);g.DrawLines(arrow,[new Point(arrowX-4,mid-2),new Point(arrowX,mid+2),new Point(arrowX+4,mid-2)]);
            TextRenderer.DrawText(g,Text,Font,new Rectangle(7,0,Math.Max(1,r.Width-28),r.Height),Enabled?Theme.Text:Theme.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        }
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var selected=(e.State&DrawItemState.Selected)!=0;
        using var brush=new SolidBrush(selected?Theme.Selection:Theme.Raised);
        e.Graphics.FillRectangle(brush,e.Bounds);
        var text=e.Index>=0&&e.Index<Items.Count?GetItemText(Items[e.Index]):Text;
        TextRenderer.DrawText(e.Graphics,text,Font,Rectangle.Inflate(e.Bounds,-7,0),Enabled?Theme.Text:Theme.Muted,
            TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if((e.State&DrawItemState.Focus)!=0)e.DrawFocusRectangle();
    }
}
