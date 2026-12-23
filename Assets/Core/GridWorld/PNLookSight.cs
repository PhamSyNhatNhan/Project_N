using System;

// EN: Which tiles of placeable pictures a camera sees (Docs/PlaceablePagesPlan.md 4.4, PP3). Pure C#, in the local metres of a grid world.
//     PNLookShown is a thing as its mesh holds it (PNPlaceableLookView.AddQuad): Stand puts a point of its picture where the vertex stage of PN/PlaceableLook puts it. The two must stay the same: PNLookBaseline.Near
//     compares frames drawn from the tiles chosen here with frames that have every tile.
//     Outside says how far a part of a picture lies outside the view, in metres: 0 or less = it may be seen. It is never above 0 for something that is seen (it may be 0 for something just beside
//     the screen). ShadowOutside says the same for the shadow it casts on the ground: a tall building beside the screen may show nothing but that.
// VI: Mảnh nào của hình vật đặt nằm trong khung nhìn. Cùng công thức dựng hình với shader; kết quả là khoảng cách ra ngoài khung nhìn, tính bằng mét.
public struct PNLookShown
{
    public int Picture;                     // by the index PNLookTileCache knows it by
    public float X, Y, Z;                   // where it stands (Y with its lift)
    public float Width, Height;             // metres, without the ink border
    public float Lift, Depth;               // a thing on a top: how high above the ground, and how much further back its support's picture stands
    public float Bob;
    public bool OnTop, Flat, Mirror, Casts;
}

public sealed class PNLookSight
{
    private struct Side { public float X, Y, Z, Far; }
    private readonly Side[] sides = new Side[6];
    private float cos = 1, sin, leanX, leanZ, stretch = 1;
    // How far a shadow lies from its thing per metre of height (_PNShade.xy).
    public float LeanX { get => leanX; set { leanX = value; stretch = 1 + Math.Abs(leanX) + Math.Abs(leanZ); } }
    public float LeanZ { get => leanZ; set { leanZ = value; stretch = 1 + Math.Abs(leanX) + Math.Abs(leanZ); } }
    // Where the middle of the screen meets the ground (at most the far limit away): what is nearer to it loads first.
    public float FocusX { get; private set; }
    public float FocusY { get; private set; }
    public float FocusZ { get; private set; }

    // The camera in the world's own metres: where it is, its forward and up (unit vectors), the tangent of half its vertical angle, width over height, and how near and far it draws.
    // `facingCos`, `facingSin`: how pictures stand up toward it (_PNLookFacing). `flat`: an orthographic camera; `tangent` is then half the height of what it sees, in metres.
    public void Set(float x, float y, float z, float fx, float fy, float fz, float ux, float uy, float uz, float tangent, float aspect, float near, float distance, float facingCos, float facingSin, bool flat = false)
    {
        cos = facingCos; sin = facingSin; float rx = uy * fz - uz * fy, ry = uz * fx - ux * fz, rz = ux * fy - uy * fx, across = tangent * aspect;   // up x forward = right (Unity's handedness)
        if (flat)
        {
            Plane(0, rx, ry, rz, x - rx * across, y - ry * across, z - rz * across); Plane(1, -rx, -ry, -rz, x + rx * across, y + ry * across, z + rz * across);
            Plane(2, ux, uy, uz, x - ux * tangent, y - uy * tangent, z - uz * tangent); Plane(3, -ux, -uy, -uz, x + ux * tangent, y + uy * tangent, z + uz * tangent);
        }
        else
        {
            Plane(0, fx * across + rx, fy * across + ry, fz * across + rz, x, y, z); Plane(1, fx * across - rx, fy * across - ry, fz * across - rz, x, y, z);
            Plane(2, fx * tangent + ux, fy * tangent + uy, fz * tangent + uz, x, y, z); Plane(3, fx * tangent - ux, fy * tangent - uy, fz * tangent - uz, x, y, z);
        }
        Plane(4, fx, fy, fz, x + fx * near, y + fy * near, z + fz * near); Plane(5, -fx, -fy, -fz, x + fx * distance, y + fy * distance, z + fz * distance);
        float along = fy < -1e-4f ? Math.Min(distance, y / -fy) : distance; if (along < near) along = near;
        FocusX = x + fx * along; FocusY = y + fy * along; FocusZ = z + fz * along;
    }
    // The inside of a plane is where n . p >= far.
    private void Plane(int i, float a, float b, float c, float x, float y, float z)
    {
        float length = (float)Math.Sqrt(a * a + b * b + c * c); if (!(length > 0)) throw new ArgumentException("a camera looks somewhere.");
        a /= length; b /= length; c /= length; sides[i] = new Side { X = a, Y = b, Z = c, Far = a * x + b * y + c * z };
    }

