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
    private static int reading, cutting;
    public static int Reading => Volatile.Read(ref reading);
    public static int Cutting => Volatile.Read(ref cutting);
    // Set by a check: another cache folder.
    public static string FolderOverride;
    private static PNLookCutCache cache; private static string cacheFolder;
    public static PNLookCutCache Cache
    {
        get
        {
            string folder = FolderOverride ?? Path.Combine(Application.temporaryCachePath, "PNLookCuts");
            if (cache == null || cacheFolder != folder) { cacheFolder = folder; cache = new PNLookCutCache(folder, Application.isMobilePlatform ? PhoneCutBytes : PcCutBytes); }
            return cache;
        }
    }

    internal static PNPlaceableLookReading Whole(string path, PNLookTiling tiling) => Start(false, false, r =>
    {
        using (var png = new PNPng(path))
        {
            SameSize(png.Width, png.Height, tiling); r.Pixels = Rent(png.Width * png.Height * 4); png.ReadAll(r.Pixels); r.Empty = tiling.EmptyTiles(r.Pixels);
        }
    });
    // `spare`: nobody waits for it (a picture cut ahead); the reading may then end with no Cut and no Error.
    internal static PNPlaceableLookReading Cut(string path, PNLookTiling tiling, bool spare, Func<bool> stop)
    {
        var folder = Cache;
        return Start(true, spare, r =>
        {
            var cut = folder.Open(path, spare, stop); if (cut == null) return;
            try
            {
                SameSize(cut.Width, cut.Height, tiling); r.Empty = new bool[tiling.Count];
                for (int i = 0; i < r.Empty.Length; i++) { var part = tiling.SourcePart(i); r.Empty[i] = !cut.Visible(part.X, part.Y, part.Width, part.Height); }
                r.Cut = cut;
            }
            catch { cut.Dispose(); throw; }
        });
    }
    internal static PNPlaceableLookReading Part(PNLookCut cut, int level, RectInt part)
    {
        var started = Start(false, false, r => { r.Pixels = Rent(part.width * part.height * 4); cut.Read(level, part.x, part.y, part.width, part.height, r.Pixels); }, part);
        started.From = cut; return started;
    }
    private static void SameSize(int width, int height, PNLookTiling tiling) { if (width != tiling.SourceWidth || height != tiling.SourceHeight) throw new InvalidDataException("damaged: it is not the size its header says"); }

    private static PNPlaceableLookReading Start(bool cuts, bool patient, Action<PNPlaceableLookReading> work, RectInt part = default)
    {
        var r = new PNPlaceableLookReading { Part = part }; if (cuts) Interlocked.Increment(ref cutting); else Interlocked.Increment(ref reading);
        Task.Run(() =>
        {
            var thread = Thread.CurrentThread; var before = ThreadPriority.Normal; bool lowered = false;
            if (patient) try { before = thread.Priority; thread.Priority = ThreadPriority.BelowNormal; lowered = true; } catch (Exception) { }   // not every platform has priorities
            try { work(r); }
            catch (Exception error) { r.Error = error; }
            finally
            {
                if (lowered) try { thread.Priority = before; } catch (Exception) { }
                if (cuts) Interlocked.Decrement(ref cutting); else Interlocked.Decrement(ref reading);
                r.End(); ended.Set();
            }
        });
        return r;
    }
    // Sleeps until some reading ended, at most so long.
    internal static void Await(double milliseconds) { if (Reading + Cutting > 0) ended.WaitOne(Math.Max(1, (int)milliseconds)); }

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
