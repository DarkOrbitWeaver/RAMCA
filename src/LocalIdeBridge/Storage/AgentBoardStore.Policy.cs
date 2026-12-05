using LocalIdeBridge.Tools;
using LocalIdeBridge.Core;
using Microsoft.Data.Sqlite;
namespace LocalIdeBridge.Storage;

public sealed record AgentPolicy(
    string AgentId,
    long Revision,
    string[] OwnerDenied,
    string[] DirectorDenied,
    bool ShellGranted)
{
    public string[] Denied => OwnerDenied
        .Concat(DirectorDenied)
        .Distinct(StringComparer.Ordinal)
        .Order()
        .ToArray();
}
public sealed partial class AgentBoardStore
{
    public static IReadOnlyList<string> CapabilityGroups { get; } = Array.AsReadOnly(new[]
    {
        "source_read", "source_edit", "git_read", "git_commit", "build_test", "shell",
        "candidate", "integration", "task_admin", "pin_admin", "invite",
        "unassigned_edits", "review_approve", "role_admin", "delete_rename"
    });

    private static AgentPolicy ReadPolicy(SqliteConnection conn, SqliteTransaction? tx, string id)
    {
        using var cmd = Cmd(conn, tx,
            "SELECT revision,owner_denied,director_denied,shell_granted FROM board_policies WHERE agent_id=$id;",
            ("$id", id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return new AgentPolicy(id, 0, [], [], false);

        var ownerDenied = reader.GetString(1).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var directorDenied = reader.GetString(2).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var shellGranted = reader.GetInt64(3) != 0;
        return new AgentPolicy(id, reader.GetInt64(0), ownerDenied, directorDenied, shellGranted);
    }

    public AgentPolicy GetPolicy(string id)
    {
        using var conn = Open();
        return ReadPolicy(conn, null, id);
    }
    public (BoardAgent Agent,AgentPolicy Policy) AuthenticateWithPolicy(BoardRoom room,string id,string credential)
    {
        using var conn=Open();
        var agent=ValidateAgent(conn,null,room.Id,id,credential);
        return (agent,ReadPolicy(conn,null,id));
    }
    public object? PendingNotice(BoardRoom room,string id,string credential)
    {
        using var conn=Open();
        ValidateAgent(conn,null,room.Id,id,credential);
        using var query=Cmd(conn,null,"""
            SELECT a.acknowledged_sequence,e.sequence,e.author_id,e.kind,e.body
            FROM board_agents a JOIN board_events e ON e.room_id=a.room_id
            WHERE a.id=$id AND a.room_id=$room AND e.sequence>a.acknowledged_sequence
                AND (e.target_id IS NULL OR e.target_id=$id OR e.author_id=$id)
            ORDER BY e.sequence LIMIT 1;
            """,("$room",room.Id),("$id",id));
        using var r=query.ExecuteReader();
        if(!r.Read())return null;
        var body=r.GetString(4);
        return new{kind="board_pending",after=r.GetInt64(0),firstPending=new{sequence=r.GetInt64(1),
            author=r.GetString(2),kind=r.GetString(3),body=body.Length>480?body[..480]:body,truncated=body.Length>480},
            next="Read board_sync or agent_resume; acknowledge only fully processed events."};
    }
    // Expired or previous-generation claims never authorize a new mutation.
    // This is a file-tool boundary, not a sandbox around trusted build code.
    public void RequireEditArea(BoardRoom room,string id,string credential,string relativePath)
    {
        using var conn=Open();
        var actor=ValidateAgent(conn,null,room.Id,id,credential);
        if(!ReadPolicy(conn,null,id).Denied.Contains("unassigned_edits"))return;
        var path=WorkAreaPath(room,relativePath);
        using var cmd=Cmd(conn,null,"""
            SELECT work_area,lease_until FROM board_tasks
            WHERE room_id=$room AND owner_id=$id AND owner_generation=$generation AND status='in_progress';
            """,("$room",room.Id),("$id",id),("$generation",actor.Generation));
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            if(reader.IsDBNull(1)||Time(reader.GetString(1))<=DateTimeOffset.UtcNow)continue;
            var area=WorkAreaPath(room,reader.IsDBNull(0)?null:reader.GetString(0));
            if(WorkspaceGuard.IsEqualOrInside(path,area))return;
        }
        throw new UnauthorizedAccessException("Task-scoped editing requires a current claimed work area covering the file.");
    }

    public static string? Capability(ToolDefinition tool,System.Text.Json.Nodes.JsonObject args)
    {
        if (tool.Name == "board_task" && !string.Equals(args.OptionalString("action"), "list", StringComparison.OrdinalIgnoreCase))
            return "task_admin";
        if (tool.Name == "board_pin" && !string.Equals(args.OptionalString("action"), "list", StringComparison.OrdinalIgnoreCase))
            return "pin_admin";
        if (tool.Name == "board_invite")
            return "invite";
        // Shell commands are their own owner/Director-controllable group, separate from build/test.
        if (tool.Name == "run_command")
            return "shell";
        if (tool.Name == "candidate_decide")
            return "review_approve";
        if (tool.Name == "agent_role")
            return "role_admin";
        if (tool.Name == "candidate_integrate" || tool.Name == "candidate_reconcile")
            return "integration";
        if (tool.Name.StartsWith("candidate_", StringComparison.Ordinal))
            return "candidate";

        switch (tool.Category)
        {
            case "editing":
                return tool.IsReadOnly ? "source_read" : "source_edit";
            case "code_intel":
                return tool.Name == "compiler_diagnostics" && !string.Equals(args.OptionalString("mode"), "roslyn", StringComparison.OrdinalIgnoreCase)
                    ? "build_test"
                    : "source_read";
            case "git":
                return tool.IsReadOnly ? "git_read" : "git_commit";
            case "build" or "test" or "execution":
                return "build_test";
            default:
                return tool.Name == "project_context" ? "source_read" : null;
        }
    }
    // Owner and Director restrictions are independent ceilings. Neither role
    // can expand the host's existing execution allowlist. Shell is denied for
    // subagents until the Director sets ShellGranted; the owner cannot grant it.
    public AgentPolicy SetPolicy(BoardRoom room,string target,long expectedRevision,IEnumerable<string> denied,
        string? directorId=null,string? credential=null,bool? allowShell=null)
    {
        var groups = denied.Distinct(StringComparer.Ordinal).Order().ToArray();
        if (groups.Any(g => !CapabilityGroups.Contains(g)))
            throw new ArgumentException("Unknown capability group.");

        lock (_writes)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();

            if (directorId is not null)
            {
                var actor = ValidateAgent(conn, tx, room.Id, directorId, credential ?? "");
                if (actor.Role != "coordinator" || target == actor.Id)
                    throw new UnauthorizedAccessException("Director may restrict other agents only.");
            }

            using (var exists = Cmd(conn, tx,
                "SELECT COUNT(*) FROM board_agents WHERE room_id=$room AND id=$id;",
                ("$room", room.Id), ("$id", target)))
            {
                if (Convert.ToInt64(exists.ExecuteScalar()) != 1)
                    throw new KeyNotFoundException("Agent not in room.");
            }

            var old = ReadPolicy(conn, tx, target);
            if (old.Revision != expectedRevision)
                throw new InvalidOperationException("Policy changed. Read current revision before retrying.");

            // Only the Director layer can change shell approval. The owner layer
            // always keeps whatever the Director last decided.
            var shellGranted = directorId is null ? old.ShellGranted : allowShell ?? old.ShellGranted;
            var next = directorId is null
                ? old with { Revision = old.Revision + 1, OwnerDenied = groups }
                : old with { Revision = old.Revision + 1, DirectorDenied = groups, ShellGranted = shellGranted };

            using (var save = Cmd(conn, tx, """
                INSERT INTO board_policies(agent_id,revision,owner_denied,director_denied,shell_granted) VALUES($id,$rev,$owner,$director,$grant)
                ON CONFLICT(agent_id) DO UPDATE SET revision=excluded.revision,owner_denied=excluded.owner_denied,director_denied=excluded.director_denied,shell_granted=excluded.shell_granted;
                """, ("$id", target), ("$rev", next.Revision), ("$owner", string.Join(',', next.OwnerDenied)), ("$director", string.Join(',', next.DirectorDenied)), ("$grant", next.ShellGranted ? 1 : 0)))
            {
                save.ExecuteNonQuery();
            }

            var eventBody = "Policy revision " + next.Revision +
                ". Effective restrictions: " + string.Join(", ", next.Denied) +
                ". Shell approved: " + (next.ShellGranted ? "yes" : "no");
            using (var ev = Cmd(conn, tx,
                "INSERT INTO board_events(room_id,author_id,target_id,kind,body,created_at) VALUES($room,$author,$target,'decision',$body,$now);",
                ("$room", room.Id), ("$author", directorId ?? "owner"), ("$target", target),
                ("$body", eventBody), ("$now", Utc())))
            {
                ev.ExecuteNonQuery();
            }

            tx.Commit();
            Signal(room.Id);
            return next;
        }
    }
    // Local owner only: revoke credentials and outstanding resume invitations
    // while retaining the durable identity, assigned tasks and edit history.
    public void RevokeAgent(BoardRoom room,string target)
    {
        lock(_writes)
        {
            using var conn=Open();using var tx=conn.BeginTransaction();
            using(var update=Cmd(conn,tx,"UPDATE board_agents SET resume_hash=$hash,generation=generation+1 WHERE room_id=$room AND id=$id;",
                ("$room",room.Id),("$id",target),("$hash",Hash(NewSecret()))))
                if(update.ExecuteNonQuery()!=1)throw new KeyNotFoundException("Agent not in room.");
            using(var revoke=Cmd(conn,tx,"DELETE FROM board_invites WHERE room_id=$room AND target_agent_id=$id AND used_at IS NULL;",
                ("$room",room.Id),("$id",target)))revoke.ExecuteNonQuery();
            using(var ev=Cmd(conn,tx,"INSERT INTO board_events(room_id,author_id,target_id,kind,body,created_at) VALUES($room,'owner',$id,'decision','Owner revoked prior attachment. A new owner invitation is required.',$now);",
                ("$room",room.Id),("$id",target),("$now",Utc())))ev.ExecuteNonQuery();
            using(var reviews=Cmd(conn,tx,"UPDATE board_candidate_reviews SET decision='withdrawn' WHERE reviewer_id=$id;",("$id",target)))reviews.ExecuteNonQuery();
            tx.Commit();Signal(room.Id);
        }
    }

