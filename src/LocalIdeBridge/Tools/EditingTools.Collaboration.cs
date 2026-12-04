using System.Security.Cryptography;
using LocalIdeBridge.Core;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    private static LoadedTextFile? FindVerifiedPreimage(PortablePaths paths, StateDatabase db,
        string workspace, string relativePath, string sha256)
    {
        if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit)) return null;
        foreach (var edit in db.FindEditPreimages(workspace,relativePath,sha256))
        {
            try
            {
                var path = ResolveBackupPath(paths,edit);
                if (!File.Exists(path) || new FileInfo(path).Length > MaxEditableFileBytes) continue;
                var loaded=LoadTextFile(path);
                if (string.Equals(loaded.Sha256,sha256,StringComparison.OrdinalIgnoreCase)) return loaded;
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (System.Text.DecoderFallbackException) { }
        }
        return null;
    }

    private static bool SameTextStyle(LoadedTextFile a, LoadedTextFile b) =>
        a.EncodingName == b.EncodingName && a.NewLine == b.NewLine && a.EndsWithNewLine == b.EndsWithNewLine;

    private static bool RoundTrips(LoadedTextFile file) =>
        Convert.ToHexStringLower(SHA256.HashData(EncodeText(
            JoinLinesPreservingStyle(file.Lines,file.NewLine,file.EndsWithNewLine),file.Encoding))) == file.Sha256;

    // Partition all three versions at globally unique, unchanged, ordered lines.
    // Each gap may be edited by exactly one side. Multiple independent hunks
    // therefore merge without guessing at repeated anchors or overlapping work.
    // The same algorithm applies an inverse against later edits. O(n) time and
    // bounded by the existing editable-file limit; never writes conflict markers.
    private static bool TryMergeSharedText(LoadedTextFile baseline, LoadedTextFile latest,
        IReadOnlyList<string> proposal, out List<string>? merged)
    {
        merged=null;
        if(!SameTextStyle(baseline,latest)||!RoundTrips(baseline)||!RoundTrips(latest))return false;
        if(baseline.Lines.SequenceEqual(proposal))return false;
        if(baseline.Lines.SequenceEqual(latest.Lines)){merged=proposal.ToList();return true;}

        static Dictionary<string,int> Positions(IReadOnlyList<string> lines)
        {
            var result=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<lines.Count;i++)
                if(!result.TryAdd(lines[i],i))result[lines[i]]=-1;
            return result;
        }
        if(baseline.Lines.Length>150000||latest.Lines.Length>150000||proposal.Count>150000)
            return false; // re-read and perform an explicit fresh edit instead
        var a=Positions(baseline.Lines);
        var b=Positions(latest.Lines);
        var c=Positions(proposal);
        var result=new List<string>(Math.Max(latest.Lines.Length,proposal.Count));
        int startA=0,startB=0,startC=0;
        static bool EqualGap(IReadOnlyList<string> left,int start,int end,IReadOnlyList<string> right,int rstart,int rend)
        {
            if(end-start!=rend-rstart)return false;
            for(int i=0;i<end-start;i++)if(!string.Equals(left[start+i],right[rstart+i],StringComparison.Ordinal))return false;
            return true;
        }
        bool AppendGap(int endA,int endB,int endC)
        {
            bool changedB=!EqualGap(baseline.Lines,startA,endA,latest.Lines,startB,endB);
            bool changedC=!EqualGap(baseline.Lines,startA,endA,proposal,startC,endC);
            if(changedB&&changedC)return false;
            var chosen=changedC?proposal:latest.Lines;
            int from=changedC?startC:startB,to=changedC?endC:endB;
            for(int j=from;j<to;j++)result.Add(chosen[j]);
            return true;
        }
        for(int i=0;i<baseline.Lines.Length;i++)
        {
            var line=baseline.Lines[i];
            if(a[line]!=i||!b.TryGetValue(line,out int bi)||bi<0||!c.TryGetValue(line,out int ci)||ci<0)continue;
            // Reordered common anchors are ambiguous; do not silently relocate edits.
            if(bi<startB||ci<startC||!AppendGap(i,bi,ci))return false;
            result.Add(line);
            startA=i+1;startB=bi+1;startC=ci+1;
        }
        if(!AppendGap(baseline.Lines.Length,latest.Lines.Length,proposal.Count))return false;
        merged=result;return true;
    }
}