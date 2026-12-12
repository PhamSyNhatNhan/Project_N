using System;
using System.Collections.Generic;

// EN: Placeholder pictures for placeables (Docs/PlaceablePlan.md 6, PL4), drawn by code like the ground placeholders of GS4: flat shapes with a dark outline, straight alpha, RGBA32 rows from the bottom
//     (Texture2D.LoadRawTextureData order). Real art is the user's work; these only let the drawing be checked. Nothing writes them into BaseContent unless the user runs the tool and approves.
// VI: Ảnh tạm cho vật đặt, vẽ bằng mã như ảnh tạm nền GS4. Hình thật là việc của người dùng; chỉ xuất vào BaseContent khi người dùng duyệt.
public static class PNPlaceablePlaceholderArt
{
    public const int PixelsPerMetre = 64;
    public sealed class Recipe
    {
        public string Name;          // file name without .png
        public float Width, Height;  // metres (the look size it is drawn for)
        public Action<Canvas> Draw;
    }

    public sealed class Canvas
    {
        public readonly int Width, Height;
        public readonly byte[] Pixels;
        public Canvas(int width, int height) { Width = width; Height = height; Pixels = new byte[width * height * 4]; }
        // Coordinates in metres from the bottom-left corner.
        public void Fill(Func<float, float, bool> inside, byte r, byte g, byte b, bool outline = true)
        {
            float m = 1f / PixelsPerMetre;
            for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
            {
                float px = (x + .5f) * m, py = (y + .5f) * m;
                if (!inside(px, py)) continue;
                bool edge = outline && (!inside(px - 2 * m, py) || !inside(px + 2 * m, py) || !inside(px, py - 2 * m) || !inside(px, py + 2 * m));
                int i = (y * Width + x) * 4;
                if (edge) { Pixels[i] = (byte)(r * .35f); Pixels[i + 1] = (byte)(g * .35f); Pixels[i + 2] = (byte)(b * .35f); }
                else { Pixels[i] = r; Pixels[i + 1] = g; Pixels[i + 2] = b; }
                Pixels[i + 3] = 255;
            }
        }
        public void Box(float x0, float y0, float x1, float y1, byte r, byte g, byte b) => Fill((x, y) => x >= x0 && x <= x1 && y >= y0 && y <= y1, r, g, b);
        public void Disc(float cx, float cy, float rx, float ry, byte r, byte g, byte b) => Fill((x, y) => Sq((x - cx) / rx) + Sq((y - cy) / ry) <= 1, r, g, b);
        private static float Sq(float v) => v * v;
    }