    // Local owner only. Changes role atomically without losing agent identity.
    public void TransferDirector(BoardRoom room,string target)
    {
        lock(_writes)
        {
            using var conn=Open();using var tx=conn.BeginTransaction();
            using(var exists=Cmd(conn,tx,"SELECT COUNT(*) FROM board_agents WHERE room_id=$room AND id=$id;",("$room",room.Id),("$id",target)))
                if(Convert.ToInt64(exists.ExecuteScalar())!=1)throw new KeyNotFoundException("Agent not in room.");
            using(var reviews=Cmd(conn,tx,"UPDATE board_candidate_reviews SET decision='withdrawn' WHERE reviewer_id IN (SELECT id FROM board_agents WHERE room_id=$room AND (role='coordinator' OR id=$id));",("$room",room.Id),("$id",target)))reviews.ExecuteNonQuery();
            using(var demote=Cmd(conn,tx,"UPDATE board_agents SET role='worker' WHERE room_id=$room AND lower(role)='coordinator' AND id<>$id;",("$room",room.Id),("$id",target)))demote.ExecuteNonQuery();
            using(var promote=Cmd(conn,tx,"UPDATE board_agents SET role='coordinator' WHERE room_id=$room AND id=$id;",("$room",room.Id),("$id",target)))promote.ExecuteNonQuery();
            // Earlier unredeemed invitations cannot resurrect old leadership.
            using(var revoke=Cmd(conn,tx,"DELETE FROM board_invites WHERE room_id=$room AND used_at IS NULL;",("$room",room.Id)))revoke.ExecuteNonQuery();
            using(var ev=Cmd(conn,tx,"INSERT INTO board_events(room_id,author_id,kind,body,created_at) VALUES($room,'owner','decision',$body,$now);",("$room",room.Id),("$body","Owner appointed Director: "+target),("$now",Utc())))ev.ExecuteNonQuery();
            tx.Commit();Signal(room.Id);
        }
    }
}
