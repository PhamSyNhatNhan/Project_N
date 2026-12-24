#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ThreadPriority = System.Threading.ThreadPriority;

// EN: Reads the source pictures of placeables on other threads (Docs/PlaceablePagesPlan.md 4.8, PP3), so the frame only pays for sending pixels to the card. Three kinds of reading: a small picture whole,
//     a large one cut into the cache folder (PNLookCutCache: seconds the first time, a millisecond later), and the pixels one step of a bake needs out of a cut one.
//     The owner (PNPlaceableLooks) looks at Done each frame; nothing here calls back, and nothing here touches Unity's objects.
// VI: Đọc ảnh gốc ở luồng phụ: ảnh nhỏ đọc cả tệp, ảnh to cắt sẵn vào thư mục đệm rồi đọc từng phần.
internal sealed class PNPlaceableLookReading
{
    public byte[] Pixels;          // rented: give it back
    public bool[] Empty;           // which sharp tiles have nothing to show (a whole picture, a cut one)
    public PNLookCut Cut;
    public RectInt Part;           // of a cut picture, in pixels of the level it was read at
    public PNLookCut From;         // the cut picture a part was read from
    public PNLookBlurs Blurs;      // the finished blurry copies, when the folder has them
    public Exception Error;
    private int done;
    public bool Done => Volatile.Read(ref done) != 0;
    internal void End() => Volatile.Write(ref done, 1);
}

public static class PNPlaceableLookReader
{
    public const int LargeSide = 512;                                            // a picture longer than this is cut
    public const long PcCutBytes = 512L << 20, PhoneCutBytes = 128L << 20;       // the cache folder
    private static readonly AutoResetEvent ended = new AutoResetEvent(false);
    private static int reading, cutting, fetching;
    public static int Reading => Volatile.Read(ref reading);
    public static int Cutting => Volatile.Read(ref cutting);
    public static int Fetching => Volatile.Read(ref fetching);
    public static bool Busy => Reading + Cutting + Fetching > 0;
    // Set by a check: another cache folder.
    public static string FolderOverride;
    // The pictures a build for phones brings cut already; a PC cuts them itself, as it must those of a mod. Set by a check: another folder.
    public static string ShippedOverride;
    private static PNLookCutCache cache; private static string cacheFolder;
    public static PNLookCutCache Cache
    {
        get
        {
            string folder = FolderOverride ?? Path.Combine(Application.temporaryCachePath, "PNLookCuts");
            string shipped = ShippedOverride ?? (Application.isMobilePlatform ? Path.Combine(PNPackagedFiles.Root, PNPackagedFiles.CutsFolder) : null);
            if (cache == null || cacheFolder != folder + "|" + shipped) { cacheFolder = folder + "|" + shipped; cache = new PNLookCutCache(folder, Application.isMobilePlatform ? PhoneCutBytes : PcCutBytes, shipped); }
            return cache;
        }
    }

    // ---- finished blurry copies (PNLookBlurStore) ----
    // The Editor keeps none unless a check says where: there the shaders and the inks change under one's hands. A Player's are named after its build.
    public const long PcBlurBytes = 256L << 20, PhoneBlurBytes = 96L << 20;
    public static string BlurFolderOverride;
    private static PNLookBlurStore blurs; private static string blurFolder;
    public static PNLookBlurStore BlurStore
    {
        get
        {
            string folder = BlurFolderOverride ?? (Application.isEditor || !SystemInfo.supportsAsyncGPUReadback ? null : Path.Combine(Application.temporaryCachePath, "PNLookBlurs")); if (folder == null) return null;
            if (blurs == null || blurFolder != folder) { blurFolder = folder; blurs = new PNLookBlurStore(folder, Application.isMobilePlatform ? PhoneBlurBytes : PcBlurBytes); }
            return blurs;
        }
    }
    // Ends with no Blurs when the folder has none.
    internal static PNPlaceableLookReading Fetch(PNLookBlurStore store, string path, string recipe, PNLookTiling tiling) => Start(ref fetching, false, r => r.Blurs = store.Load(path, recipe, tiling), default, () => Interlocked.Decrement(ref fetching));
    internal static void Store(PNLookBlurStore store, string path, string recipe, PNLookBlurs finished) => Task.Run(() =>
    {
        // a card that lost its textures hands back nothing: that must not be kept
        foreach (var tile in finished.Tiles) { if (tile == null) continue; bool any = false; var pixels = tile.Levels[0]; for (int i = 3; i < pixels.Length && !any; i += 4) any = pixels[i] != 0; if (!any) return; }
        try { store.Save(path, recipe, finished); } catch (Exception error) { Debug.LogWarning("The blurry copy of " + path + " could not be kept: " + error.Message); }
    });