    // Where a point of a thing's picture stands: `cx` metres right of the middle, `cy` metres above the bottom.
    public static void Stand(in PNLookShown s, float cx, float cy, float cos, float sin, out float x, out float y, out float z)
    {
        x = s.X + cx;
        if (s.Flat) { y = s.Y + .002f; z = s.Z + cy; return; }
        if (s.OnTop) { y = s.Y - s.Lift + cos * (s.Lift + cy) + .02f * sin; z = s.Z + s.Depth + sin * (s.Lift + cy) - .02f * cos; return; }
        y = s.Y + cos * cy; z = s.Z + sin * cy;
    }

    // How far a part of a picture (metres from its middle and its bottom) lies outside the view. `limit`: who only asks whether it is further away than this gets the first distance that is.
    public float Outside(in PNLookShown s, float left, float right, float bottom, float top, float limit = float.PositiveInfinity)
    {
        Stand(s, left, bottom, cos, sin, out float x, out float y, out float z); float high = top - bottom;
        return Outside(x, y, z, right - left, 0, s.Flat ? 0 : cos * high, s.Flat ? high : sin * high, s.Bob, limit);
    }
    // The same for the shadow of that part.
    public float ShadowOutside(in PNLookShown s, float left, float right, float bottom, float top, float limit = float.PositiveInfinity)
    {
        float high = top - bottom;
        return Outside(s.X + LeanX * (s.Lift + bottom) + left, s.Y - s.Lift + .02f, s.Z + (s.OnTop ? s.Depth : 0) + LeanZ * (s.Lift + bottom), right - left, LeanX * high, 0, LeanZ * high, 0, limit);
    }
    // A quick no for the many things nowhere near the screen: true only when the whole picture and its shadow are further outside than `margin`.
    public bool Beyond(in PNLookShown s, float margin)
    {
        float lift = Math.Abs(s.Lift), most = -(margin + s.Width + (s.Height + lift) * stretch + lift + Math.Abs(s.Depth) + s.Bob + .5f), x = s.X, y = s.Y, z = s.Z;
        foreach (ref readonly var side in sides.AsSpan()) if (side.X * x + side.Y * y + side.Z * z - side.Far < most) return true;
        return false;
    }
    // How far a point of the shadow may at most lie from the same point of the picture.
    public float ShadowReach(in PNLookShown s, float top) => (Math.Abs(s.Lift) + Math.Abs(top)) * stretch + Math.Abs(s.Depth) + s.Bob;
    // A parallelogram: a corner, `wide` metres along x, and (ux, uy, uz) from its bottom to its top. The corner furthest inside a plane counts; the sway up and down adds what it adds along the plane's normal.
    private float Outside(float x, float y, float z, float wide, float ux, float uy, float uz, float bob, float limit)
    {
        float worst = float.NegativeInfinity;
        foreach (ref readonly var side in sides.AsSpan())
        {
            float a = side.X, b = side.Y, c = side.Z, along = a * wide, up = a * ux + b * uy + c * uz, inside = a * x + b * y + c * z - side.Far;
            if (along > 0) inside += along; if (up > 0) inside += up; if (bob > 0) inside += b < 0 ? -b * bob : b * bob;
            if (-inside > worst) { worst = -inside; if (worst > limit) return worst; }
        }
        return worst;
    }
    // The same for a box.
    public float Outside(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        float worst = float.NegativeInfinity;
        foreach (ref readonly var side in sides.AsSpan())
        {
            float inside = side.X * (side.X > 0 ? maxX : minX) + side.Y * (side.Y > 0 ? maxY : minY) + side.Z * (side.Z > 0 ? maxZ : minZ) - side.Far; if (-inside > worst) worst = -inside;
        }
        return worst;
    }
    // From a point of a picture to the middle of the screen's ground.
    public float FromFocus(in PNLookShown s, float cx, float cy)
    {
        Stand(s, cx, cy, cos, sin, out float x, out float y, out float z); x -= FocusX; y -= FocusY; z -= FocusZ; return (float)Math.Sqrt(x * x + y * y + z * z);
    }
}
