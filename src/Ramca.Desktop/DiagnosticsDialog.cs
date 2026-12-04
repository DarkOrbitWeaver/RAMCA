using System.Text.Json;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;

namespace Ramca.Desktop;

// Explicitly requested, bounded version probes. No installs or network changes.
internal sealed class DiagnosticsDialog:Form
{
    private readonly PortablePaths paths;
    private readonly RichTextBox results=Theme.Reader();
    private readonly AppConfig config;
    private readonly bool offline;
    private readonly Button run;
    private bool busy;
    internal DiagnosticsDialog(PortablePaths paths,AppConfig config,bool offline)
    {
        this.paths=paths;this.config=config;this.offline=offline;
        Text="Environment diagnostics";Size=new Size(700,570);MinimumSize=new Size(540,440);
        StartPosition=FormStartPosition.CenterParent;BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;ShowInTaskbar=false;
        Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(54,-1,44);rows.Padding=new Padding(16);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Development tools and connection",false,Theme.Heading),0,0);
        results.Text="Run checks to detect development tools and inspect the configured connection. Missing optional tools do not prevent RAMCA from starting.";rows.Controls.Add(Theme.Wrap(results),0,1);
        var buttons=Theme.Flow();run=Theme.Button("Run checks",async()=>await Run(),"check",true);buttons.Controls.Add(run);
        buttons.Controls.Add(Theme.Button("Copy report",()=>{if(results.Text.Length>0)Clipboard.SetText(results.Text);},"copy"));
        buttons.Controls.Add(Theme.Button("Close",Close));rows.Controls.Add(buttons,0,2);
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;};
    }
    private async Task Run()
    {
        if(busy)return;busy=true;run.Enabled=false;results.Text="Checking installed development tools…";
        try
        {
            var report=await Task.Run(()=>{
                var tools=JsonSerializer.SerializeToElement(ProcessRunner.ProbeInstalledTools(paths));
                var lines=new List<string>{"DEVELOPMENT TOOLS",""};
                foreach(var t in tools.EnumerateArray())
                {
                    var name=t.GetProperty("tool").GetString();
                    bool installed=t.GetProperty("installed").GetBoolean();
                    lines.Add(name+" · "+(installed?t.GetProperty("version").GetString()??"detected; version unavailable":"not detected"));
                }
                var net=TunnelManager.DiagnoseNetwork(config,checkPortBind:offline);
                lines.AddRange(["","CONNECTION","",net.ConfiguredMode+" · "+net.ListenHost+":"+net.Port,
                    offline?(net.PortAvailable?"Port can be bound":"Configured port unavailable"):"Port check omitted while listener is running",
                    net.TlsReady?"TLS configuration detected":"No TLS configuration detected (normal for loopback with HTTPS tunnel)"]);
                lines.AddRange(net.Advisories);return string.Join(Environment.NewLine,lines);
            });
            results.Text=report;
        }
        catch(Exception ex){results.Text="Diagnostics failed: "+ex.GetType().Name;}
        finally{busy=false;run.Enabled=true;}
    }
}
