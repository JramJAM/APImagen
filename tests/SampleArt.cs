using SkiaSharp;

namespace APImagen;

internal static class SampleArt
{
    public static readonly string[] SceneNames =
        ["Alpine Lake", "Beacon Bay", "Coral Dunes", "Island Breeze", "Mist Falls", "Sky Valley"];

    // Matched pairs for the offline gallery. Only the palette changes between the two views.
    public static byte[] Series(int index, bool sunset)
    {
        if (index == 0) return Landscape(sunset);
        using var bitmap = new SKBitmap(800, 600, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        SKColor Ink(string pair) => SKColor.Parse(pair.Split('/')[sunset ? 1 : 0]);
        void Layer(string color, string path, string? bottom = null)
        {
            using var shape = SKPath.ParseSvgPathData(path);
            using var wash = bottom == null ? null : SKShader.CreateLinearGradient(
                new(0, shape.Bounds.Top), new(0, shape.Bounds.Bottom),
                [Ink(color), Ink(bottom)], [0, 1], SKShaderTileMode.Clamp);
            paint.Shader = wash;
            paint.Color = Ink(color);
            canvas.DrawPath(shape, paint);
            paint.Shader = null;
        }

        const string deep = "093D4D/221947", middle = "167585/583975", far = "70BFC7/B875AD";
        const string cream = "FFFBE3/FFE6BA", red = "F74E30/FB5764", gold = "FFC247/FFA36F";
        var (sunX, sunY) = index switch
        {
            1 => (244, 242), 2 => (497, 213), 3 => (317, 255), 4 => (416, 142), 5 => (602, 223),
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        Layer(index == 2 ? "268BC1/4E2B85" : "0877B9/39296F", "M0 0 H800 V228 H0 Z", "82E3EC/C77ABD");
        Layer("82E3EC/C77ABD", "M0 228 H800 V600 H0 Z", "FFF4C5/FFB37F");
        paint.Color = Ink("FFF7C8/FFE7AC").WithAlpha(40);
        canvas.DrawCircle(sunX, sunY, 121, paint);
        paint.Color = Ink("FFF7C8/FFE7AC");
        canvas.DrawCircle(sunX, sunY, 88, paint);
        Layer("E6FCF4/FFC0A9", "M0 142 L75 127 Q120 93 176 123 L278 136 130 137 92 145 H0 Z " +
            "M478 104 L620 90 Q660 70 703 88 L800 67 V98 L695 95 628 107 Z");

        void Sea(int horizon)
        {
            Layer("5DE7D3/F9ABAF", $"M0 {horizon} H800 V600 H0 Z", "006389/473080");
            var wave = new Random(22);
            for (int i = 0; i < 215; i++)
            {
                int y = wave.Next(horizon, 600), x = wave.Next(800);
                bool lit = Math.Abs(x - sunX) < wave.Next(15, 90);
                paint.Color = lit ? Ink(cream).WithAlpha(190) : Ink(i % 2 == 0 ? deep : cream).WithAlpha(56);
                canvas.DrawOval(x, y, wave.Next(6, 45), (y - horizon) / 95f + .6f, paint);
            }
        }

        switch (index)
        {
            case 1: // A striped lighthouse on a rocky headland.
                Layer(far, "M0 219 L90 257 154 315 191 308 321 362 478 348 800 227 V380 H0 Z");
                Sea(375);
                Layer(deep, "M503 365 L529 132 H599 L626 365 Z M504 142 H624 V156 H504 Z M522 138 V83 H606 V138 Z");
                Layer(cream, "M509 365 L533 156 H592 L615 365 Z M531 132 V90 H597 V132 Z");
                Layer(red, "M506 84 L564 44 622 84 Z M527 208 H598 L604 256 H521 Z M515 307 H609 L615 358 H509 Z");
                Layer(deep, "M560 82 H568 V134 H560 Z M554 267 H574 V294 H554 Z M554 167 H574 V193 H554 Z");
                Layer("54AF77/BA668D", "M295 434 L425 354 507 345 663 348 800 298 V600 H457 Z");
                Layer(deep, "M143 600 L206 537 344 484 401 390 523 369 612 422 800 336 V600 Z");
                Layer(middle, "M206 537 L344 484 401 390 523 369 428 446 389 528 Z M612 422 L800 336 667 452 630 526 Z");
                break;
            case 2: // Sandstone towers and wind-carved dunes.
                Layer("CA6451/98507F", "M0 287 L111 271 143 195 155 189 169 118 260 118 276 249 321 270 369 333 " +
                    "572 310 626 262 640 200 680 200 714 298 800 256 V500 H0 Z");
                Layer("F89B53/FC8D85", "M260 118 L276 249 321 270 369 333 232 297 248 239 Z M640 200 L654 272 714 298 680 200 Z");
                Layer("FFDA70/FFAB84", "M0 304 Q156 290 424 402 L800 310 V600 H0 Z", "DF5730/8D3969");
                Layer("FFBF4E/FF8D74", "M0 464 Q232 437 445 355 Q640 280 800 343 V600 H0 Z", "ED643A/A33973");
                Layer("C44438/74346E", "M0 464 Q232 437 445 355 Q511 331 569 321 Q265 469 800 515 V600 H0 Z");
                Layer("7B3038/351F55", "M0 422 Q302 443 473 600 H0 Z M438 600 Q634 490 800 458 V600 Z");
                break;
            case 3: // The beach curves around a turquoise lagoon.
                Layer(far, "M0 264 L111 286 158 331 283 368 H0 Z M800 224 L640 292 602 281 467 367 H800 Z");
                Sea(365);
                Layer("FFDE87/FFA997", "M800 402 Q579 450 684 476 Q760 497 364 520 Q118 540 92 600 H800 Z");
                Layer(deep, "M645 567 Q654 338 501 175 Q688 329 691 567 Z M314 600 Q579 517 800 518 V600 Z");
                Layer("075752/36235B", "M510 178 Q368 66 221 224 Q334 174 369 185 L404 162 399 176 Q449 162 510 178 " +
                    "Q362 177 364 345 L411 270 415 275 Q438 213 510 178 Q480 215 500 305 Q536 236 510 178 " +
                    "Q629 192 725 281 Q682 150 510 178 Q666 105 779 150 Q668 49 510 178 " +
                    "Q557 88 637 46 Q520 33 510 178 Q471 27 327 47 Q435 81 510 178 Z");
                break;
            case 4: // Cascades framed by cliffs and spray.
                Layer(far, "M0 74 L158 140 209 113 393 265 482 234 625 104 800 176 V450 H0 Z");
                Layer(middle, "M0 164 L278 218 552 218 800 118 V480 H0 Z", deep);
                Sea(447);
                Layer("FFFEFA/FFE6CE", "M288 218 H541 Q520 324 563 461 H248 Q300 339 288 218 Z", "93FAF6/DEA5EC");
                Layer("3BC7D3/AE78C6", "M305 218 L323 369 360 218 Z M445 218 L493 420 486 218 Z M400 218 L390 312 380 218 Z");
                Layer("1BA278/92559C", "M0 84 L200 164 255 296 224 333 270 448 H0 Z M800 47 L623 107 565 240 634 434 H800 Z", deep);
                Layer(cream, "M164 466 Q204 418 252 436 Q266 386 345 426 Q406 380 452 431 Q575 399 639 466 Z");
                Layer(deep, "M0 261 L110 340 184 493 326 600 H0 Z M800 265 L704 384 703 454 544 600 H800 Z");
                break;
            case 5: // A striped balloon drifts above rolling fields.
                Layer(far, "M0 216 L204 285 324 242 476 336 664 283 800 316 V600 H0 Z");
                Layer("78C770/B86997", "M0 324 Q162 261 519 450 L800 320 V600 H0 Z");
                Layer("FFCA4B/F69389", "M0 518 Q412 464 600 367 Q734 307 800 328 V600 H0 Z", "E07924/8D4381");
                Layer(middle, "M0 370 Q267 382 647 600 H0 Z");
                Layer(deep, "M800 408 Q565 431 268 600 H800 Z M289 336 H337 L328 381 H298 Z");
                Layer(red, "M280 341 C236 285 150 234 169 148 C197 6 429 6 457 148 C476 234 390 285 346 341 Z");
                Layer(cream, "M294 341 C239 248 168 79 313 42 C235 117 294 279 306 341 Z " +
                    "M332 341 C387 248 458 79 313 42 C391 117 332 279 320 341 Z");
                Layer(gold, "M306 341 C294 279 235 117 313 42 C391 117 332 279 320 341 Z");
                break;
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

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
