using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class SymbolicLinkFactAttribute:FactAttribute
{
    public SymbolicLinkFactAttribute()
    {
        if(!OperatingSystem.IsWindows())return;
        var root=Path.Combine(Path.GetTempPath(),"ramca-link-probe-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file=Path.Combine(root,"target");
            File.WriteAllText(file,"probe");
            File.CreateSymbolicLink(Path.Combine(root,"link"),file);
        }
        catch(IOException ex) when((ex.HResult&0xffff)==1314)
        {Skip="Windows account lacks symbolic-link creation privilege; junction confinement is tested separately.";}
        finally{Directory.Delete(root,true);}
    }
}
