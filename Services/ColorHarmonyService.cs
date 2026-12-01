using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TimeWidget.Services;

public sealed record Cam16ColorScheme(
    Color PrimaryAccent,
    Color SecondaryColor,
    Color OnAccentForeground,
    Color AccentText,
    double PrimaryHue,
    double PrimaryChroma,
    double PrimaryTone,
    double SecondaryHue,
    double SecondaryChroma,
    double SecondaryTone,
    double OnAccentContrastRatio,
    double AccentTextOnDarkContrastRatio,
    double HighKeyL75,
    Color ScrimTopColor,
    Color ScrimMidColor,
    Color ScrimBottomColor,
    bool IsMonochromeFallback)
{
    public LinearGradientBrush CreateAlbumDimBrush()
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(ScrimTopColor, 0.0));
        brush.GradientStops.Add(new GradientStop(ScrimMidColor, 0.55));
        brush.GradientStops.Add(new GradientStop(ScrimBottomColor, 1.0));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Material You-inspired CAM16 / HCT (Hue, Chroma, CIELAB Tone) quantizer and harmonizer
/// tuned for translucent dark-glass desktop widgets.
/// </summary>
public static class ColorHarmonyService
{
    public static readonly Color DarkOnAccentColor = Color.FromRgb(0x0E, 0x10, 0x16);
    public static readonly Color LightOnAccentColor = Colors.White;
    public static readonly Color DarkGlassReferenceColor = Color.FromRgb(0x10, 0x12, 0x18);

    private const int SampleDimension = 48;
    private const int MaxClusters = 32;
    private const int HueBinCount = 24;
    private const double HueBinWidth = 360.0 / HueBinCount; // 15°
    private const double MinColorfulChroma = 15.0;
    private const double MinWcagContrast = 4.6;

    private static readonly Cam16ViewingConditions DefaultViewing = Cam16ViewingConditions.CreateDefault();

