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

    private readonly record struct ChangeSpan(int Start,int End,int ReplacementCount)
    {
        public bool Empty => Start == End && ReplacementCount == 0;
    }

    private static ChangeSpan ChangedSpan(IReadOnlyList<string> baseline,IReadOnlyList<string> variant)
    {
        int start=0;
        while(start<baseline.Count && start<variant.Count &&
            string.Equals(baseline[start],variant[start],StringComparison.Ordinal)) start++;
        int end=baseline.Count, variantEnd=variant.Count;
        while(end>start && variantEnd>start &&
            string.Equals(baseline[end-1],variant[variantEnd-1],StringComparison.Ordinal))
        { end--;variantEnd--; }
        return new(start,end,variantEnd-start);
    }

    // Deliberately conservative: two contiguous change regions separated by a
    // unique unchanged anchor. Repeated/ambiguous anchors, overlap and changed
    // encoding/newline conventions require a new read and explicit resolution.
    // This is linear in file size and never inserts conflict markers.
    private static bool TryMergeSharedText(LoadedTextFile baseline, LoadedTextFile latest,
        IReadOnlyList<string> proposal, out List<string>? merged)
    {
        merged=null;
        if (!SameTextStyle(baseline,latest) || !RoundTrips(baseline) || !RoundTrips(latest)) return false;
        var existing=ChangedSpan(baseline.Lines,latest.Lines);
        var incoming=ChangedSpan(baseline.Lines,proposal);
        if (incoming.Empty) return false; // Never attribute a no-op to this agent.
        if (existing.Empty) { merged=proposal.ToList();return true; }

        var existingFirst=existing.End<incoming.Start;
        if (!existingFirst && incoming.End>=existing.Start) return false;

        var earlier=existingFirst?existing:incoming;
        var later=existingFirst?incoming:existing;
        // At least one line in the unchanged gap must unambiguously identify
        // the boundary in all three versions; duplicate lines alone are unsafe.
        var anchors=new HashSet<string>(baseline.Lines[earlier.End..later.Start],StringComparer.Ordinal);
        if (anchors.Count==0) return false;
        void RemoveRepeated(IReadOnlyList<string> lines)
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var line in lines)
                if(anchors.Contains(line) && !seen.Add(line)) anchors.Remove(line);
            anchors.IntersectWith(seen);
        }
        RemoveRepeated(baseline.Lines);
        RemoveRepeated(latest.Lines);
        RemoveRepeated(proposal);
        if(anchors.Count==0) return false;

        var result=new List<string>(Math.Max(latest.Lines.Length,proposal.Count));
        int cursor=0;
        void Append(ChangeSpan span,IReadOnlyList<string> variant)
        {
            while(cursor<span.Start) result.Add(baseline.Lines[cursor++]);
            for(int i=0;i<span.ReplacementCount;i++) result.Add(variant[span.Start+i]);
            cursor=span.End;
        }
        if(existingFirst) { Append(existing,latest.Lines);Append(incoming,proposal); }
        else { Append(incoming,proposal);Append(existing,latest.Lines); }
        while(cursor<baseline.Lines.Length) result.Add(baseline.Lines[cursor++]);
        merged=result;
        return true;
    }
}
