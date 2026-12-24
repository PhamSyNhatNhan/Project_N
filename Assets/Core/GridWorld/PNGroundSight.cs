using System;

// EN: The piece of floor a view shows: four corners, in metres from the point the view looks at (Docs/PlaceablePagesPlan.md 18). A long screen seen from afar shows more to the sides than the ring of chunks around that
//     point holds, and a box test against the camera's planes also says yes to what lies past a corner. Pure, checked without Unity.
// VI: Phần nền mà màn hình thật sự thấy (tứ giác trên mặt đất, tính từ điểm đang nhìn): dùng để biết khu nền nào phải có ảnh.
public readonly struct PNGroundSight
{
    private readonly float x0, z0, x1, z1, x2, z2, x3, z3;
    public bool IsEmpty => x0 == x2 && z0 == z2 && x1 == x3 && z1 == z3;
    // The corners in order around the piece, either way round.
    public PNGroundSight(float x0, float z0, float x1, float z1, float x2, float z2, float x3, float z3)
    {
        foreach (float v in new[] { x0, z0, x1, z1, x2, z2, x3, z3 }) if (float.IsNaN(v) || float.IsInfinity(v)) throw new ArgumentException("A sight needs four finite corners.");
        this.x0 = x0; this.z0 = z0; this.x1 = x1; this.z1 = z1; this.x2 = x2; this.z2 = z2; this.x3 = x3; this.z3 = z3;
    }

    // Whether any of the rectangle (metres from the same point) shows, or comes within `margin` of it.
    public bool Shows(float fromX, float fromZ, float toX, float toZ, float margin = 0)
    {
        if (IsEmpty) return false; fromX -= margin; fromZ -= margin; toX += margin; toZ += margin;
        if (Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)) < fromX || Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)) > toX || Math.Max(Math.Max(z0, z1), Math.Max(z2, z3)) < fromZ || Math.Min(Math.Min(z0, z1), Math.Min(z2, z3)) > toZ) return false;
        return !(Apart(x0, z0, x1, z1, fromX, fromZ, toX, toZ) || Apart(x1, z1, x2, z2, fromX, fromZ, toX, toZ) || Apart(x2, z2, x3, z3, fromX, fromZ, toX, toZ) || Apart(x3, z3, x0, z0, fromX, fromZ, toX, toZ));
    }
    // Whether the side a-b has the whole rectangle on one hand and the whole piece on the other.
    private bool Apart(float ax, float az, float bx, float bz, float fromX, float fromZ, float toX, float toZ)
    {
        float nx = bz - az, nz = ax - bx; if (nx == 0 && nz == 0) return false; float at = nx * ax + nz * az;
        float a = nx * x0 + nz * z0, b = nx * x1 + nz * z1, c = nx * x2 + nz * z2, d = nx * x3 + nz * z3, least = Math.Min(Math.Min(a, b), Math.Min(c, d)), most = Math.Max(Math.Max(a, b), Math.Max(c, d));
        float low = nx * (nx > 0 ? fromX : toX) + nz * (nz > 0 ? fromZ : toZ), high = nx * (nx > 0 ? toX : fromX) + nz * (nz > 0 ? toZ : fromZ);
        return low > most || high < least;
    }
}
