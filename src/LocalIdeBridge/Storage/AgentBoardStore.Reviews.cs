using LocalIdeBridge.Core;
using Microsoft.Data.Sqlite;
namespace LocalIdeBridge.Storage;

public sealed record CandidateReviewPolicy(long Revision,int IndependentApprovals,bool RequireQa,bool RequireDirector);
public sealed record CandidateReviewDecision(string ReviewerId,string ReviewerName,string Role,string Commit,string Decision,string Evidence,DateTimeOffset UpdatedAt);

public sealed partial class AgentBoardStore
{
    private static CandidateReviewPolicy ReadReviewPolicy(SqliteConnection conn,SqliteTransaction? tx,string workspace)
    {
        using var cmd=Cmd(conn,tx,"SELECT revision,independent_approvals,require_qa,require_director FROM board_review_policies WHERE workspace=$workspace;",("$workspace",workspace));
        using var r=cmd.ExecuteReader();
        return r.Read()?new(r.GetInt64(0),r.GetInt32(1),r.GetInt64(2)!=0,r.GetInt64(3)!=0):new(0,0,false,false);
    }
    public CandidateReviewPolicy GetReviewPolicy(string workspace)
    {
        using var conn=Open();return ReadReviewPolicy(conn,null,workspace);
    }
    // Local owner only. Revision is a compare-and-swap, not a UI-local setting.
    public CandidateReviewPolicy SetReviewPolicy(BoardRoom room,long revision,int approvals,bool qa,bool director)
    {
        if(approvals is <0 or >2)throw new ArgumentException("Independent approvals must be 0, 1 or 2.");
        lock(_writes)
        {
            using var conn=Open();using var tx=conn.BeginTransaction();
            var old=ReadReviewPolicy(conn,tx,room.Workspace);
            if(old.Revision!=revision)throw new InvalidOperationException("Review policy changed. Read latest revision.");
            var next=new CandidateReviewPolicy(revision+1,approvals,qa,director);
            using(var cmd=Cmd(conn,tx,"""
                INSERT INTO board_review_policies(workspace,revision,independent_approvals,require_qa,require_director)
                VALUES($workspace,$rev,$count,$qa,$director)
                ON CONFLICT(workspace) DO UPDATE SET revision=excluded.revision,independent_approvals=excluded.independent_approvals,
                    require_qa=excluded.require_qa,require_director=excluded.require_director;
                """,("$workspace",room.Workspace),("$rev",next.Revision),("$count",approvals),("$qa",qa?1:0),("$director",director?1:0)))cmd.ExecuteNonQuery();
            using(var ev=Cmd(conn,tx,"INSERT INTO board_events(room_id,author_id,kind,body,created_at) VALUES($room,'owner','decision',$body,$now);",
                ("$room",room.Id),("$body",$"Review policy revision {next.Revision}: {approvals} independent approvals, QA={qa}, Director={director}. Local owner approval is always required."),("$now",Utc())))ev.ExecuteNonQuery();
            tx.Commit();Signal(room.Id);return next;
        }
    }
    public void ChangeMemberRole(BoardRoom room,string target,string role,string? directorId=null,string? credential=null)
    {
        if(role is not ("worker" or "reviewer" or "qa"))throw new ArgumentException("Role must be worker, reviewer or qa. Appoint Director separately.");
        lock(_writes)
        {
            using var conn=Open();using var tx=conn.BeginTransaction();
            if(directorId is not null)
            {
                var actor=ValidateAgent(conn,tx,room.Id,directorId,credential??"");
                if(actor.Role!="coordinator"||actor.Id==target||ReadPolicy(conn,tx,actor.Id).Denied.Contains("role_admin"))
                    throw new UnauthorizedAccessException("Only the Director or local owner can manage member roles.");
            }
            using(var change=Cmd(conn,tx,"UPDATE board_agents SET role=$role WHERE room_id=$room AND id=$id AND role<>'coordinator';",
                ("$role",role),("$room",room.Id),("$id",target)))
                if(change.ExecuteNonQuery()!=1)throw new UnauthorizedAccessException("Unknown agent or current Director; use Director appointment.");
            // Previous pending invitations cannot restore an old role.
            using(var invites=Cmd(conn,tx,"DELETE FROM board_invites WHERE target_agent_id=$id AND used_at IS NULL;",("$id",target)))invites.ExecuteNonQuery();
            using(var reviews=Cmd(conn,tx,"UPDATE board_candidate_reviews SET decision='withdrawn' WHERE reviewer_id=$id;",("$id",target)))reviews.ExecuteNonQuery();
            using(var ev=Cmd(conn,tx,"INSERT INTO board_events(room_id,author_id,target_id,kind,body,created_at) VALUES($room,$author,$id,'decision',$body,$now);",
                ("$room",room.Id),("$author",directorId??"owner"),("$id",target),("$body","Role changed to "+role+"; prior review decisions withdrawn."),("$now",Utc())))ev.ExecuteNonQuery();
            tx.Commit();Signal(room.Id);
        }
    }
    public CandidateReviewDecision RecordCandidateReview(BoardRoom room,string reviewer,string credential,string candidate,string commit,string author,string decision,string evidence)
    {
        if(decision is not ("approve" or "request_changes" or "withdrawn"))throw new ArgumentException("Decision must be approve, request_changes or withdrawn.");
        if(reviewer==author)throw new UnauthorizedAccessException("A submitting agent cannot independently review its own proposal.");
        evidence=_secrets.Redact(Required(evidence,"Review evidence",2000));
        lock(_writes)
        {
            using var conn=Open();using var tx=conn.BeginTransaction();
            var actor=ValidateAgent(conn,tx,room.Id,reviewer,credential);
            if(actor.Role is not ("coordinator" or "reviewer" or "qa")||ReadPolicy(conn,tx,reviewer).Denied.Contains("review_approve"))
                throw new UnauthorizedAccessException("An authorized Director, Reviewer or QA identity is required.");
            using(var cmd=Cmd(conn,tx,"""
                INSERT INTO board_candidate_reviews(candidate_id,commit_sha,reviewer_id,decision,evidence,updated_at)
                VALUES($candidate,$sha,$id,$decision,$evidence,$now)
                ON CONFLICT(candidate_id,commit_sha,reviewer_id) DO UPDATE SET decision=excluded.decision,evidence=excluded.evidence,updated_at=excluded.updated_at;
                """,("$candidate",candidate),("$sha",commit),("$id",reviewer),("$decision",decision),("$evidence",evidence),("$now",Utc())))cmd.ExecuteNonQuery();
            using(var ev=Cmd(conn,tx,"INSERT INTO board_events(room_id,author_id,kind,body,created_at) VALUES($room,$author,'decision',$body,$now);",
                ("$room",room.Id),("$author",reviewer),("$body",$"Candidate {candidate} at {commit}: {decision}. {evidence}"),("$now",Utc())))ev.ExecuteNonQuery();
            tx.Commit();Signal(room.Id);
            return new(reviewer,actor.Name,actor.Role,commit,decision,evidence,DateTimeOffset.UtcNow);
        }
    }
    public IReadOnlyList<CandidateReviewDecision> ListCandidateReviews(string workspace,string candidate,string commit)
    {
        using var conn=Open();
        using var cmd=Cmd(conn,null,"""
            SELECT a.id,a.name,a.role,r.commit_sha,r.decision,r.evidence,r.updated_at
            FROM board_candidate_reviews r JOIN board_agents a ON a.id=r.reviewer_id
            JOIN board_rooms room ON room.id=a.room_id
            WHERE room.workspace=$workspace AND r.candidate_id=$candidate AND r.commit_sha=$sha
            ORDER BY r.updated_at DESC;
            """,("$workspace",workspace),("$candidate",candidate),("$sha",commit));
        using var reader=cmd.ExecuteReader();var result=new List<CandidateReviewDecision>();
        while(reader.Read())result.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),reader.GetString(5),Time(reader.GetString(6))));
        return result;
    }
    public string? ReviewBlocker(string workspace,string candidate,string commit,string author)
    {
        var policy=GetReviewPolicy(workspace);
        var decisions=ListCandidateReviews(workspace,candidate,commit)
            .Where(r=>r.ReviewerId!=author&&r.Role is "coordinator" or "reviewer" or "qa"&&!GetPolicy(r.ReviewerId).Denied.Contains("review_approve")).ToArray();
        if(decisions.Any(r=>r.Decision=="request_changes"))return "An authorized independent reviewer requested changes.";
        var approved=decisions.Where(r=>r.Decision=="approve").ToArray();
        if(approved.Length<policy.IndependentApprovals)return $"Requires {policy.IndependentApprovals} independent approvals; {approved.Length} recorded.";
        if(policy.RequireQa&&!approved.Any(r=>r.Role=="qa"))return "Independent QA approval required.";
        if(policy.RequireDirector&&!approved.Any(r=>r.Role=="coordinator"))return "Independent Director approval required.";
        return null;
    }
}
