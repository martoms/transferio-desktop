using Transferio.History;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS: " + name);
}
static void Reject<T>(Action action, string name) where T : Exception
{
    try { action(); }
    catch (T) { Console.WriteLine("PASS: " + name); return; }
    throw new InvalidOperationException(name);
}
var temp = Directory.CreateTempSubdirectory("transferio-history-check-");
var data = Path.Combine(temp.FullName,"app-data");
try
{
    var h = new HistoryStore(data);
    var prefs = new SettingsStore(data);
    Check(h.Load().Count == 0 && !Directory.Exists(data), "missing history never creates files by reading");
    Check(prefs.Load() == new TransferSettings(ThemeMode.System,false,null), "manual acceptance and system theme defaults");
    Check(!prefs.Load().PreferOffline, "first launch offers online pairing");
    prefs.Save(prefs.Load() with { PreferOffline = true });
    Check(new SettingsStore(data).Load().PreferOffline, "explicit offline mode survives relaunch");
    prefs.Save(new TransferSettings());

    var payload="Text from a test\nsecond line\t🙂";
    var t = h.AddText(TransferDirection.Received,payload);
    var source = Path.Combine(temp.FullName,"original.txt");
    var received = Path.Combine(temp.FullName,"downloaded.txt");
    File.WriteAllText(source,"original content");
    File.WriteAllText(received,"downloaded content");
    var sent = h.AddFile(TransferDirection.Sent,"original.txt",16,source);
    var got = h.AddFile(TransferDirection.Received,"downloaded.txt",18,received);
    var restarted=new HistoryStore(data);
    var entries=restarted.Load();
    Check(entries.SequenceEqual(new[] { got,sent,t }) && entries[2].Text==payload && entries[1].LocalPath==source, "typed immutable snapshots persist across restart, newest first");
    Check(!restarted.Remove(Guid.NewGuid()) && restarted.Remove(got.Id) && File.ReadAllText(received)=="downloaded content", "individual remove never deletes a download");
    restarted.Clear();
    Check(restarted.Load().Count==0 && File.ReadAllText(source)=="original content" && File.Exists(received), "confirmed clear changes metadata only");

    foreach(var theme in Enum.GetValues<ThemeMode>()) {
        var setting = new TransferSettings(theme,true,temp.FullName);
        prefs.Save(setting);
        Check(new SettingsStore(data).Load()==setting,"theme and prospective preference survive reload: "+theme);
    }
    Check(h.Load().Count==0,"preferences cannot affect transfer history or any file");
    Reject<ArgumentException>(() => prefs.Save(new((ThemeMode)99)), "invalid theme cannot replace persisted settings");
    Reject<ArgumentException>(() => h.AddText((TransferDirection)99,"no"), "invalid transfer direction");
    Reject<ArgumentException>(() => h.AddText(TransferDirection.Sent,new string('x',HistoryStore.MaximumTextLength+1)), "text bound");
    Reject<ArgumentException>(() => h.AddFile(TransferDirection.Received,"../bad.txt",0), "reject path-like filenames");
    Reject<ArgumentException>(() => h.AddFile(TransferDirection.Received,"bad.txt",-1), "reject negative sizes");
    Reject<ArgumentException>(() => h.AddFile(TransferDirection.Received,"bad.txt",0,"relative/file"), "reject relative native paths");
    if (OperatingSystem.IsWindows())
    {
        Reject<ArgumentException>(() => h.AddFile(TransferDirection.Received,"bad.txt",0,@"C:\normal\NUL.txt"),"reject DOS devices");
        Reject<ArgumentException>(() => h.AddFile(TransferDirection.Received,"bad.txt",0,@"C:\normal\file.txt:stream"),"reject alternate streams");
        Reject<ArgumentException>(() => prefs.Save(new(DownloadDirectory:@"\\server\share")),"reject UNC receive folder");
    }

    for (int i=0; i<HistoryStore.Capacity+5; i++) h.AddFile(TransferDirection.Sent,"fixture-"+i+".txt",i);
    entries = new HistoryStore(data).Load();
    Check(entries.Count==HistoryStore.Capacity && entries[0].SizeBytes==HistoryStore.Capacity+4 && entries[^1].SizeBytes==5,
          "bounded oldest-first eviction across store instances");
    h.Clear();
    await Task.WhenAll(Enumerable.Range(0,12).Select(i=>Task.Run(() =>
        new HistoryStore(data).AddText(TransferDirection.Sent,"Fixture "+i))));
    Check(h.Load().Count==12 && !Directory.EnumerateFiles(data,"*.tmp").Any(), "concurrent writers preserve complete entries and clean up temporary files");
    var historyPath=Path.Combine(data,"history.json");
    File.WriteAllText(historyPath,"partial fake data");
    Reject<InvalidDataException>(() => h.Load(),"bad disk data is reported");
    Reject<InvalidDataException>(() => h.AddText(TransferDirection.Sent,"can't silently discard"),"bad disk data cannot be silently replaced by add");
    Check(File.ReadAllText(historyPath)=="partial fake data","bad disk data left intact until explicit reset");
    h.Clear();
    Check(h.Load().Count==0 && File.Exists(received), "explicit reset repairs metadata without touching files");
}
finally { temp.Delete(recursive:true); }
