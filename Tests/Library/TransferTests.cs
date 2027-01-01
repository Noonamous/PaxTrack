using PaxTrack;

internal static partial class LibraryTests
{
    sealed class Observe(Action<BackupProgress> receive) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress current) => receive(current);
    }

    static void CancelTransfers()
    {
        var shelf = new SetLibrary(At("canceled transfers"));
        var set = Populated(shelf);
        shelf.Save(set);
        var baseline = At("verified.paxtrack");
        var target = At("unfinished.paxtrack");
        List<BackupProgress> run = [];
        shelf.Export(set,baseline,CancellationToken.None,new Observe(run.Add));
        Check(run.Count>=3 && run[0].Bytes==0 && run[0].TotalFiles==2, "Missing starting status");
        Check(run[^1].Bytes==run[^1].TotalBytes && run[^1].Files==2 &&
              run[^1].Bytes==2*58+48000*3*4, "Incorrect file or byte counts");
        Check(run.Zip(run.Skip(1),(a,b)=>b.Bytes>=a.Bytes && b.Files>=a.Files).All(x=>x),"Nonmonotone transfer progress");
        var snapshot = File.ReadAllBytes(baseline);
        string[] Files() => Directory.GetFileSystemEntries(scratch,"*",SearchOption.AllDirectories).Order().ToArray();
        string[] contents = Files();
        foreach(bool exporting in new[]{true,false})
        foreach(int phase in new[]{0,1,2})
        {
            using var source = new CancellationTokenSource();
            var callback = new Observe(p=>{
                if(phase switch {0 => p.Bytes==0,1 => p.Bytes>0 && p.Bytes<p.TotalBytes,_ => p.Files==p.TotalFiles})source.Cancel();
            });
            bool canceled=false;
            try{
                if(exporting)shelf.Export(set,target,source.Token,callback);
                else shelf.Import(baseline,source.Token,callback);
            } catch(OperationCanceledException e){ canceled=e.CancellationToken==source.Token; }
            Check(canceled,$"Missing cancellation. Export {exporting}, phase {phase}");
            Check(!File.Exists(target) && contents.SequenceEqual(Files()),"Cancel left a partial backup or staging directory");
            Check(shelf.List().Count==1 && shelf.Open(set.Id).Name==set.Name, "Cancel changed the original");
            Check(File.ReadAllBytes(baseline).AsSpan().SequenceEqual(snapshot),"Cancel damaged an earlier backup");
        }
        run.Clear();
        var restored=shelf.Import(baseline,CancellationToken.None,new Observe(run.Add));
        Check(run[0].Bytes==0 && run[^1].Bytes==run[^1].TotalBytes && run[^1].Files==2, "Import did not finish progress");
        Check(restored.Id!=set.Id && shelf.List().Count==2, "Unable to import after cancellation");
    }
}
