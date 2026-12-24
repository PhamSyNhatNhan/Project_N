using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// EN: The folder large source pictures are cut into (PNLookCut; Docs/PlaceablePagesPlan.md 4.8, PP3), so a picture is cut once and not at every start. A file is named after the CONTENT of its picture
//     (PNPng.Fingerprint) and the version of the format: a changed picture is another file, and nothing has to be told apart by dates. The folder never holds more than `most` bytes: what was opened
//     longest ago goes first. It is only a cache: a missing, damaged or deleted file is cut again, and a folder that cannot be written to means the cut picture is kept in memory.
//     A build for phones brings its large pictures cut already (`shipped`, PNLookCutBuild): those are only read, never made, touched or thrown away; one that turns out to be damaged is not looked at again.
//     Every call may come from any thread, and two copies of the game may share the folder.
// VI: Thư mục chứa ảnh gốc to đã cắt sẵn, đặt tên theo nội dung ảnh, có trần dung lượng, bỏ tệp lâu không dùng trước. Mất hay hỏng thì cắt lại. Bản dựng cho điện thoại mang sẵn ảnh đã cắt (chỉ đọc).
public sealed class PNLookCutCache
{
    private readonly string folder, shipped; private readonly long most;
    private readonly HashSet<string> mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase); private readonly Dictionary<string, object> gates = new Dictionary<string, object>(StringComparer.Ordinal);
    private readonly HashSet<string> spoilt = new HashSet<string>(StringComparer.Ordinal);   // damaged files that came with the build
    private readonly object room = new object(); private int made;
    // How many pictures were cut (not merely opened) since this was made.
    public int Made => made;

    public static string NameOf(string png) => PNPng.Fingerprint(png) + "-" + PNLookCut.Version + ".cut";

    public PNLookCutCache(string folder, long most, string shipped = null)
    {
        this.folder = !string.IsNullOrEmpty(folder) ? folder : throw new ArgumentException("a folder is needed.", nameof(folder)); this.most = most > 0 ? most : throw new ArgumentOutOfRangeException(nameof(most)); this.shipped = shipped;
    }

    // Opens the cut copy of a PNG, cutting it first when there is none. `spare`: nobody waits for it; then no file this session uses makes room for it, and null means there is none. `stop`: gives up
    // (OperationCanceledException).
    public PNLookCut Open(string png, bool spare = false, Func<bool> stop = null)
    {
        string name = NameOf(png), path = Path.Combine(folder, name); object gate; var ready = Shipped(name); if (ready != null) return ready;
        lock (gates) if (!gates.TryGetValue(name, out gate)) gates[name] = gate = new object();
        lock (gate)
        {
            var found = Existing(path); if (found != null) { lock (room) mine.Add(path); return found; }
            if (spare && !Room(0, true, path)) return null;
            string draft = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                Directory.CreateDirectory(folder); long length;
                using (var reader = new PNPng(png)) using (var to = new FileStream(draft, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16)) { PNLookCut.Write(reader, to, stop); length = to.Length; }
                System.Threading.Interlocked.Increment(ref made); if (!Room(length, spare, path)) { Delete(draft); return null; }
                try { File.Move(draft, path); } catch (IOException) when (File.Exists(path)) { Delete(draft); }   // another copy of the game was quicker
                lock (room) mine.Add(path);
                return Existing(path) ?? throw new IOException("the cut picture is gone");
            }
            catch (Exception error) when (error is IOException && !(error is FileNotFoundException) || error is UnauthorizedAccessException)
            {
                Delete(draft); if (spare) return null;
                var memory = new MemoryStream(); using (var reader = new PNPng(png)) PNLookCut.Write(reader, memory, stop); return new PNLookCut(memory);
            }
            catch { Delete(draft); throw; }
        }
    }
    // Throws the cut copy of a PNG away (it turned out to be damaged).
    public void Forget(string png) { try { string name = NameOf(png); if (shipped != null) lock (room) if (spoilt.Add(name)) return; Delete(Path.Combine(folder, name)); } catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException) { } }

    private PNLookCut Shipped(string name)
    {
        if (shipped == null) return null; lock (room) if (spoilt.Contains(name)) return null;
        string path = Path.Combine(shipped, name); if (!File.Exists(path)) return null;
        try { return new PNLookCut(path); } catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException) { lock (room) spoilt.Add(name); return null; }
    }
    private static PNLookCut Existing(string path)
    {
        if (!File.Exists(path)) return null;
        try { var cut = new PNLookCut(path); try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { } return cut; }
        catch (InvalidDataException) { Delete(path); return null; }
        catch (IOException) { return null; }
    }
    // Makes room for a file of `length` bytes. False when what may go is not enough.
    private bool Room(long length, bool spare, string keep)
    {
        lock (room)
        {
            length = Math.Max(1, length); if (!Directory.Exists(folder)) return length <= most;
            foreach (var draft in Directory.GetFiles(folder, "*.tmp")) if (DateTime.UtcNow - File.GetLastWriteTimeUtc(draft) > TimeSpan.FromHours(1)) Delete(draft);   // left by a game that was closed
            var files = new DirectoryInfo(folder).GetFiles("*.cut").OrderBy(f => f.LastWriteTimeUtc).ToList(); long used = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                if (used + length <= most) return true;
                if (spare && mine.Contains(file.FullName) || string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                used -= file.Length; Delete(file.FullName);
            }
            return used + length <= most || !spare;
        }
    }
    private static void Delete(string path) { try { File.Delete(path); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { } }
}
