using System;
using System.Diagnostics;
using System.IO;
using Xrcade.Cabinets;

const int W = 270, H = 480;
int failed = 0;

if (args.Length == 3)
{
    // Raw RGB file, width, height: prints what is found. For checking real pictures.
    byte[] raw = File.ReadAllBytes(args[0]);
    int w = int.Parse(args[1]), h = int.Parse(args[2]);
    Console.WriteLine(CircleDetector.Find(raw, 3, w, 0, w, h)?.ToString() ?? "no circle");
    return 0;
}

void Expect(string name, byte[] image, PixelCircle? want, int left = 0, int stride = W)
{
    var clock = Stopwatch.StartNew();
    var got = CircleDetector.Find(image, 3, stride, left, W, H);
    bool ok = want is not { } w
        ? got == null
        : got is { } g && Math.Abs(g.X - w.X) < 0.8f && Math.Abs(g.Y - w.Y) < 0.8f && Math.Abs(g.Radius - w.Radius) < 0.8f;
    if (!ok) failed++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {got?.ToString() ?? "none"} ({clock.ElapsedMilliseconds} ms)");
}

byte[] Draw(Func<float, float, bool> lit, int width = W)
{
    var image = new byte[width * H * 3];
    for (int y = 0; y < H; y++)
        for (int x = 0; x < width; x++)
            if (lit(x + 0.5f, y + 0.5f))
                image[(y * width + x) * 3 + 2] = 150;
    return image;
}

bool In(float x, float y, float cx, float cy, float r) => (x - cx) * (x - cx) + (y - cy) * (y - cy) < r * r;
bool Panel(float x, float y) => y > 385 && y < 450 && x > 40 && x < 230 && ((int)x / 6 + (int)y / 9) % 2 == 0;

Expect("circle over the full width", Draw((x, y) => In(x, y, 135, 226, 135)), new(135, 226, 135));
Expect("smaller, off centre", Draw((x, y) => In(x, y, 120, 200, 100)), new(120, 200, 100));
Expect("statistics below", Draw((x, y) => In(x, y, 135, 226, 132) || Panel(x, y)), new(135, 226, 132));
Expect("text above and below", Draw((x, y) => In(x, y, 135, 240, 130) || Panel(x, y) || Panel(x, 480 - y)), new(135, 240, 130));
Expect("dark patches inside", Draw((x, y) => In(x, y, 135, 226, 132) && Math.Sin(x / 9) + Math.Sin(y / 7) > -0.9), new(135, 226, 132));
Expect("upper screen filled", Draw((x, y) => In(x, y, 135, 345, 134) || y < 110), new(135, 345, 134));
Expect("two players, right half", Draw((x, y) => In(x % 270, y, 135, 226, 130), 2 * W), new(135, 226, 130), W, 2 * W);
Expect("black", Draw((_, _) => false), null);
Expect("full picture", Draw((_, _) => true), null);
Expect("rectangle", Draw((x, y) => x > 20 && x < 250 && y > 100 && y < 330), null);
Expect("text only", Draw(Panel), null);

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed;
