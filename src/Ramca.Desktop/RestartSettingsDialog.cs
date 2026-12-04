using System.Text.Json;
using LocalIdeBridge.Core;

namespace Ramca.Desktop;

// A separate, narrowly scoped next-launch record prevents live policy and
// workspace updates from overwriting pending listener/scheduler preferences.
internal sealed record RestartPreferences(int Port,int Jobs,int Reads,int Timeout,int MaxTimeout,
    int LogDays,int LogMiB,int Requests,int FailedAuth,int BodyMiB)
{
    private static string FileName(PortablePaths paths)=>Path.Combine(paths.DataDir,"desktop-next-launch.json");
    internal static RestartPreferences From(AppConfig c)=>new(c.Connection.Port,c.Resources.MaxConcurrentJobs,
        c.Resources.MaxParallelReadSteps,c.Resources.DefaultCommandTimeoutSeconds,c.Resources.MaxCommandTimeoutSeconds,
        c.Retention.MaxLogAgeDays,(int)(c.Retention.MaxSingleLogBytes/1048576),c.Security.RequestsPerMinute,
        c.Security.FailedAuthPerMinute,(int)(c.Security.MaxRequestBodyBytes/1048576));
    internal static RestartPreferences? Load(PortablePaths paths)=>File.Exists(FileName(paths))?
        JsonSerializer.Deserialize<RestartPreferences>(File.ReadAllText(FileName(paths)),AppConfig.JsonOptions):null;
    internal void Save(PortablePaths paths)
    {
        Validate();
        PortablePaths.AtomicWriteAllText(FileName(paths),JsonSerializer.Serialize(this,AppConfig.JsonOptions));
    }
    internal static void Clear(PortablePaths paths)=>File.Delete(FileName(paths));
    internal void Validate()
    {
        if(Port is <0 or >65535||Jobs is <1 or >32||Reads is <1 or >16||Timeout is <5 or >7200||
            MaxTimeout is <10 or >28800||Timeout>MaxTimeout||LogDays is <1 or >365||LogMiB is <1 or >256||
            Requests is <10 or >100000||FailedAuth is <3 or >200||BodyMiB is <1 or >64)
            throw new ArgumentException("Invalid listener, resource or retention limits.");
    }
    internal static void Apply(PortablePaths paths,AppConfig c)
    {
        if(Load(paths) is not {} p)return;
        p.Validate();
        c.Connection.Port=p.Port;c.Resources.MaxConcurrentJobs=p.Jobs;c.Resources.MaxParallelReadSteps=p.Reads;
        c.Resources.DefaultCommandTimeoutSeconds=p.Timeout;c.Resources.MaxCommandTimeoutSeconds=p.MaxTimeout;
        c.Retention.MaxLogAgeDays=p.LogDays;c.Retention.MaxSingleLogBytes=p.LogMiB*1048576L;
        c.Security.RequestsPerMinute=p.Requests;c.Security.FailedAuthPerMinute=p.FailedAuth;
        c.Security.MaxRequestBodyBytes=p.BodyMiB*1048576L;
        c.Save(paths);Clear(paths);
    }
}

internal sealed class RestartSettingsDialog:Form
{
    internal RestartPreferences Result{get;private set;}
    internal bool Discard{get;private set;}
    internal RestartSettingsDialog(RestartPreferences p,bool pending)
    {
        Result=p;Text="Listener and resources";Size=new Size(650,665);MinimumSize=new Size(520,520);
        BackColor=Theme.Base;ForeColor=Theme.Text;Font=Theme.Body;StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;Shown+=(_,_)=>NativeAppearance.Apply(this);
        var rows=Theme.Rows(56,-1,68,44);rows.Padding=new Padding(16);Controls.Add(rows);
        rows.Controls.Add(Theme.Label("Next-launch settings",false,Theme.Heading),0,0);
        var scroll=Theme.Surface();scroll.AutoScroll=true;var stack=Theme.Flow(true);stack.Dock=DockStyle.Top;scroll.Controls.Add(stack);rows.Controls.Add(scroll,0,1);
        NumericUpDown Add(string name,int value,int min,int max)
        {
            var row=Theme.Flow();var label=Theme.Label(name,true);label.AutoSize=false;label.Width=310;label.Height=30;row.Controls.Add(label);
            var num=new NumericUpDown{Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),Width=120,BackColor=Theme.Raised,ForeColor=Theme.Text};
            row.Controls.Add(num);stack.Controls.Add(row);return num;
        }
        var port=Add("Listener port (0 = automatic)",p.Port,0,65535);var jobs=Add("Concurrent jobs",p.Jobs,1,32);
        var reads=Add("Parallel read steps",p.Reads,1,16);var timeout=Add("Default command timeout (seconds)",p.Timeout,5,7200);
        var maximum=Add("Maximum command timeout (seconds)",p.MaxTimeout,10,28800);
        var days=Add("Log retention (days)",p.LogDays,1,365);var mib=Add("Maximum log size (MiB)",p.LogMiB,1,256);
        var req=Add("Requests per minute",p.Requests,10,100000);var fail=Add("Failed authentication per minute",p.FailedAuth,3,200);
        var body=Add("Maximum request size (MiB)",p.BodyMiB,1,64);
        var note=Theme.Label("Applies on the next desktop launch, not while agents are working. Existing bind mode, TLS, executable policies and trusted workspaces are preserved.",true);
        note.MaximumSize=new Size(570,0);rows.Controls.Add(note,0,2);
        var buttons=Theme.Flow();buttons.FlowDirection=FlowDirection.RightToLeft;buttons.Dock=DockStyle.Fill;
        var save=Theme.Button("Save for next launch",()=>{
            var next=new RestartPreferences((int)port.Value,(int)jobs.Value,(int)reads.Value,(int)timeout.Value,(int)maximum.Value,(int)days.Value,(int)mib.Value,(int)req.Value,(int)fail.Value,(int)body.Value);
            try{next.Validate();Result=next;DialogResult=DialogResult.OK;Close();}catch(ArgumentException ex){MessageBox.Show(this,ex.Message,"Settings");}
        },"check",true);
        buttons.Controls.Add(save);buttons.Controls.Add(Theme.Button("Cancel",()=>{DialogResult=DialogResult.Cancel;Close();}));
        if(pending)buttons.Controls.Add(Theme.Button("Discard pending",()=>{Discard=true;DialogResult=DialogResult.OK;Close();}));
        rows.Controls.Add(buttons,0,3);
    }
}
