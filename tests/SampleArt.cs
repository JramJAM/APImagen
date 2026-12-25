using SkiaSharp;

namespace APImagen;

internal static class SampleArt
{
    // Paired offline fixtures. Share all geometry and keep each layer's randomness independent.
    public static byte[] Landscape(bool twilight)
    {
        const int width = 1200, height = 900, shore = 525;
        using var paint = new SKPaint { IsAntialias = true };
        SKColor Ink(string pair) => SKColor.Parse(pair.Split('/')[twilight ? 1 : 0]);
        static SKShader Wash(float y, float end, SKColor[] colors, float[] stops) =>
            SKShader.CreateLinearGradient(new(0, y), new(0, end), colors, stops, SKShaderTileMode.Clamp);
        void Shape(SKCanvas dc, SKColor color, string path, SKColor? bottom = null)
        {
            using var shape = SKPath.ParseSvgPathData(path);
            using var shader = bottom is SKColor end
                ? Wash(shape.Bounds.Top, shape.Bounds.Bottom, [color, end], [0, 1]) : null;
            paint.Color = color;
            paint.Shader = shader;
            dc.DrawPath(shape, paint);
            paint.Shader = null;
        }

        using var pine = SKPath.ParseSvgPathData("M0,-100 L7,-75 3,-77 11,-61 5,-64 15,-46 8,-49 18,-33 10,-36 " +
            "22,-18 13,-22 25,-6 3,-11 3,0 -3,0 -3,-10 -23,-5 -14,-21 -21,-18 -10,-38 -17,-34 " +
            "-8,-51 -14,-47 -5,-64 -10,-60 -3,-78 -6,-75 Z");
        void Tree(SKCanvas dc, SKColor color, double x, double y, double size)
        {
            dc.Save();
            dc.Translate((float)x, (float)y);
            dc.Scale((float)size / 100);
            paint.Color = color;
            dc.DrawPath(pine, paint);
            dc.Restore();
        }

        using var valley = new SKBitmap(width, shore);
        using (var sky = new SKCanvas(valley))
        {
            using var gradient = Wash(0, shore,
                [Ink("208FC5/302565"), Ink("81D9EA/A469BD"), Ink("CAEDE6/FF8C88"), Ink("FFF2C4/FFD38F")],
                [0, .38f, .68f, 1]);
            paint.Shader = gradient;
            sky.DrawPaint(paint);
            paint.Shader = null;
            if (twilight)
            {
                var stars = new Random(33);
                paint.Color = Ink("FFFFF8/FFF9D7");
                for (int i = 0; i < 115; i++)
                {
                    double r = stars.NextDouble() * 1.7 + .4;
                    sky.DrawCircle(stars.Next(width), stars.Next(220), (float)r, paint);
                }
            }
            var sun = Ink("FFF8CD/FFE9B2");
            paint.Color = sun.WithAlpha(36);
            foreach (int radius in new[] { 142, 106 })
                sky.DrawCircle(820, 247, radius, paint);
            paint.Color = sun;
            sky.DrawCircle(820, 247, 82, paint);
            var cloud = Ink("E0FBF6/FFB699");
            Shape(sky, cloud, "M0 137 Q98 132 126 122 Q188 84 256 117 L345 127 206 129 165 140 0 145 Z");
            Shape(sky, cloud, "M915 181 L999 171 Q1040 145 1103 160 L1200 144 1200 175 1092 171 1051 183 Z");
            Shape(sky, cloud, "M687 282 L809 275 859 264 991 270 933 278 884 277 846 284 Z");

            Shape(sky, Ink("82BBC7/CC7294"), "M0 282 L125 204 270 338 481 237 718 373 781 340 830 352 1016 232 1200 336 V525 H0 Z");
            Shape(sky, Ink("3678A2/754890"),
                "M0 312 L163 252 213 271 336 184 365 185 431 102 488 178 514 189 609 300 645 291 765 397 844 379 1111 234 1200 303 V525 H0 Z",
                Ink("8BCAD0/EB96A0"));
            Shape(sky, Ink("70AFBD/E48295"),
                "M431 102 L488 178 514 189 609 300 645 291 765 397 613 353 566 321 574 350 473 247 509 316 412 239 Z");
            Shape(sky, Ink("BADDE6/DEABCB"),
                "M215 273 L336 184 365 185 431 102 412 239 391 214 336 270 351 226 277 260 306 229 Z");
            Shape(sky, Ink("FFFEEC/FFD8AA"),
                "M336 184 L365 185 431 102 488 178 514 189 573 259 505 216 488 219 453 175 470 217 426 166 399 202 407 168 364 209 Z");
            Shape(sky, Ink("427FA0/945487"), "M1200 284 L1111 234 1098 308 1024 332 960 393 882 413 1200 478 Z");
            Shape(sky, Ink("186486/4E3979"),
                "M0 236 L94 275 177 354 208 352 400 418 453 410 674 481 890 401 1054 380 1200 329 V525 H0 Z",
                Ink("54A3AF/B66998"));

            var forest = Ink("12636B/463569");
            Shape(sky, forest, "M0 333 Q240 462 473 484 L693 516 906 473 1200 371 V525 H0 Z");
            var trees = new Random(4);
            for (int x = 0; x < width; x += 4)
            {
                double t = x / 473d;
                double ground = x switch
                {
                    < 473 => 333 + 258 * t - 107 * t * t,
                    < 693 => 484 + (x - 473) * 32d / 220,
                    < 906 => 516 - (x - 693) * 43d / 213,
                    _ => 473 - (x - 906) * 102d / 294
                };
                double slope = Math.Abs(x - 690) / 690d;
                Tree(sky, forest, x, ground + 5, trees.Next(12, 55) * (.45 + slope));
            }
        }

        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var scene = new SKCanvas(bitmap))
        {
            using var lake = Wash(shore, height, [Ink("58CBCA/FFAB98"), Ink("056B80/462E79")], [0, 1]);
            paint.Shader = lake;
            scene.DrawPaint(paint);
            paint.Shader = null;
            scene.DrawBitmap(valley, 0, 0);
            scene.Save();
            scene.Translate(0, shore * 1.8f);
            scene.Scale(1, -.8f);
            paint.Color = SKColors.White.WithAlpha(110);
            scene.DrawBitmap(valley, 0, 0, paint);
            scene.Restore();

            var water = new Random(8);
            var glint = Ink("C6FFF1/FFCBBC");
            var shadow = Ink("004E78/41266C");
            var gold = Ink("FFF6B5/FFF2BB");
            for (int i = 0; i < 600; i++)
            {
                int y = water.Next(shore, height), x = water.Next(width);
                bool lit = Math.Abs(x - 820) < water.Next(16, 110) && y > 610;
                paint.Color = (lit ? gold : i % 2 == 0 ? glint : shadow).WithAlpha((byte)(lit ? 219 : 59));
                scene.DrawOval(x, y, water.Next(7, 66), (y - shore) / 175f + .5f, paint);
            }

            // Sailboat and its broken reflection.
            Shape(scene, shadow, "M518 682 L640 681 628 690 552 691 561 697 606 701 543 700 Z");
            Shape(scene, Ink("103953/271D4B"), "M521 662 L640 662 620 682 542 682 Z M583 527 H587 V666 H583 Z");
            Shape(scene, Ink("FFF9CE/FFF3C9"), "M578 539 Q536 585 526 654 L578 654 Z");
            Shape(scene, Ink("F85A36/FF7359"), "M591 565 L591 654 632 654 Z M587 528 L615 536 587 541 Z");

            var near = Ink("073E46/201A40");
            Shape(scene, near, "M0 673 L98 712 172 780 249 794 408 860 478 900 H0 Z M1200 720 L1101 771 1003 790 915 878 839 900 H1200 Z");
            foreach (var (x, y, size) in new[] { (42,810,538), (156,798,338), (238,837,211), (312,863,127),
                (1178,812,478), (1080,823,266), (1007,846,169), (958,882,121) })
                Tree(scene, near, x, y, size);
        }

        var pixels = bitmap.GetPixelSpan();
        var paper = new Random(41);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int grain = paper.Next(-4, 5);
            for (int c = i; c < i + 3; c++)
                pixels[c] = (byte)Math.Clamp(pixels[c] + grain, 0, 255);
        }
        bitmap.NotifyPixelsChanged();
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