    internal static PNPlaceableLookReading Whole(string path, PNLookTiling tiling) => Start(ref reading, false, r =>
    {
        using (var png = new PNPng(path))
        {
            SameSize(png.Width, png.Height, tiling); r.Pixels = Rent(png.Width * png.Height * 4); png.ReadAll(r.Pixels); r.Empty = tiling.EmptyTiles(r.Pixels);
        }
    }, default, EndReading);
    // `spare`: nobody waits for it (a picture cut ahead); the reading may then end with no Cut and no Error.
    internal static PNPlaceableLookReading Cut(string path, PNLookTiling tiling, bool spare, Func<bool> stop)
    {
        var folder = Cache;
        return Start(ref cutting, spare, r =>
        {
            var cut = folder.Open(path, spare, stop); if (cut == null) return;
            try
            {
                SameSize(cut.Width, cut.Height, tiling); r.Empty = new bool[tiling.Count];
                for (int i = 0; i < r.Empty.Length; i++) { var part = tiling.SourcePart(i); r.Empty[i] = !cut.Visible(part.X, part.Y, part.Width, part.Height); }
                r.Cut = cut;
            }
            catch { cut.Dispose(); throw; }
        }, default, () => Interlocked.Decrement(ref cutting));
    }
    internal static PNPlaceableLookReading Part(PNLookCut cut, int level, RectInt part)
    {
        var started = Start(ref reading, false, r => { r.Pixels = Rent(part.width * part.height * 4); cut.Read(level, part.x, part.y, part.width, part.height, r.Pixels); }, part, EndReading);
        started.From = cut; return started;
    }
    private static void SameSize(int width, int height, PNLookTiling tiling) { if (width != tiling.SourceWidth || height != tiling.SourceHeight) throw new InvalidDataException("damaged: it is not the size its header says"); }

    private static readonly Action EndReading = () => Interlocked.Decrement(ref reading);
    private static PNPlaceableLookReading Start(ref int count, bool patient, Action<PNPlaceableLookReading> work, RectInt part, Action discount)
    {
        var r = new PNPlaceableLookReading { Part = part }; Interlocked.Increment(ref count);
        Task.Run(() =>
        {
            var thread = Thread.CurrentThread; var before = ThreadPriority.Normal; bool lowered = false;
            if (patient) try { before = thread.Priority; thread.Priority = ThreadPriority.BelowNormal; lowered = true; } catch (Exception) { }   // not every platform has priorities
            try { work(r); }
            catch (Exception error) { r.Error = error; }
            finally
            {
                if (lowered) try { thread.Priority = before; } catch (Exception) { }
                discount();
                r.End(); ended.Set();
            }
        });
        return r;
    }
    // Sleeps until some reading ended, at most so long.
    internal static void Await(double milliseconds) { if (Busy) ended.WaitOne(Math.Max(1, (int)milliseconds)); }

    // ---- buffers, used again: a part is half a megabyte or more ----
    private const int MostBuffers = 8;
    private static readonly List<byte[]> buffers = new List<byte[]>();
    private static byte[] Rent(int size)
    {
        lock (buffers)
        {
            int best = -1; for (int i = 0; i < buffers.Count; i++) if (buffers[i].Length >= size && buffers[i].Length <= size * 4L && (best < 0 || buffers[i].Length < buffers[best].Length)) best = i;
            if (best >= 0) { var found = buffers[best]; buffers.RemoveAt(best); return found; }
        }
        return new byte[size];
    }
    internal static void Return(byte[] buffer) { if (buffer == null) return; lock (buffers) { if (buffers.Count == MostBuffers) buffers.RemoveAt(0); buffers.Add(buffer); } }
    internal static void Release() { lock (buffers) buffers.Clear(); }
}
#endif
