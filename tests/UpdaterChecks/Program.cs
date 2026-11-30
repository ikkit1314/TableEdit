using System.IO.Compression;
using TableEdit;
var root = Path.Combine(Path.GetTempPath(), "TableEdit updater ' checks " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var installed = Path.Combine(root, "installed");
    Directory.CreateDirectory(installed);
    File.WriteAllText(Path.Combine(installed, "user.csv"), "preserved");
    var payload = Path.Combine(root, "payload");
    Directory.CreateDirectory(payload);
    File.Copy(typeof(Updater).Assembly.Location, Path.Combine(payload, "TableEdit.dll"));
    foreach (var name in new[] { "TableEdit.exe", "coreclr.dll", "hostfxr.dll" })
        File.WriteAllText(Path.Combine(payload, name), "fixture");
    var zip = Path.Combine(root, "update.zip");
    ZipFile.CreateFromDirectory(payload, zip);
    var staged = WindowsUpdate.Stage(zip, installed, Updater.Current, default);
    if (File.ReadAllText(Path.Combine(staged, "user.csv")) != "preserved") throw new Exception("User data lost");
    if (!File.Exists(Path.Combine(installed, "user.csv"))) throw new Exception("Installed files touched");
    Directory.Delete(staged, true);
    void Reject(string path, Version version)
    {
        try { WindowsUpdate.Stage(path, installed, version, default); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unsafe update accepted");
    }
    Reject(zip, new Version(99, 0, 0));
    var bad = Path.Combine(root, "unsafe.zip");
    File.Copy(zip, bad);
    using (var archive = ZipFile.Open(bad, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("../escaped.txt").Open())) writer.Write("bad");
    Reject(bad, Updater.Current);
    if (File.Exists(Path.Combine(root, "escaped.txt"))) throw new Exception("Zip escaped staging");
    Console.WriteLine("PASS: stage, preserve data, leave installed files intact, reject version mismatch and traversal");
}
finally { Directory.Delete(root, true); }
