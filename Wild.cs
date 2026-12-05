using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The UFO, the flying carpet, the cardboard box and the sleigh. Their animation runs by the clock, so every picture of it is drawn
// ahead and shown in the place of the game's.
public sealed partial class ItemsMod
{
    private const int Ufo = 8, Carpet = 9, Box = 10, WildTick = 8;  // 130 milliseconds a picture
    private const int TrickPictures = 12, RidingPoses = 9;

    // Pictures for the normal riding poses, as each pose's own phases, and then the B trick's 12 for each view
    private static int Phases(int vehicle) => vehicle switch { Ufo => 3, Carpet => 4, Sleigh => 2, _ => 0 };
    private static int WildCount(int vehicle) => vehicle == Box ? 3 * 4 + 3 * 3 : RidingPoses * Phases(vehicle) + Views * TrickPictures;

    private static readonly string[][] Gull =
    [
        ["KK.......KK", "KWKK.K.KKWK", ".KWWKWKWWK.", "..KWKWKWK..", "...KWYWK...", "....KKK...."],
        ["....KKK....", ".KKKWWWKKK.", "KWWWKWKWWWK", "KKKKWYWKKKK", "....KKK...."],
    ];
    private static readonly (int X, int Y, string[] Rows) SideRug = (1, 21,
    [
        "...KKKKKKKKKKKKKKKKKKKKKKKK...", ".WKYYYYYYYYYYYYYYYYYYYYYYYYKW.", "W.KYRRRRRRRRRRRRRRRRRRRRRRYK.W", ".WKYRNNRRRRRRNNNNRRRRRRNNRYKW.",
        "W.KYRNYNRRRRNYYYYNRRRRNYNRYK.W", ".WKYRNNRRRRRRNNNNRRRRRRNNRYKW.", "W.KYRRRRRRRRRRRRRRRRRRRRRRYK.W", ".WKYYYYYYYYYYYYYYYYYYYYYYYYKW.",
        "..KKKKKKKKKKKKKKKKKKKKKKKKKK..",
    ]);
    private static readonly (int X, int Y, string[] Rows) FrontRug = (6, 18,
    [
        ".W.W.W.W.W.W.W.W.W.W", "KKKKKKKKKKKKKKKKKKKK", "KYYYYYYYYYYYYYYYYYYK", "KYRRRRRRRRRRRRRRRRYK", "KYRNNRRRRRRRRRRNNRYK", "KYRNYNRRRNNRRRNYNRYK",
        "KYRRNRRRNYYNRRRNRRYK", "KYRRRRRNYRRYNRRRRRYK", "KYRRNRRRNYYNRRRNRRYK", "KYRNYNRRRNNRRRNYNRYK", "KYRNNRRRRRRRRRRNNRYK", "KYRRRRRRRRRRRRRRRRYK",
        "KYYYYYYYYYYYYYYYYYYK", "KKKKKKKKKKKKKKKKKKKK", "W.W.W.W.W.W.W.W.W.W.",
    ]);
    private static readonly string[] SideSleigh =
    [
        "......................KKKK..", ".....................KRRRRK.", ".KKK.................KRRRRK.", "KRRRK...............KRRRRRK.", "KRRRRKKKKKKKKKKKKKKKKRRRRRK.",
        ".KYYYYYYYYYYYYYYYYYYYYYYYK..", ".KRRRRRRRRRRRRRRRRRRRRRRRK..", "..KKRRRRRRRRRRRRRRRRRRRKK...", "K..KSKKKKKKKKKKKKKKKKSK...K.", "YKKKSKKKKKKKKKKKKKKKKSKKKKY.",
        ".YYYYYYYYYYYYYYYYYYYYYYYYY..",
    ];
    private static readonly string[] FrontSleigh =
        ["KKKKKKKKKKKKKKKKKK", "KRRRRRRRRRRRRRRRRK", "KYYYYYYYYYYYYYYYYK", "KRRRRRRRRRRRRRRRRK", ".KRRRRRRRRRRRRRRK.", "..KKKKKKKKKKKKKK..", "..YY..........YY..", "..YY..........YY.."];
    private static readonly string[] Present = [".KK.KK.", "KKKYKKK", "KGGYGGK", "KYYYYYK", "KGGYGGK", "KKKKKKK"];
    private static readonly (int X, int Y)[] PresentPath = [(22, 14), (24, 9), (25, 5), (26, 7), (26, 13), (26, 18)];