    public static readonly Recipe[] Base =
    {
        new Recipe { Name = "table", Width = 1.0f, Height = .9f, Draw = c => { c.Box(.08f, 0, .18f, .62f, 120, 82, 52); c.Box(.82f, 0, .92f, .62f, 120, 82, 52); c.Box(0, .58f, 1f, .74f, 168, 118, 74); } },
        new Recipe { Name = "table_dark", Width = 1.0f, Height = .9f, Draw = c => { c.Box(.08f, 0, .18f, .62f, 70, 50, 40); c.Box(.82f, 0, .92f, .62f, 70, 50, 40); c.Box(0, .58f, 1f, .74f, 104, 74, 56); } },
        new Recipe { Name = "cup", Width = .2f, Height = .22f, Draw = c => { c.Box(.03f, 0, .17f, .18f, 236, 236, 228); c.Box(.15f, .06f, .19f, .13f, 236, 236, 228); } },
        new Recipe { Name = "candle", Width = .12f, Height = .3f, Draw = c => { c.Box(.03f, 0, .09f, .2f, 245, 238, 210); c.Disc(.06f, .25f, .025f, .045f, 255, 190, 70); } },
        new Recipe { Name = "tree", Width = 1.6f, Height = 2.6f, Draw = c => { c.Box(.68f, 0, .92f, 1.1f, 110, 76, 48); c.Disc(.8f, 1.7f, .78f, .85f, 86, 150, 82); } },
        new Recipe { Name = "rock", Width = 1.0f, Height = .7f, Draw = c => c.Disc(.5f, .3f, .48f, .32f, 140, 140, 150) },
        new Recipe { Name = "crate", Width = .9f, Height = .9f, Draw = c => { c.Box(.02f, 0, .88f, .86f, 176, 130, 80); c.Box(.08f, .4f, .82f, .46f, 140, 100, 62); } },
        new Recipe { Name = "rug", Width = 1.0f, Height = 1.0f, Draw = c => { c.Box(.02f, .02f, .98f, .98f, 170, 70, 80); c.Box(.18f, .18f, .82f, .82f, 220, 190, 120); } },
        new Recipe { Name = "frame", Width = .5f, Height = .4f, Draw = c => { c.Box(0, 0, .5f, .4f, 150, 110, 60); c.Box(.06f, .06f, .44f, .34f, 120, 170, 210); } },
        new Recipe { Name = "stone_floating", Width = .9f, Height = .6f, Draw = c => { c.Disc(.45f, .32f, .42f, .22f, 150, 150, 170); c.Disc(.45f, .2f, .22f, .16f, 120, 120, 140); } },
        // the test_star sample (a trial of floating decor and falling petals; not the real star room)
        new Recipe { Name = "test_star_stone", Width = .9f, Height = .6f, Draw = c => { c.Disc(.45f, .34f, .42f, .22f, 156, 150, 190); c.Disc(.45f, .2f, .22f, .16f, 118, 112, 160); } },
        new Recipe { Name = "test_star_petal", Width = .12f, Height = .12f, Draw = c => c.Disc(.06f, .06f, .045f, .03f, 255, 183, 213) },
        // four directions of a chair: front, side, back, other side
        new Recipe { Name = "chair_0", Width = .6f, Height = .9f, Draw = c => { c.Box(.06f, 0, .14f, .45f, 120, 82, 52); c.Box(.46f, 0, .54f, .45f, 120, 82, 52); c.Box(0, .4f, .6f, .5f, 168, 118, 74); c.Box(.06f, .5f, .54f, .86f, 150, 104, 66); } },
        new Recipe { Name = "chair_1", Width = .6f, Height = .9f, Draw = c => { c.Box(.1f, 0, .18f, .45f, 120, 82, 52); c.Box(.42f, 0, .5f, .45f, 120, 82, 52); c.Box(.05f, .4f, .55f, .5f, 168, 118, 74); c.Box(.45f, .5f, .55f, .86f, 150, 104, 66); } },
        new Recipe { Name = "chair_2", Width = .6f, Height = .9f, Draw = c => { c.Box(.06f, 0, .14f, .45f, 120, 82, 52); c.Box(.46f, 0, .54f, .45f, 120, 82, 52); c.Box(.04f, .38f, .56f, .88f, 140, 96, 60); } },
        new Recipe { Name = "chair_3", Width = .6f, Height = .9f, Draw = c => { c.Box(.1f, 0, .18f, .45f, 120, 82, 52); c.Box(.42f, 0, .5f, .45f, 120, 82, 52); c.Box(.05f, .4f, .55f, .5f, 168, 118, 74); c.Box(.05f, .5f, .15f, .86f, 150, 104, 66); } },
    };

    public static Recipe Find(string name) { foreach (var r in Base) if (r.Name == name) return r; return null; }

#if UNITY_5_3_OR_NEWER
    // Writes every recipe as `<root>/<folder>/<name>.png`. Returns how many files were written. Used by the tool (into a folder the user picks) and by the checks (into a scratch pack); the caller encodes (the game assembly has no PNG encoder).
    public static int WriteAll(string root, Func<UnityEngine.Texture2D, byte[]> encode, string folder = "things")
    {
        int written = 0;
        foreach (var recipe in Base)
        {
            var bytes = Render(recipe, out int w, out int h);
            var texture = new UnityEngine.Texture2D(w, h, UnityEngine.TextureFormat.RGBA32, false);
            try
            {
                texture.LoadRawTextureData(bytes); texture.Apply(false);
                var path = System.IO.Path.Combine(root, folder, recipe.Name + ".png");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                System.IO.File.WriteAllBytes(path, encode(texture)); written++;
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }
        return written;
    }
#endif

    // The RGBA32 pixels (rows from the bottom) and the size of a recipe.
    public static byte[] Render(Recipe recipe, out int width, out int height)
    {
        width = Math.Max(4, (int)Math.Round(recipe.Width * PixelsPerMetre)); height = Math.Max(4, (int)Math.Round(recipe.Height * PixelsPerMetre));
        var canvas = new Canvas(width, height);
        recipe.Draw(canvas);
        return canvas.Pixels;
    }
}