    public static Cam16ColorScheme ExtractCam16Scheme(BitmapSource source, bool isWallpaper)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.PixelWidth <= 0 || source.PixelHeight <= 0)
        {
            return CreateFallbackScheme(WidgetAppearanceService.CurrentAccentColor, highKeyL75: 35.0, isMonochrome: true);
        }

        List<WeightedPixel> weightedPixels = SampleDownTo48Bgra(source, out double highKeyL75);
        if (weightedPixels.Count == 0)
        {
            return CreateFallbackScheme(WidgetAppearanceService.CurrentAccentColor, highKeyL75, isMonochrome: true);
        }

        List<QuantizedCluster> clusters = QuantizeMedianCutCelebi(weightedPixels, MaxClusters);
        if (clusters.Count == 0)
        {
            return CreateFallbackScheme(WidgetAppearanceService.CurrentAccentColor, highKeyL75, isMonochrome: true);
        }

        double totalWeight = clusters.Sum(c => c.Weight);
        List<HctCluster> hctClusters = new(clusters.Count);
        foreach (QuantizedCluster cluster in clusters)
        {
            RgbToHct(cluster.R, cluster.G, cluster.B, out double h, out double c, out double t);
            double proportion = totalWeight > 0 ? cluster.Weight / totalWeight : 0;
            hctClusters.Add(new HctCluster(cluster.R, cluster.G, cluster.B, h, c, t, proportion));
        }

        List<HctCluster> colorful = hctClusters
            .Where(c => c.Chroma >= MinColorfulChroma && c.Tone >= 5.0 && c.Tone <= 98.5)
            .ToList();

        bool isMonochrome = colorful.Count == 0;
        double selectedHue;
        double rawChroma;
        double rawTone;

        if (isMonochrome)
        {
            // Neutral / grayscale source: inspect subtle residual chroma or fall back to cool slate blue.
            HctCluster? mildest = hctClusters
                .Where(c => c.Chroma >= 6.0)
                .OrderByDescending(c => c.Chroma * c.Proportion)
                .Cast<HctCluster?>()
                .FirstOrDefault();

            selectedHue = mildest is { } m ? m.Hue : 218.0;
            rawChroma = mildest is { } m2 ? Math.Max(22.0, m2.Chroma * 2.0) : 24.0;
            rawTone = 72.0;
        }
        else
        {
            double colorfulTotalProp = colorful.Sum(c => c.Proportion);
            double[] binProp = new double[HueBinCount];
            double[] binChromaAccum = new double[HueBinCount];
            double[] binChromaWeight = new double[HueBinCount];
            double[] binSin = new double[HueBinCount];
            double[] binCos = new double[HueBinCount];
            double[] binToneAccum = new double[HueBinCount];

            foreach (HctCluster c in colorful)
            {
                double normProp = colorfulTotalProp > 0 ? c.Proportion / colorfulTotalProp : 0;
                int bin = NormalizeBin((int)Math.Floor(c.Hue / HueBinWidth));
                double chromaWeight = normProp * (0.35 + 0.65 * Math.Clamp((c.Chroma - MinColorfulChroma) / 55.0, 0.0, 1.0));
                double rad = c.Hue * (Math.PI / 180.0);

                binProp[bin] += normProp;
                binChromaAccum[bin] += c.Chroma * chromaWeight;
                binChromaWeight[bin] += chromaWeight;
                binToneAccum[bin] += c.Tone * chromaWeight;
                binSin[bin] += Math.Sin(rad) * chromaWeight;
                binCos[bin] += Math.Cos(rad) * chromaWeight;
            }

            // Excited 15° hue-proportion scoring across adjacent bins (±15° circular smoothing).
            double[] excitedProp = new double[HueBinCount];
            double maxExcited = 0;
            for (int b = 0; b < HueBinCount; b++)
            {
                int prev = NormalizeBin(b - 1);
                int next = NormalizeBin(b + 1);
                double excited = binProp[b] + 0.5 * (binProp[prev] + binProp[next]);
                excitedProp[b] = excited;
                if (excited > maxExcited) maxExcited = excited;
            }

            int bestBin = 0;
            double bestScore = double.NegativeInfinity;
            for (int b = 0; b < HueBinCount; b++)
            {
                if (binChromaWeight[b] <= 0) continue;

                double proportionScore = maxExcited > 0 ? excitedProp[b] / maxExcited : 0;
                double binAvgChroma = binChromaAccum[b] / binChromaWeight[b];
                double chromaExcitation = Math.Clamp((binAvgChroma - MinColorfulChroma) / 65.0, 0.0, 1.0);

                double score = proportionScore * 0.70 + chromaExcitation * 0.30;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestBin = b;
                }
            }

            // Aggregate winning bin + close neighbors within ±15° for smooth hue centroid.
            double sumSin = 0;
            double sumCos = 0;
            double sumChroma = 0;
            double sumTone = 0;
            double sumW = 0;
            for (int offset = -1; offset <= 1; offset++)
            {
                int nb = NormalizeBin(bestBin + offset);
                double neighborFactor = offset == 0 ? 1.0 : 0.35;
                if (binChromaWeight[nb] <= 0) continue;
                sumSin += binSin[nb] * neighborFactor;
                sumCos += binCos[nb] * neighborFactor;
                sumChroma += binChromaAccum[nb] * neighborFactor;
                sumTone += binToneAccum[nb] * neighborFactor;
                sumW += binChromaWeight[nb] * neighborFactor;
            }

            selectedHue = sumW > 0
                ? NormalizeHue(Math.Atan2(sumSin, sumCos) * (180.0 / Math.PI))
                : (bestBin + 0.5) * HueBinWidth;
            rawChroma = sumW > 0 ? sumChroma / sumW : 52.0;
            rawTone = sumW > 0 ? sumTone / sumW : 68.0;
        }

        // Normalize Primary Accent into expressive Dark-Glass HCT target: Tone ∈ [66, 76], Chroma ∈ [48, 86].
        double targetTone = isWallpaper
            ? Math.Clamp(67.0 + (rawTone / 100.0) * 9.0, 66.0, 76.0)
            : Math.Clamp(66.0 + (rawTone / 100.0) * 10.0, 66.0, 76.0);
        double targetChroma = isMonochrome
            ? Math.Clamp(rawChroma, 18.0, 28.0)
            : Math.Clamp(rawChroma, 48.0, 86.0);

        Color primaryAccent = HctToColor(selectedHue, targetChroma, targetTone);
        RgbToHct(primaryAccent.R, primaryAccent.G, primaryAccent.B, out double pH, out double pC, out double pT);

        // If sRGB gamut at high tone slightly clipped chroma below 48 for colorful sources,
        // try nudging tone slightly lower within [66, 76] to preserve chroma >= 48.
        if (!isMonochrome && pC < 48.0 && targetTone > 66.0)
        {
            Color candidate = HctToColor(selectedHue, targetChroma, 66.0);
            RgbToHct(candidate.R, candidate.G, candidate.B, out double cH, out double cC, out double cT);
            if (cC > pC)
            {
                primaryAccent = candidate;
                pH = cH;
                pC = cC;
                pT = cT;
                targetTone = 66.0;
            }
        }

        // Solve OnAccentForeground (#0E1016 vs #FFFFFF) with strict WCAG >= 4.6:1 check.
        Color onAccent = SolveOnAccentForeground(ref primaryAccent, selectedHue, targetChroma, targetTone, out double onAccentContrast);
        RgbToHct(primaryAccent.R, primaryAccent.G, primaryAccent.B, out pH, out pC, out pT);

        // Harmonized Secondary Jewel Tone: Hue + 26° rotated toward warm/cool harmony, Tone ∈ [54, 64].
        double secondaryTargetHue = NormalizeHue(pH + 26.0);
        double secondaryTargetTone = Math.Clamp(pT - 12.0, 54.0, 64.0);
        double secondaryTargetChroma = isMonochrome
            ? Math.Clamp(pC * 0.95, 16.0, 26.0)
            : Math.Clamp(pC * 0.94, 44.0, 82.0);
        Color secondaryColor = HctToColor(secondaryTargetHue, secondaryTargetChroma, secondaryTargetTone);
        RgbToHct(secondaryColor.R, secondaryColor.G, secondaryColor.B, out double sH, out double sC, out double sT);

        // High-legibility AccentText (Tone >= 78).
        double accentTextTone = Math.Clamp(Math.Max(78.0, pT + 8.0), 78.0, 86.0);
        double accentTextChroma = isMonochrome ? Math.Clamp(pC * 0.8, 12.0, 24.0) : Math.Clamp(pC * 0.78, 32.0, 70.0);
        Color accentText = HctToColor(pH, accentTextChroma, accentTextTone);
        double accentTextContrast = ComputeContrastRatio(accentText, DarkGlassReferenceColor);

        // Adaptive AlbumDimOverlay boost on high-key covers (L*_75 > 62 -> extra scrim up to #D6101218).
        ComputeScrimColors(highKeyL75, out Color scrimTop, out Color scrimMid, out Color scrimBottom);

        return new Cam16ColorScheme(
            PrimaryAccent: primaryAccent,
            SecondaryColor: secondaryColor,
            OnAccentForeground: onAccent,
            AccentText: accentText,
            PrimaryHue: pH,
            PrimaryChroma: pC,
            PrimaryTone: pT,
            SecondaryHue: sH,
            SecondaryChroma: sC,
            SecondaryTone: sT,
            OnAccentContrastRatio: onAccentContrast,
            AccentTextOnDarkContrastRatio: accentTextContrast,
            HighKeyL75: highKeyL75,
            ScrimTopColor: scrimTop,
            ScrimMidColor: scrimMid,
            ScrimBottomColor: scrimBottom,
            IsMonochromeFallback: isMonochrome);
    }

    public static double ComputeRelativeLuminance(Color color)
    {
        double r = SrgbToLinear(color.R / 255.0);
        double g = SrgbToLinear(color.G / 255.0);
        double b = SrgbToLinear(color.B / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    public static double ComputeContrastRatio(Color foreground, Color background)
    {
        double l1 = ComputeRelativeLuminance(foreground);
        double l2 = ComputeRelativeLuminance(background);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static void RgbToHct(byte rByte, byte gByte, byte bByte, out double hue, out double chroma, out double tone)
    {
        double r = SrgbToLinear(rByte / 255.0);
        double g = SrgbToLinear(gByte / 255.0);
        double b = SrgbToLinear(bByte / 255.0);

        double x = 100.0 * (0.41233895 * r + 0.35762064 * g + 0.18051042 * b);
        double y = 100.0 * (0.21260000 * r + 0.71520000 * g + 0.07220000 * b);
        double z = 100.0 * (0.01932141 * r + 0.11916382 * g + 0.95034478 * b);

        tone = LstarFromY(y);
        XyzToCam16(x, y, z, out hue, out chroma, out _);
    }

    public static Color HctToColor(double hue, double chroma, double tone)
    {
        tone = Math.Clamp(tone, 0.0, 100.0);
        hue = NormalizeHue(hue);
        chroma = Math.Max(0.0, chroma);

        if (tone <= 0.01) return Color.FromRgb(0, 0, 0);
        if (tone >= 99.99) return Color.FromRgb(255, 255, 255);

        double targetY = YFromLstar(tone);

        if (chroma < 1e-4)
        {
            byte gray = LinearToSrgbByte(targetY / 100.0);
            return Color.FromRgb(gray, gray, gray);
        }

        if (TrySolveInGamut(hue, chroma, targetY, out Color exact))
        {
            return exact;
        }

        // Binary search maximum achievable sRGB chroma at (hue, tone).
        double lowC = 0.0;
        double highC = chroma;
        Color best = Color.FromRgb(
            LinearToSrgbByte(targetY / 100.0),
            LinearToSrgbByte(targetY / 100.0),
            LinearToSrgbByte(targetY / 100.0));

        for (int i = 0; i < 20; i++)
        {
            double midC = 0.5 * (lowC + highC);
            if (TrySolveInGamut(hue, midC, targetY, out Color candidate))
            {
                best = candidate;
                lowC = midC;
            }
            else
            {
                highC = midC;
            }
        }

        return best;
    }

    private static Color SolveOnAccentForeground(
        ref Color primaryAccent,
        double hue,
        double chroma,
        double tone,
        out double bestContrast)
    {
        double cDark = ComputeContrastRatio(primaryAccent, DarkOnAccentColor);
        double cLight = ComputeContrastRatio(primaryAccent, LightOnAccentColor);
        Color chosen = cDark >= cLight ? DarkOnAccentColor : LightOnAccentColor;
        bestContrast = Math.Max(cDark, cLight);

        if (bestContrast >= MinWcagContrast)
        {
            return chosen;
        }

        // Adjust tone slightly if needed to strictly guarantee WCAG >= 4.6:1.
        for (int step = 1; step <= 12; step++)
        {
            double adjustedTone = cDark >= cLight
                ? Math.Min(82.0, tone + step * 1.5)
                : Math.Max(36.0, tone - step * 1.5);
            Color candidate = HctToColor(hue, chroma, adjustedTone);
            double cD = ComputeContrastRatio(candidate, DarkOnAccentColor);
            double cL = ComputeContrastRatio(candidate, LightOnAccentColor);
            double ratio = Math.Max(cD, cL);
            if (ratio >= MinWcagContrast)
            {
                primaryAccent = candidate;
                bestContrast = ratio;
                return cD >= cL ? DarkOnAccentColor : LightOnAccentColor;
            }
        }

        return chosen;
    }

    private static void ComputeScrimColors(double highKeyL75, out Color top, out Color mid, out Color bottom)
    {
        double t = highKeyL75 > 62.0
            ? Math.Clamp((highKeyL75 - 62.0) / 30.0, 0.0, 1.0)
            : 0.0;

        byte topAlpha = (byte)Math.Round(0x78 + (0xB2 - 0x78) * t);
        byte midAlpha = (byte)Math.Round(0x9E + (0xC6 - 0x9E) * t);
        byte bottomAlpha = (byte)Math.Round(0xC4 + (0xD6 - 0xC4) * t);

        top = Color.FromArgb(topAlpha, 0x10, 0x12, 0x18);
        mid = Color.FromArgb(midAlpha, 0x10, 0x12, 0x18);
        bottom = Color.FromArgb(bottomAlpha, 0x10, 0x12, 0x18);
    }

    private static Cam16ColorScheme CreateFallbackScheme(Color seed, double highKeyL75, bool isMonochrome)
    {
        RgbToHct(seed.R, seed.G, seed.B, out double h, out double c, out double t);
        double targetTone = Math.Clamp(t, 66.0, 76.0);
        double targetChroma = isMonochrome ? 22.0 : Math.Clamp(c, 48.0, 86.0);
        Color primary = HctToColor(h, targetChroma, targetTone);
        Color onAccent = SolveOnAccentForeground(ref primary, h, targetChroma, targetTone, out double onContrast);
        RgbToHct(primary.R, primary.G, primary.B, out double pH, out double pC, out double pT);

        double sHue = NormalizeHue(pH + 26.0);
        double sTone = Math.Clamp(pT - 12.0, 54.0, 64.0);
        Color secondary = HctToColor(sHue, Math.Clamp(pC * 0.94, 18.0, 82.0), sTone);
        RgbToHct(secondary.R, secondary.G, secondary.B, out double sH, out double sC, out double sT);

        Color accentText = HctToColor(pH, Math.Clamp(pC * 0.78, 16.0, 70.0), Math.Max(78.0, pT + 8.0));
        double accentTextContrast = ComputeContrastRatio(accentText, DarkGlassReferenceColor);
        ComputeScrimColors(highKeyL75, out Color scrimTop, out Color scrimMid, out Color scrimBottom);

        return new Cam16ColorScheme(
            primary, secondary, onAccent, accentText,
            pH, pC, pT, sH, sC, sT,
            onContrast, accentTextContrast, highKeyL75,
            scrimTop, scrimMid, scrimBottom, isMonochrome);
    }

    private static List<WeightedPixel> SampleDownTo48Bgra(BitmapSource source, out double highKeyL75)
    {
        BitmapSource scaled = source;
        if (source.PixelWidth != SampleDimension || source.PixelHeight != SampleDimension)
        {
            double scaleX = (double)SampleDimension / source.PixelWidth;
            double scaleY = (double)SampleDimension / source.PixelHeight;
            TransformedBitmap transformed = new(source, new ScaleTransform(scaleX, scaleY));
            transformed.Freeze();
            scaled = transformed;
        }

        BitmapSource bgra = scaled.Format == PixelFormats.Bgra32
            ? scaled
            : new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

        int width = bgra.PixelWidth;
        int height = bgra.PixelHeight;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        Dictionary<uint, int> histogram = new(width * height);
        List<double> tones = new(width * height);

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = row + x * 4;
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];
                byte a = pixels[idx + 3];
                if (a < 128) continue;

                // Quantize slightly to 6-bit/channel only if needed? No, 48x48 <= 2304 pixels, exact RGB keys are tiny!
                uint key = ((uint)r << 16) | ((uint)g << 8) | b;
                histogram.TryGetValue(key, out int count);
                histogram[key] = count + 1;

                double yLin = 100.0 * (
                    0.2126 * SrgbToLinear(r / 255.0) +
                    0.7152 * SrgbToLinear(g / 255.0) +
                    0.0722 * SrgbToLinear(b / 255.0));
                tones.Add(LstarFromY(yLin));
            }
        }

        if (tones.Count > 0)
        {
            tones.Sort();
            int idx75 = (int)Math.Floor(0.75 * (tones.Count - 1));
            highKeyL75 = tones[idx75];
        }
        else
        {
            highKeyL75 = 35.0;
        }

        List<WeightedPixel> result = new(histogram.Count);
        foreach (KeyValuePair<uint, int> kv in histogram)
        {
            byte r = (byte)((kv.Key >> 16) & 0xFF);
            byte g = (byte)((kv.Key >> 8) & 0xFF);
            byte b = (byte)(kv.Key & 0xFF);
            result.Add(new WeightedPixel(r, g, b, kv.Value));
        }

        return result;
    }

    private static List<QuantizedCluster> QuantizeMedianCutCelebi(List<WeightedPixel> points, int maxClusters)
    {
        if (points.Count == 0) return [];

        List<ColorBox> boxes = [new ColorBox(points)];

        while (boxes.Count < maxClusters)
        {
            int bestIndex = -1;
            double bestSplitMetric = 0;

            for (int i = 0; i < boxes.Count; i++)
            {
                ColorBox box = boxes[i];
                if (box.Points.Count <= 1 || box.MaxRange == 0) continue;

                double metric = box.TotalWeight * (double)box.MaxRange;
                if (metric > bestSplitMetric)
                {
                    bestSplitMetric = metric;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0) break;

            ColorBox target = boxes[bestIndex];
            if (!target.TrySplit(out ColorBox left, out ColorBox right))
            {
                break;
            }

            boxes[bestIndex] = left;
            boxes.Add(right);
        }

        int k = boxes.Count;
        double[] centerR = new double[k];
        double[] centerG = new double[k];
        double[] centerB = new double[k];
        for (int i = 0; i < k; i++)
        {
            boxes[i].ComputeCentroid(out centerR[i], out centerG[i], out centerB[i]);
        }

        // Celebi-style weighted K-Means refinement over the median-cut centroids.
        double[] accumR = new double[k];
        double[] accumG = new double[k];
        double[] accumB = new double[k];
        double[] accumW = new double[k];

        for (int iter = 0; iter < 6; iter++)
        {
            Array.Clear(accumR);
            Array.Clear(accumG);
            Array.Clear(accumB);
            Array.Clear(accumW);

            foreach (WeightedPixel p in points)
            {
                int nearest = 0;
                double bestDist = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double dr = p.R - centerR[c];
                    double dg = p.G - centerG[c];
                    double db = p.B - centerB[c];
                    double d2 = dr * dr + dg * dg + db * db;
                    if (d2 < bestDist)
                    {
                        bestDist = d2;
                        nearest = c;
                    }
                }

                accumR[nearest] += p.R * p.Weight;
                accumG[nearest] += p.G * p.Weight;
                accumB[nearest] += p.B * p.Weight;
                accumW[nearest] += p.Weight;
            }

            for (int c = 0; c < k; c++)
            {
                if (accumW[c] > 0)
                {
                    centerR[c] = accumR[c] / accumW[c];
                    centerG[c] = accumG[c] / accumW[c];
                    centerB[c] = accumB[c] / accumW[c];
                }
            }
        }

        List<QuantizedCluster> clusters = new(k);
        for (int c = 0; c < k; c++)
        {
            if (accumW[c] <= 0) continue;
            clusters.Add(new QuantizedCluster(
                (byte)Math.Clamp(Math.Round(centerR[c]), 0, 255),
                (byte)Math.Clamp(Math.Round(centerG[c]), 0, 255),
                (byte)Math.Clamp(Math.Round(centerB[c]), 0, 255),
                accumW[c]));
        }

        return clusters;
    }

    private static bool TrySolveInGamut(double hue, double chroma, double targetY, out Color color)
    {
        // Binary search CAM16 lightness J in [0, 100] so inverse CAM16 produces Y == targetY.
        double lowJ = 0.0;
        double highJ = 100.0;
        double bestR = 0, bestG = 0, bestB = 0;

        for (int i = 0; i < 24; i++)
        {
            double midJ = 0.5 * (lowJ + highJ);
            Cam16ToXyz(midJ, chroma, hue, out double x, out double y, out double z);
            if (y < targetY)
            {
                lowJ = midJ;
            }
            else
            {
                highJ = midJ;
            }

            XyzToLinearRgb(x, y, z, out bestR, out bestG, out bestB);
        }

        const double eps = 1e-3;
        if (bestR >= -eps && bestR <= 1.0 + eps &&
            bestG >= -eps && bestG <= 1.0 + eps &&
            bestB >= -eps && bestB <= 1.0 + eps)
        {
            color = Color.FromRgb(
                LinearToSrgbByte(Math.Clamp(bestR, 0.0, 1.0)),
                LinearToSrgbByte(Math.Clamp(bestG, 0.0, 1.0)),
                LinearToSrgbByte(Math.Clamp(bestB, 0.0, 1.0)));
            return true;
        }

        color = default;
        return false;
    }

    private static void XyzToCam16(double x, double y, double z, out double hue, out double chroma, out double jOut)
    {
        Cam16ViewingConditions vc = DefaultViewing;

        double rT = 0.401288 * x + 0.650173 * y - 0.051461 * z;
        double gT = -0.250268 * x + 1.204414 * y + 0.045854 * z;
        double bT = -0.002079 * x + 0.048952 * y + 0.953127 * z;

        double rD = vc.RgbD0 * rT;
        double gD = vc.RgbD1 * gT;
        double bD = vc.RgbD2 * bT;

        double rAF = Math.Pow(vc.Fl * Math.Abs(rD) / 100.0, 0.42);
        double gAF = Math.Pow(vc.Fl * Math.Abs(gD) / 100.0, 0.42);
        double bAF = Math.Pow(vc.Fl * Math.Abs(bD) / 100.0, 0.42);

        double rA = Math.Sign(rD) * 400.0 * rAF / (rAF + 27.13);
        double gA = Math.Sign(gD) * 400.0 * gAF / (gAF + 27.13);
        double bA = Math.Sign(bD) * 400.0 * bAF / (bAF + 27.13);

        double a = (11.0 * rA + -12.0 * gA + bA) / 11.0;
        double b = (rA + gA - 2.0 * bA) / 9.0;

        double u = (20.0 * rA + 20.0 * gA + 21.0 * bA) / 20.0;
        double p2 = (40.0 * rA + 20.0 * gA + bA) / 20.0;

        double atan2 = Math.Atan2(b, a);
        double atanDegrees = atan2 * (180.0 / Math.PI);
        hue = NormalizeHue(atanDegrees);

        double hueRadians = hue * (Math.PI / 180.0);
        double ac = p2 * vc.Nbb;
        double j = 100.0 * Math.Pow(Math.Max(0.0, ac / vc.Aw), vc.C * vc.Z);
        double eHue = 0.25 * (Math.Cos(hueRadians + 2.0) + 3.8);
        double p1 = (50000.0 / 13.0) * eHue * vc.Nc * vc.Ncb;
        double t = p1 * Math.Sqrt(a * a + b * b) / (u + 0.305);
        double alpha = Math.Pow(Math.Max(0.0, t), 0.9) * Math.Pow(1.64 - Math.Pow(0.29, vc.N), 0.73);
        chroma = alpha * Math.Sqrt(Math.Max(0.0, j) / 100.0);
        jOut = j;
    }

    private static void Cam16ToXyz(double j, double c, double h, out double x, out double y, out double z)
    {
        Cam16ViewingConditions vc = DefaultViewing;
        double alpha = (c == 0.0 || j == 0.0) ? 0.0 : c / Math.Sqrt(j / 100.0);
        double t = Math.Pow(alpha / Math.Pow(1.64 - Math.Pow(0.29, vc.N), 0.73), 1.0 / 0.9);
        double hRad = h * (Math.PI / 180.0);
        double eHue = 0.25 * (Math.Cos(hRad + 2.0) + 3.8);
        double ac = vc.Aw * Math.Pow(j / 100.0, 1.0 / (vc.C * vc.Z));
        double p1 = eHue * (50000.0 / 13.0) * vc.Nc * vc.Ncb;
        double p2 = ac / vc.Nbb;

        double hSin = Math.Sin(hRad);
        double hCos = Math.Cos(hRad);

        double a = 0.0;
        double b = 0.0;
        if (t > 1e-9)
        {
            double r = 23.0 * (p2 + 0.305) * t / (23.0 * p1 + 11.0 * t * hCos + 108.0 * t * hSin);
            a = r * hCos;
            b = r * hSin;
        }

        double rA = (460.0 * p2 + 451.0 * a + 288.0 * b) / 1403.0;
        double gA = (460.0 * p2 - 891.0 * a - 261.0 * b) / 1403.0;
        double bA = (460.0 * p2 - 220.0 * a - 6300.0 * b) / 1403.0;

        double rC = UnadaptComponent(rA, vc.Fl) / vc.RgbD0;
        double gC = UnadaptComponent(gA, vc.Fl) / vc.RgbD1;
        double bC = UnadaptComponent(bA, vc.Fl) / vc.RgbD2;

        x = 1.86206786 * rC - 1.01125463 * gC + 0.14918677 * bC;
        y = 0.38752654 * rC + 0.62144744 * gC - 0.00897398 * bC;
        z = -0.01584150 * rC - 0.03412294 * gC + 1.04996444 * bC;
    }

    private static double UnadaptComponent(double xA, double fl)
    {
        double absXA = Math.Min(399.999, Math.Abs(xA));
        double cBase = Math.Max(0.0, (27.13 * absXA) / (400.0 - absXA));
        return Math.Sign(xA) * (100.0 / fl) * Math.Pow(cBase, 1.0 / 0.42);
    }

    private static void XyzToLinearRgb(double x, double y, double z, out double r, out double g, out double b)
    {
        double xn = x / 100.0;
        double yn = y / 100.0;
        double zn = z / 100.0;

        r = 3.2413774792388685 * xn - 1.5376652402851851 * yn - 0.49885366846268053 * zn;
        g = -0.9691452513005321 * xn + 1.8758853451067872 * yn + 0.04156585616912061 * zn;
        b = 0.05562093689691305 * xn - 0.20395524564742123 * yn + 1.0571799111220335 * zn;
    }

    private static double LstarFromY(double y)
    {
        double fy = LabF(y / 100.0);
        return Math.Clamp(116.0 * fy - 16.0, 0.0, 100.0);
    }

    private static double YFromLstar(double lstar)
    {
        double fy = (lstar + 16.0) / 116.0;
        const double e = 216.0 / 24389.0;
        const double k = 24389.0 / 27.0;
        double yNorm = lstar > k * e ? fy * fy * fy : lstar / k;
        return 100.0 * yNorm;
    }

    private static double LabF(double t)
    {
        const double e = 216.0 / 24389.0;
        const double k = 24389.0 / 27.0;
        return t > e ? Math.Cbrt(t) : (k * t + 16.0) / 116.0;
    }

    private static double SrgbToLinear(double c)
    {
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte LinearToSrgbByte(double linear)
    {
        double clamped = Math.Clamp(linear, 0.0, 1.0);
        double srgb = clamped <= 0.0031308
            ? 12.92 * clamped
            : 1.055 * Math.Pow(clamped, 1.0 / 2.4) - 0.055;
        return (byte)Math.Clamp(Math.Round(srgb * 255.0), 0, 255);
    }

    private static double NormalizeHue(double hue)
    {
        double mod = hue % 360.0;
        return mod < 0 ? mod + 360.0 : mod;
    }

    private static int NormalizeBin(int bin)
    {
        int mod = bin % HueBinCount;
        return mod < 0 ? mod + HueBinCount : mod;
    }

    private readonly record struct WeightedPixel(byte R, byte G, byte B, int Weight);
    private readonly record struct QuantizedCluster(byte R, byte G, byte B, double Weight);
    private readonly record struct HctCluster(byte R, byte G, byte B, double Hue, double Chroma, double Tone, double Proportion);

    private sealed class ColorBox
    {
        public List<WeightedPixel> Points { get; }
        public int TotalWeight { get; }
        public int MaxRange { get; }
        private readonly int _widestChannel;

        public ColorBox(List<WeightedPixel> points)
        {
            Points = points;
            byte minR = 255, maxR = 0;
            byte minG = 255, maxG = 0;
            byte minB = 255, maxB = 0;
            int total = 0;

            foreach (WeightedPixel p in points)
            {
                if (p.R < minR) minR = p.R;
                if (p.R > maxR) maxR = p.R;
                if (p.G < minG) minG = p.G;
                if (p.G > maxG) maxG = p.G;
                if (p.B < minB) minB = p.B;
                if (p.B > maxB) maxB = p.B;
                total += p.Weight;
            }

            TotalWeight = total;
            int rRange = maxR - minR;
            int gRange = maxG - minG;
            int bRange = maxB - minB;

            if (rRange >= gRange && rRange >= bRange)
            {
                MaxRange = rRange;
                _widestChannel = 0;
            }
            else if (gRange >= rRange && gRange >= bRange)
            {
                MaxRange = gRange;
                _widestChannel = 1;
            }
            else
            {
                MaxRange = bRange;
                _widestChannel = 2;
            }
        }

        public bool TrySplit(out ColorBox left, out ColorBox right)
        {
            if (Points.Count <= 1)
            {
                left = this;
                right = this;
                return false;
            }

            List<WeightedPixel> sorted = [.. Points];
            int channel = _widestChannel;
            sorted.Sort((a, b) => channel switch
            {
                0 => a.R.CompareTo(b.R),
                1 => a.G.CompareTo(b.G),
                _ => a.B.CompareTo(b.B)
            });

            int halfWeight = TotalWeight / 2;
            int accum = 0;
            int splitIdx = 1;
            for (int i = 0; i < sorted.Count - 1; i++)
            {
                accum += sorted[i].Weight;
                if (accum >= halfWeight)
                {
                    splitIdx = i + 1;
                    break;
                }
            }

            left = new ColorBox(sorted.GetRange(0, splitIdx));
            right = new ColorBox(sorted.GetRange(splitIdx, sorted.Count - splitIdx));
            return true;
        }

        public void ComputeCentroid(out double r, out double g, out double b)
        {
            double sr = 0, sg = 0, sb = 0;
            double sw = TotalWeight;
            foreach (WeightedPixel p in Points)
            {
                sr += p.R * p.Weight;
                sg += p.G * p.Weight;
                sb += p.B * p.Weight;
            }

            if (sw <= 0)
            {
                r = g = b = 128;
                return;
            }

            r = sr / sw;
            g = sg / sw;
            b = sb / sw;
        }
    }

    private sealed class Cam16ViewingConditions
    {
        public double N { get; init; }
        public double Aw { get; init; }
        public double Nbb { get; init; }
        public double Ncb { get; init; }
        public double C { get; init; }
        public double Nc { get; init; }
        public double RgbD0 { get; init; }
        public double RgbD1 { get; init; }
        public double RgbD2 { get; init; }
        public double Fl { get; init; }
        public double Z { get; init; }

        public static Cam16ViewingConditions CreateDefault()
        {
            const double wx = 95.047;
            const double wy = 100.0;
            const double wz = 108.883;
            double yb = YFromLstar(50.0);
            double la = (200.0 / Math.PI) * (yb / 100.0);

            const double f = 1.0;
            const double c = 0.69;
            const double nc = 1.0;

            double rW = 0.401288 * wx + 0.650173 * wy - 0.051461 * wz;
            double gW = -0.250268 * wx + 1.204414 * wy + 0.045854 * wz;
            double bW = -0.002079 * wx + 0.048952 * wy + 0.953127 * wz;

            double d = Math.Clamp(f * (1.0 - (1.0 / 3.6) * Math.Exp((-la - 42.0) / 92.0)), 0.0, 1.0);
            double rgbD0 = d * (100.0 / rW) + 1.0 - d;
            double rgbD1 = d * (100.0 / gW) + 1.0 - d;
            double rgbD2 = d * (100.0 / bW) + 1.0 - d;

            double k = 1.0 / (5.0 * la + 1.0);
            double k4 = k * k * k * k;
            double k4F = 1.0 - k4;
            double fl = k4 * la + 0.1 * k4F * k4F * Math.Cbrt(5.0 * la);

            double n = yb / 100.0;
            double z = 1.48 + Math.Sqrt(n);
            double nbb = 0.725 / Math.Pow(n, 0.2);
            double ncb = nbb;

            double rAF = Math.Pow(fl * rgbD0 * rW / 100.0, 0.42);
            double gAF = Math.Pow(fl * rgbD1 * gW / 100.0, 0.42);
            double bAF = Math.Pow(fl * rgbD2 * bW / 100.0, 0.42);

            double rA = 400.0 * rAF / (rAF + 27.13);
            double gA = 400.0 * gAF / (gAF + 27.13);
            double bA = 400.0 * bAF / (bAF + 27.13);

            double aw = (2.0 * rA + gA + 0.05 * bA) * nbb;

            return new Cam16ViewingConditions
            {
                N = n,
                Aw = aw,
                Nbb = nbb,
                Ncb = ncb,
                C = c,
                Nc = nc,
                RgbD0 = rgbD0,
                RgbD1 = rgbD1,
                RgbD2 = rgbD2,
                Fl = fl,
                Z = z
            };
        }
    }
}