    /// <summary>A 32x32 picture being drawn, inside the 40x40 one the game draws in, with what each pixel is.</summary>
    private sealed class Canvas(byte[] pixels, Func<char, byte> color)
    {
        public readonly byte[] Pixels = pixels;
        public readonly char[] Kinds = new char[FrameSize * FrameSize];
        private static int At(int x, int y) => (y + Edge) * FrameSize + x + Edge;
        public static bool Fits(int x, int y) => x is >= 0 and < View && y is >= 0 and < View;
        public bool IsEmpty(int x, int y) => !Fits(x, y) || Pixels[At(x, y)] == 0;
        public void Set(int x, int y, char c, bool onlyEmpty = false)
        {
            if (!Fits(x, y) || (onlyEmpty && Pixels[At(x, y)] != 0)) return;
            (Pixels[At(x, y)], Kinds[At(x, y)]) = c == '_' ? ((byte)0, '\0') : (color(c), c);
        }
        public void Put(string[] rows, int left, int top, bool onlyEmpty = false)
        {
            // aislop-ignore-next-line ai-slop/csharp-index-loop -- x and y are where each pixel goes
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] != '.') Set(left + x, top + y, rows[y][x], onlyEmpty);
        }
        public void Clear(Func<int, int, bool> where)
        {
            for (int y = -Edge; y < View + Edge; y++)
                for (int x = -Edge; x < View + Edge; x++)
                    if (where(x, y)) (Pixels[(y + Edge) * FrameSize + x + Edge], Kinds[(y + Edge) * FrameSize + x + Edge]) = ((byte)0, '\0');
        }
        /// <summary>Moves everything up, or down for a negative number.</summary>
        public void Lift(int by)
        {
            byte[] p = [.. Pixels]; char[] k = [.. Kinds];
            Array.Clear(Pixels); Array.Clear(Kinds);
            for (int i = 0; i < p.Length; i++)
            {
                int to = i - by * FrameSize;
                if (to >= 0 && to < p.Length) (Pixels[to], Kinds[to]) = (p[i], k[i]);
            }
        }
        /// <summary>Turns the 32x32 picture a quarter turn counterclockwise, k times.</summary>
        public void Turn(int k)
        {
            for (; k > 0; k--)
            {
                byte[] p = [.. Pixels]; char[] c = [.. Kinds];
                for (int y = 0; y < View; y++)
                    for (int x = 0; x < View; x++) (Pixels[At(y, View - 1 - x)], Kinds[At(y, View - 1 - x)]) = (p[At(x, y)], c[At(x, y)]);
            }
        }
        /// <summary>Light from above, as the other vehicles have: the top of each run of the body is lighter and its lower third darker.</summary>
        public void Shade(char body, Func<int, byte> shade)
        {
            for (int x = 0; x < View; x++)
                for (int y = 0; y < View;)
                {
                    if (Kinds[At(x, y)] != body) { y++; continue; }
                    int end = y;
                    while (end < View && Kinds[At(x, end)] == body) end++;
                    int n = end - y;
                    for (int k = 0; k < n; k++)
                    {
                        int s = k == 0 && n > 1 ? 1 : k == n - 1 && n >= 5 ? 3 : k >= n - Math.Max(1, n / 3) && n >= 3 ? 2 : 0;
                        if (s != 0) Pixels[At(x, y + k)] = shade(s);
                    }
                    y = end;
                }
        }
    }

    /// <summary>The rider in one of the riding poses, without the game's bike.</summary>
    private static void ClearBike(Canvas c, int view, int fromRow = 25) =>
        c.Clear((x, y) => y >= fromRow || (y >= 22 && (view == 1 ? x < 11 + (y == 22 ? 1 : 0) : x is < 9 or > 22)));

    private byte[] PaintWild(Brush b, int vehicle, int pose, int phase, bool isTrick, bool flag = false)
    {
        var p = Me;
        int view = Riding[pose].View;
        ushort body = Body(b);
        var found = new Dictionary<char, byte>();
        byte Color(char k) => k switch
        {
            'p' => p.Leg, 'q' => p.Shoe,
            _ => found.TryGetValue(k, out byte at) ? at : found[k] = Ink(b, k switch
            {
                'K' => VehicleColors[0], 'S' => VehicleColors[1], 'N' => VehicleColors[2], 'W' => VehicleColors[3], 'R' => body,
                'Y' => Rgb(31, 26, 7), 'C' => Jet, 'G' => isTrick && vehicle == Sleigh ? Rgb(9, 22, 11) : Rgb(17, 31, 21), 'T' => Rgb(26, 20, 13), 't' => Rgb(21, 15, 9),
                'b' => Rgb(21, 27, 31), _ => 0,
            }),
        };
        var c = new Canvas([.. p.Riders[pose]], Color);
        int t = phase;
        bool isSide = view == 1;
        void Rider(int up, int fromRow = 25) { ClearBike(c, view, fromRow); c.Lift(up); }

        if (vehicle == Ufo)
        {
            int lift = isTrick ? 5 : 2, beam = isTrick ? (t < 2 ? 0 : Math.Min(t - 1, 5)) : 0, y0 = 20 - lift;
            Rider(lift + 3);
            bool Inside(int x, int y) => Math.Pow((x - 15.5) / 11.5, 2) + Math.Pow((y - (15 - lift)) / 11.0, 2) <= .96;
            c.Clear((x, y) => y >= y0 + 2 || (y < y0 && !Inside(x, y)));  // a tall hat stays inside the dome
            for (int y = 5 - lift; y < y0 + 2; y++)
                for (int x = 0; x < View; x++)
                    if (Inside(x, y))
                    {
                        bool isRim = !(Inside(x + 1, y) && Inside(x - 1, y) && Inside(x, y - 1));
                        c.Set(x, y, isRim ? 'K' : 'b', !isRim);
                    }
            foreach (var (x, y) in new[] { (7, 12), (7, 11), (8, 9), (8, 10), (9, 8) }) c.Set(x, y - lift, 'W');
            char[] lights = [.. new string('S', 26)];
            for (int i = 0; i < 6; i++) lights[2 + i * 4] = "YCG"[(i + t) % 3];
            c.Put([".......KKKKKKKKKKKK.......", "....KKKRRRRRRRRRRRRKKK....", "..KKRRRRRRRRRRRRRRRRRRKK..", "KKRRRRRRRRRRRRRRRRRRRRRRKK",
                "K" + new string(lights, 1, 24) + "K", ".KKNNNNNNNNNNNNNNNNNNNNKK.", "...KKKKKKNNNNNNNNKKKKKK..."], 3, y0);
            c.Shade('R', s => Ink(b, ClothShade(b.Ctx, b.Color, s)));
            if (beam != 0)
            {
                for (int y = y0 + 7; y < View; y++)
                {
                    int w = 3 + (y - y0 - 7) / 2;
                    for (int x = 15 - w; x < 17 + w; x++)
                        if ((x + y + t) % 2 != 0 || x == 15 - w || x == 16 + w) c.Set(x, y, 'G', true);
                }
                c.Put(Gull[t % 2], 10, Math.Max(y0 + 7, 28 - beam));
            }
            else for (int x = 12; x < 20; x++) c.Set(x, y0 + 7, 'G');
        }
        else if (vehicle == Carpet)
        {
            int lift = 3 + (isTrick && t is > 3 and < 8 ? 2 : 0), up = isSide ? 1 : 2;
            Rider(up);
            byte[] rider = [.. c.Pixels]; char[] kinds = [.. c.Kinds];
            c.Clear((_, _) => true);
            var (x0, y0, rows) = isSide ? SideRug : FrontRug;
            // aislop-ignore-next-line ai-slop/csharp-index-loop -- i and j are where each pixel goes
            for (int i = 0; i < rows.Length; i++)
                for (int j = 0; j < rows[i].Length; j++)
                {
                    bool isEnd = j < 5 || j > rows[i].Length - 6;
                    if (rows[i][j] != '.') c.Set(x0 + j, y0 + i + (isEnd ? new[] { 0, 1, 0, -1 }[(t + j / 3) % 4] : 0), rows[i][j]);
                }
            // aislop-ignore-next-line ai-slop/csharp-index-loop -- the rider's pixels and kinds go to the same places in the canvas
            for (int i = 0; i < rider.Length; i++) if (rider[i] != 0) (c.Pixels[i], c.Kinds[i]) = (rider[i], kinds[i]);
            c.Put(isSide ? ["KppppppppK", "KqqpppppqK", ".KKKKKKKK."] : ["KppppppppppK", "KqqppppppqqK", ".KKKKKKKKKK."], isSide ? 11 : 10, 25 - up);
            c.Lift(lift);
            if (isTrick) c.Turn(Math.Max(0, Math.Min(4, t - 3)) % 4);
        }
        else if (vehicle == Sleigh)
        {
            Rider(0);
            if (isSide)
            {
                c.Put(SideSleigh, 2, 21);
                if (t % 2 != 0) { c.Set(4, 28, 'Y'); c.Set(20, 28, 'Y'); }
            }
            else c.Put(FrontSleigh, 7, 24);
            c.Shade('R', s => Ink(b, ClothShade(b.Ctx, b.Color, s)));
            int gift = isTrick && t >= 3 ? (t - 3) % 9 : -1;
            if (gift >= 0) { var (x, y) = PresentPath[Math.Min(gift, 5)]; c.Put(Present, x - 2, y - 3); }
        }
        else // the box: phase is the feet, flag closes the eyes, and in the trick phase 1 is halfway out and 2 out
        {
            int out_ = isTrick ? phase : 0;
            var (a, e) = isSide ? (4, 27) : (6, 25);
            if (out_ != 0) { Rider(9); if (out_ == 1) c.Lift(-5); } else c.Clear((_, _) => true);
            int top = out_ != 0 ? 15 : 11;
            for (int y = top; y < 30; y++)
                for (int x = a; x <= e; x++)
                {
                    bool isEdge = x == a || x == e || y == top || y == 29, isMiddle = Math.Abs(x - (a + e) / 2.0) < 1.6;
                    c.Set(x, y, isEdge ? 'K' : isMiddle && y < top + 6 ? 'R' : x > e - 4 || y > 26 ? 't' : 'T');
                }
            if (out_ != 0)
                for (int i = 0; i < 4; i++)
                    foreach (var (x, s) in new[] { (a - i, 1), (e + i, -1) }) { c.Set(x, top - i / 2, 't'); c.Set(x, top - 1 - i / 2, 'K'); }
            else if (view != 2)
            {
                int x = isSide ? 8 : 11;
                c.Put(flag ? ["KKKKKKKKKK", "KKKKKKKKKK", "KWWKKKKWWK", "KKKKKKKKKK"] : ["KKKKKKKKKK", "KWWKKKKWWK", "KWWKKKKWWK", "KKKKKKKKKK"], x, 18);
            }
            int[] feet = isSide ? [9, 18] : [10, 18];
            for (int k = 0; k < 2; k++)
            {
                if ((phase + k) % 2 != 0 && !isTrick) c.Put(["qqqq", "KKKK"], feet[k], 30);
                else c.Put(["qqqq"], feet[k], 30);
            }
        }
        return c.Pixels;
    }

    /// <summary>Which of the extra pictures to show now, or -1 for the game's own.</summary>
    private static int WildPicture(int vehicle, int image, bool isMoving, int clock, int trickClock)
    {
        int t = clock / WildTick, view = Riding[image].View;
        bool isTrick = image >= RidingPoses;
        if (vehicle == Box)
            return isTrick ? 12 + view * 3 + (trickClock < WildTick ? 1 : 2) : view * 4 + (t % 8 == 5 ? 2 : 0) + (isMoving ? t % 2 : 0);
        int phases = Phases(vehicle), tt = trickClock / WildTick;
        if (!isTrick) return image * phases + t % phases;
        return RidingPoses * phases + view * TrickPictures + (vehicle == Ufo ? Math.Min(tt, TrickPictures - 1) : tt % TrickPictures);
    }

    /// <summary>The extra pictures, in WildPicture's order.</summary>
    private IEnumerable<byte[]> WildPictures(Brush b, int vehicle)
    {
        int[] standing = [0, 2, 1];                                 // the first riding pose of each view
        if (vehicle == Box)
        {
            for (int view = 0; view < Views; view++)
                for (int k = 0; k < 4; k++) yield return PaintWild(b, vehicle, standing[view], k % 2, false, k >= 2);
            for (int view = 0; view < Views; view++)
                for (int k = 0; k < 3; k++) yield return PaintWild(b, vehicle, standing[view], k, k != 0);
            yield break;
        }
        for (int pose = 0; pose < RidingPoses; pose++)
            for (int k = 0; k < Phases(vehicle); k++) yield return PaintWild(b, vehicle, pose, k, false);
        for (int view = 0; view < Views; view++)
            for (int k = 0; k < TrickPictures; k++) yield return PaintWild(b, vehicle, standing[view], k, true);
    }
}
