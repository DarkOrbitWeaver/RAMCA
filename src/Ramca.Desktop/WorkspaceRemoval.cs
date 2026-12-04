using System.Text.Json;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
namespace Ramca.Desktop;

// Trust removal is deliberately deferred until all owned processes have exited.
// No files, backups, Git history or board history are deleted.
internal static class WorkspaceRemoval
{
    private static string PendingFile(PortablePaths paths)=>Path.Combine(paths.DataDir,"desktop-remove-workspaces.json");
    internal static string[] Pending(PortablePaths paths)=>File.Exists(PendingFile(paths))?
        JsonSerializer.Deserialize<string[]>(File.ReadAllText(PendingFile(paths)),AppConfig.JsonOptions)??[]:[];
    internal static void Toggle(PortablePaths paths,string workspace)
    {
        var pending=Pending(paths).ToList();
        if(pending.RemoveAll(p=>string.Equals(p,workspace,StringComparison.OrdinalIgnoreCase))==0)pending.Add(workspace);
        if(pending.Count==0)File.Delete(PendingFile(paths));
        else PortablePaths.AtomicWriteAllText(PendingFile(paths),JsonSerializer.Serialize(pending,AppConfig.JsonOptions));
    }
    internal static string? Apply(PortablePaths paths,AppConfig cfg)
    {
        var pending=Pending(paths);if(pending.Length==0)return null;
        var recover=Path.Combine(paths.DataDir,"pending-patches");
        if(Directory.Exists(recover)&&Directory.EnumerateFiles(recover,"*.json").Any())
            return "Workspace removal is deferred until interrupted edits are recovered.";
        var metadata=Path.Combine(paths.DataDir,"collaboration","candidates");
        var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(metadata))
            foreach(var file in Directory.EnumerateFiles(metadata,"candidate_*.json"))
            {
                var candidate=JsonSerializer.Deserialize<AgentCandidate>(File.ReadAllText(file),AppConfig.JsonOptions)
                    ??throw new IOException("Could not inspect candidate metadata. No workspaces removed.");
                if(candidate.State!="archived")active.Add(candidate.Workspace);
            }
        var removed=pending.Where(p=>!active.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining=pending.Where(p=>active.Contains(p)).ToArray();
        cfg.TrustedWorkspaces=cfg.TrustedWorkspaces.Where(w=>!removed.Contains(w.Path)).ToList();
        if(cfg.DefaultWorkspace is {} current&&removed.Contains(current))cfg.DefaultWorkspace=cfg.TrustedWorkspaces.FirstOrDefault()?.Path;
        cfg.Save(paths);
        if(remaining.Length==0)File.Delete(PendingFile(paths));
        else PortablePaths.AtomicWriteAllText(PendingFile(paths),JsonSerializer.Serialize(remaining,AppConfig.JsonOptions));
        return remaining.Length==0?null:"Some workspace removals remain pending because managed candidates still exist. Archive or reconcile them first.";
    }
}
