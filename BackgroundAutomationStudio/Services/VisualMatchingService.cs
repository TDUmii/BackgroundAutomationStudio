using System.Buffers;
using System.Runtime.InteropServices;
using BackgroundAutomationStudio.Models;
using OpenCvSharp;
using static BackgroundAutomationStudio.Services.VisionImage;

namespace BackgroundAutomationStudio.Services;

public sealed record VisualMatchResult(bool Found, int CenterX, int CenterY, double Similarity, int Width, int Height)
{
    public static VisualMatchResult NotFound { get; } = new(false, 0, 0, 0, 0, 0);
    public MatchObservation? Observation { get; init; }
    internal (int Width, int Height, long ReadyAt)? SourceFrame { get; init; }
    internal bool CoversClient((int Width, int Height) size) =>
        SourceFrame is not { } frame || (frame.Width, frame.Height) == size;

    internal VisualMatchResult FromFrame(CapturedPixels frame) => this with
    {
        SourceFrame = (frame.Image.Width, frame.Image.Height, frame.ReadyAt)
    };

    // Evidence is per frame. Keep the original six-field value semantics for consumers that
    // compare an empty result with NotFound. Never attach mutable state to the shared sentinel.
    public bool Equals(VisualMatchResult? other) => other != null && Found == other.Found &&
        CenterX == other.CenterX && CenterY == other.CenterY && Similarity.Equals(other.Similarity) &&
        Width == other.Width && Height == other.Height;
    public override int GetHashCode() => HashCode.Combine(Found, CenterX, CenterY, Similarity, Width, Height);
}

public interface IVisualMatchingService
{
    VisualMatchResult Find(IntPtr hwnd, byte[] templatePng, int regionX, int regionY, int regionWidth, int regionHeight, double threshold);
    VisualMatchResult FindColor(IntPtr hwnd, string colorHex, int tolerance, int minimumPixels, int regionX, int regionY, int regionWidth, int regionHeight);

    VisualMatchResult Find(IntPtr hwnd, byte[] templatePng, int regionX, int regionY, int regionWidth, int regionHeight, double threshold,
        CancellationToken cancellationToken, double templateScaleX = 1, double templateScaleY = 1) =>
        Find(hwnd, templatePng, regionX, regionY, regionWidth, regionHeight, threshold);

    VisualMatchResult FindColor(IntPtr hwnd, string colorHex, int tolerance, int minimumPixels, int regionX, int regionY, int regionWidth, int regionHeight,
        CancellationToken cancellationToken) => FindColor(hwnd, colorHex, tolerance, minimumPixels, regionX, regionY, regionWidth, regionHeight);
}

public sealed class VisualMatchingService : IVisualMatchingService
{
    private static readonly double[] Scales = [1.0, 0.9, 1.1, 0.8, 1.2];

    private readonly Func<IntPtr, CancellationToken, Task<CapturedPixels>> _capture;

    public VisualMatchingService() : this(WindowFrameCapture.CapturePixelsAsync) { }
    internal VisualMatchingService(Func<IntPtr, CancellationToken, Task<CapturedPixels>> capture) => _capture = capture;

    internal static void ValidateTemplateFit(int templateWidth, int templateHeight, double scaleX, double scaleY,
        int searchWidth, int searchHeight, Mat? alpha = null)
    {
        var fits = false;
        foreach (var scale in Scales)
        {
            var w = Math.Max(1, Math.Round(templateWidth * scaleX * scale));
            var h = Math.Max(1, Math.Round(templateHeight * scaleY * scale));
            if (w > searchWidth || h > searchHeight || !ValidSize((int)w, (int)h)) continue;
            fits = true;
            if (alpha == null || w >= templateWidth && h >= templateHeight) return;
            // Use the same nearest-neighbor binary mask as the live matcher. Checking
            // an original non-empty alpha channel alone misses sparse, scaled templates.
            using var sampled = new Mat();
            Cv2.Resize(alpha, sampled, new Size((int)w, (int)h), 0, 0, InterpolationFlags.Nearest);
            if (Cv2.CountNonZero(sampled) > 0) return;
        }
        throw fits ? NoVisiblePixels() : TemplateTooLarge();
    }

    internal static void ValidateColorArea(int minimumPixels, int searchWidth, int searchHeight)
    {
        if ((long)searchWidth * searchHeight < minimumPixels)
            throw new InvalidOperationException(L("The minimum color area exceeds the search region. Lower the pixel count or enlarge the region.",
                "Số điểm màu tối thiểu lớn hơn diện tích vùng quét. Hãy giảm số điểm hoặc mở rộng vùng quét."));
    }

    private static InvalidOperationException TemplateTooLarge() => new(L("The image template does not fit the search region.",
        "Ảnh mẫu lớn hơn vùng quét. Hãy mở rộng vùng quét hoặc chọn ảnh nhỏ hơn."));

    private static InvalidOperationException NoVisiblePixels() => new(L(
        "No visible template pixels remain at this size. Crop the visible area or use a larger client.",
        "Ảnh mẫu không còn điểm ảnh hiển thị ở kích thước này. Hãy cắt sát vùng có hình hoặc tăng kích thước cửa sổ."));

    public VisualMatchResult Find(IntPtr hwnd, byte[] templatePng, int regionX, int regionY, int regionWidth, int regionHeight, double threshold) =>
        Find(hwnd, templatePng, regionX, regionY, regionWidth, regionHeight, threshold, CancellationToken.None);

    public VisualMatchResult Find(IntPtr hwnd, byte[] templatePng, int regionX, int regionY, int regionWidth, int regionHeight, double threshold,
        CancellationToken cancellationToken, double templateScaleX = 1, double templateScaleY = 1)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var template = Decode(templatePng, preserveAlpha: true);
        cancellationToken.ThrowIfCancellationRequested();
        using var frame = _capture(hwnd, cancellationToken).GetAwaiter().GetResult();
        return MatchImage(frame.Image, template, regionX, regionY, regionWidth, regionHeight, threshold, templateScaleX, templateScaleY, cancellationToken)
            .FromFrame(frame);
    }

    public VisualMatchResult FindColor(IntPtr hwnd, string colorHex, int tolerance, int minimumPixels, int regionX, int regionY, int regionWidth, int regionHeight) =>
        FindColor(hwnd, colorHex, tolerance, minimumPixels, regionX, regionY, regionWidth, regionHeight, CancellationToken.None);

    public VisualMatchResult FindColor(IntPtr hwnd, string colorHex, int tolerance, int minimumPixels, int regionX, int regionY, int regionWidth,
        int regionHeight, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var frame = _capture(hwnd, cancellationToken).GetAwaiter().GetResult();
        return MatchColor(frame.Image, colorHex, tolerance, minimumPixels, regionX, regionY, regionWidth, regionHeight, cancellationToken)
            .FromFrame(frame);
    }

    internal static VisualMatchResult FindColorInPng(byte[] framePng, string colorHex, int tolerance, int minimumPixels,
        int regionX, int regionY, int regionWidth, int regionHeight, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var frame = Decode(framePng);
        return MatchColor(frame, colorHex, tolerance, minimumPixels, regionX, regionY, regionWidth, regionHeight, token, allowClip: true);
    }

    private static VisualMatchResult MatchColor(Mat frame, string colorHex, int tolerance, int minimumPixels, int regionX, int regionY, int regionWidth,
        int regionHeight, CancellationToken token, bool allowClip = false)
    {
        token.ThrowIfCancellationRequested();
        if (!ColorScanAction.TryParseColor(colorHex, out var red, out var green, out var blue))
            throw new InvalidOperationException(L("Color must use #RRGGBB.", "Màu phải có dạng #RRGGBB."));
        var region = Region(frame.Width, frame.Height, regionX, regionY, regionWidth, regionHeight, allowClip);
        ValidateColorArea(minimumPixels, region.Width, region.Height);
        using var search = new Mat(frame, region);
        var t = Math.Clamp(tolerance, 0, 255);
        using var mask = search.InRange(new Scalar(blue - t, green - t, red - t), new Scalar(blue + t, green + t, red + t));
        var total = Cv2.CountNonZero(mask);
        var required = Math.Max(1, minimumPixels);
        token.ThrowIfCancellationRequested();
        VisualMatchResult Miss(int largestGroup) => VisualMatchResult.NotFound with
        {
            Observation = MatchObservation.Color(largestGroup, total, required)
        };
        if (total < required) return Miss(LargestRejectedGroup(mask, total, token));

        // A contour's geometric area undercounts thin bars, ignores single pixels and fills holes.
        // Labels preserve both the true pixel count and membership of the chosen component.
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids, PixelConnectivity.Connectivity8);
        token.ThrowIfCancellationRequested();
        if (count < 2) return Miss(0);
        using var areas = new Mat(stats, new Rect((int)ConnectedComponentsTypes.Area, 1, 1, count - 1));
        Cv2.MinMaxLoc(areas, out _, out var area, out _, out var largest);
        token.ThrowIfCancellationRequested();
        if (area < required) return Miss((int)area);
        var label = largest.Y + 1;
        int Read(ConnectedComponentsTypes column) => stats.At<int>(label, (int)column);
        var bounds = new Rect(Read(ConnectedComponentsTypes.Left), Read(ConnectedComponentsTypes.Top),
            Read(ConnectedComponentsTypes.Width), Read(ConnectedComponentsTypes.Height));
        var point = InsideComponent(labels, label, bounds, token);
        token.ThrowIfCancellationRequested();
        return new VisualMatchResult(true, region.X + point.X, region.Y + point.Y, 1, bounds.Width, bounds.Height)
        {
            Observation = MatchObservation.Color((int)area, total, required)
        };
    }

    // An already rejected search needs only the largest area, never a full-frame CV_32S label
    // image or per-component centroids. Keep two rows of runs. A run touches the previous
    // row diagonally even when its first pixel equals the previous run's exclusive end.
    private static int LargestRejectedGroup(Mat mask, int total, CancellationToken token)
    {
        if (total <= 1) return total;
        var width = mask.Width;
        var height = mask.Height;
        var row = new byte[width];
        var capacity = Math.Min(total, (width + 1) / 2);
        var above = new (int Start, int End, int Label)[capacity];
        var current = new (int Start, int End, int Label)[capacity];
        // Negative root values contain area. Non-root values refer to a parent. There can
        // never be more runs than matching pixels, even for a sparse 8K search.
        var groups = ArrayPool<int>.Shared.Rent(Math.Min(total, capacity * height) + 1);
        try
        {
            int used = 0, previousCount = 0, largest = 0;
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(mask.Ptr(y), row, 0, width);
                int from = 0, previous = 0, count = 0;
                while (from < width)
                {
                    var next = row.AsSpan(from).IndexOfAnyExcept((byte)0);
                    if (next < 0) break;
                    var start = from + next;
                    var length = row.AsSpan(start).IndexOf((byte)0);
                    var end = length < 0 ? width : start + length;
                    var root = ++used;
                    groups[root] = start - end;
                    while (previous < previousCount && above[previous].End < start) previous++;
                    for (var i = previous; i < previousCount && above[i].Start <= end; i++)
                    {
                        var other = above[i].Label;
                        while (groups[other] > 0) other = groups[other];
                        if (root == other) continue;
                        if (groups[root] > groups[other]) (root, other) = (other, root);
                        groups[root] += groups[other];
                        groups[other] = root;
                    }
                    largest = Math.Max(largest, -groups[root]);
                    current[count++] = (start, end, root);
                    from = end + 1;
                }
                (above, current) = (current, above);
                previousCount = count;
            }
            token.ThrowIfCancellationRequested();
            return largest;
        }
        finally { ArrayPool<int>.Shared.Return(groups); }
    }

    private static Point InsideComponent(Mat labels, int label, Rect bounds, CancellationToken token)
    {
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        if (labels.At<int>(center.Y, center.X) == label) return center;

        // A ring or an L-shaped health indicator may have nothing at its bounding-box center.
        // Copy one row at a time to keep the fallback bounded even for a full-screen component.
        var row = new int[bounds.Width];
        var nearest = center;
        var best = int.MaxValue;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            var dy = y - center.Y;
            if (dy * dy >= best) continue;
            Marshal.Copy(labels.Ptr(y, bounds.Left), row, 0, row.Length);
            for (var i = 0; i < row.Length; i++)
            {
                if (row[i] != label) continue;
                var dx = bounds.Left + i - center.X;
                var distance = dx * dx + dy * dy;
                if (distance >= best) continue;
                best = distance;
                nearest = new Point(bounds.Left + i, y);
            }
        }
        return nearest;
    }

    internal static VisualMatchResult FindInPng(byte[] framePng, byte[] templatePng, int regionX, int regionY, int regionWidth, int regionHeight,
        double threshold, double templateScaleX = 1, double templateScaleY = 1, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var frame = Decode(framePng);
        token.ThrowIfCancellationRequested();
        using var template = Decode(templatePng, preserveAlpha: true);
        return MatchImage(frame, template, regionX, regionY, regionWidth, regionHeight, threshold, templateScaleX, templateScaleY, token, allowClip: true);
    }

    private static VisualMatchResult MatchImage(Mat frame, Mat source, int regionX, int regionY, int regionWidth, int regionHeight,
        double threshold, double scaleX, double scaleY, CancellationToken token, bool allowClip = false)
    {
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(threshold) || threshold is <= 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(threshold));
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaleX));

        var region = Region(frame.Width, frame.Height, regionX, regionY, regionWidth, regionHeight, allowClip);
        using var search = new Mat(frame, region);
        using var template = new Mat();
        using var opacity = new Mat();
        PrepareTemplate(source, template, opacity);
        using var searchGray = new Mat();
        var uniform = search.Total() >= 256 * 1024 && IsSingleColor(search);
        var sizes = new HashSet<Size>();
        var best = VisualMatchResult.NotFound;
        var scored = false;
        var searchable = false;
        foreach (var scale in Scales)
        {
            token.ThrowIfCancellationRequested();
            var w = Math.Max(1, Math.Round(template.Width * scaleX * scale));
            var h = Math.Max(1, Math.Round(template.Height * scaleY * scale));
            if (w > search.Width || h > search.Height) continue;
            var size = new Size((int)w, (int)h);
            if (!sizes.Add(size)) continue;

            using var scaled = new Mat();
            using var mask = new Mat();
            var resize = size != template.Size();
            if (!opacity.Empty())
            {
                Cv2.Resize(opacity, mask, size, 0, 0, InterpolationFlags.Nearest);
                if (Cv2.CountNonZero(mask) == 0) continue;
            }
            // Sample RGB and binary alpha from the same texel. Interpolating hidden RGB
            // into visible pixels can produce a perfect match for an entirely different color.
            if (resize)
                Cv2.Resize(template, scaled, size, 0, 0, !mask.Empty() ? InterpolationFlags.Nearest :
                    w < template.Width && h < template.Height ? InterpolationFlags.Area : InterpolationFlags.Linear);
            searchable = true;
            var needle = resize ? scaled : template;
            // If every pixel has the same RGB value, all placements at this scale are
            // identical. Score the first with the usual matcher and keep the ROI offset.
            using var single = uniform ? new Mat(search, new Rect(0, 0, size.Width, size.Height)) : null;
            using var singleGray = uniform ? new Mat() : null;
            var result = MatchScale(single ?? search, singleGray ?? searchGray, needle, mask, region, threshold,
                token, best.Similarity, ref scored);
            if (result.Similarity > best.Similarity) best = result;
            if (best.Similarity == 1) break;
        }
        token.ThrowIfCancellationRequested();
        if (sizes.Count == 0) throw TemplateTooLarge();
        if (!searchable) throw NoVisiblePixels();
        var observation = MatchObservation.Image(scored ? best.Similarity : null, threshold);
        // Similarity remains useful below threshold, but candidate coordinates are not a click target.
        return best.Found ? best with { Observation = observation }
            : VisualMatchResult.NotFound with { Similarity = best.Similarity, Observation = observation };
    }

    private static bool IsSingleColor(Mat search)
    {
        if (search.Type() != MatType.CV_8UC3) return false;
        var c = search.At<Vec3b>(0, 0);
        if (!search.At<Vec3b>(search.Height / 2, search.Width / 2).Equals(c) ||
            !search.At<Vec3b>(search.Height - 1, search.Width - 1).Equals(c)) return false;
        // Probes can quickly disprove uniformity. Only a complete comparison can prove it.
        var color = new Scalar(c.Item0, c.Item1, c.Item2);
        using var same = search.InRange(color, color);
        return Cv2.CountNonZero(same) == search.Total();
    }

    private static void PrepareTemplate(Mat source, Mat template, Mat opacity)
    {
        using var normalized = new Mat();
        if (source.Depth() == MatType.CV_16U) source.ConvertTo(normalized, MatType.CV_8U, 1.0 / 257);
        var original = normalized.Empty() ? source : normalized;
        switch (original.Channels())
        {
            case 1: Cv2.CvtColor(original, template, ColorConversionCodes.GRAY2BGR); break;
            case 3: original.CopyTo(template); break;
            case 4:
                Cv2.CvtColor(original, template, ColorConversionCodes.BGRA2BGR);
                using (var alpha = new Mat())
                {
                    Cv2.ExtractChannel(original, alpha, 3);
                    var visible = Cv2.CountNonZero(alpha);
                    if (visible == 0) throw new InvalidOperationException(L(
                        "The image template is fully transparent.", "Ảnh mẫu hoàn toàn trong suốt."));
                    if (visible < alpha.Width * alpha.Height) Cv2.Threshold(alpha, opacity, 0, 255, ThresholdTypes.Binary);
                }
                break;
            default: throw new InvalidOperationException(L("Unsupported PNG format.", "Định dạng PNG không được hỗ trợ."));
        }
    }

    // A per-channel difference over eight at even one visible sample guarantees that
    // the entire RGB L2 distance is over eight. This is an upper bound on similarity,
    // not an approximate match. Always verify survivors using the complete template.
    private static VisualMatchResult? ProbeCloseMatch(Mat search, Mat needle, Mat mask, Rect region,
        int samples, double threshold, double incumbent, CancellationToken token)
    {
        const int radius = 8;
        var denominator = Math.Sqrt(samples) * 255;
        var canPrune = (1 - incumbent) * denominator <= radius;
        if (!canPrune && mask.Empty()) return null;

        // Bound both the candidate list and the total verification work. On ambiguous
        // scenes or a sparse mask we can always use the regular matcher instead.
        var limit = Math.Min(256, 12_000_000 / samples);
        if (limit == 0) return null;
        var x = needle.Width - 1;
        var y = needle.Height - 1;
        ReadOnlySpan<Point> probes =
        [
            new(x / 2, y / 2), new(x, y), new(0, 0), new(0, y), new(x, 0),
            new(x / 4, y / 4), new(3 * x / 4, 3 * y / 4)
        ];
        using var alive = new Mat();
        using var next = new Mat();
        var count = int.MaxValue;
        foreach (var point in probes)
        {
            token.ThrowIfCancellationRequested();
            if (!mask.Empty() && mask.At<byte>(point.Y, point.X) == 0) continue;
            var c = needle.At<Vec3b>(point.Y, point.X);
            using var shifted = new Mat(search, new Rect(point.X, point.Y, search.Width - x, search.Height - y));
            var first = alive.Empty();
            Cv2.InRange(shifted, new Scalar(c.Item0 - radius, c.Item1 - radius, c.Item2 - radius),
                new Scalar(c.Item0 + radius, c.Item1 + radius, c.Item2 + radius), first ? alive : next);
            if (!first) Cv2.BitwiseAnd(alive, next, alive);
            count = Cv2.CountNonZero(alive);
            if (count == 0) return canPrune ? VisualMatchResult.NotFound : null;
            if (count <= limit) break;
        }
        if (count > limit) return null;
        using var survivors = alive.FindNonZero();
        var best = VisualMatchResult.NotFound;
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var point = survivors.At<Point>(i);
            using var patch = new Mat(search, new Rect(point, needle.Size()));
            var delta = mask.Empty() ? Cv2.Norm(patch, needle, NormTypes.L2)
                : Cv2.Norm(patch, needle, NormTypes.L2, mask);
            if (delta > radius) continue;
            var score = 1 - delta / denominator;
            if (score <= incumbent || score <= best.Similarity) continue;
            // Non-uniform, opaque images also have a correlation score. RGB alone is
            // sufficient only to prove equality or that they cannot beat the incumbent.
            if (mask.Empty() && delta != 0) return null;
            best = new VisualMatchResult(score >= threshold, region.X + point.X + needle.Width / 2,
                region.Y + point.Y + needle.Height / 2, score, needle.Width, needle.Height);
            if (delta == 0) break;
        }
        return best.Similarity > 0 || canPrune ? best : null;
    }

    private static VisualMatchResult MatchScale(Mat search, Mat searchGray, Mat needle, Mat mask, Rect region, double threshold,
        CancellationToken token, double incumbent, ref bool scored)
    {
        var samples = (mask.Empty() ? needle.Width * needle.Height : Cv2.CountNonZero(mask)) * 3;
        if (search.Total() >= 256 * 1024 && (incumbent > .999 || !mask.Empty()) &&
            ProbeCloseMatch(search, needle, mask, region, samples, threshold, incumbent, token) is { } fast)
        {
            scored = true;
            return fast;
        }
        using var result = new Mat();
        using var gray = needle.CvtColor(ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(gray, out _, out var deviation);
        var useColorDistance = !mask.Empty() || deviation.Val0 < 2;
        if (useColorDistance)
        {
            // Normalized correlation considers any two uniform brightnesses a perfect match.
            // Absolute RGB distance also handles black pixels and fully transparent margins.
            if (mask.Empty()) Cv2.MatchTemplate(search, needle, result, TemplateMatchModes.SqDiff);
            // The unmasked OpenCV path uses larger native scratch buffers. Keep very
            // large search regions on the masked path to bound the additional footprint.
            else if (search.Total() > 2_500_000) Cv2.MatchTemplate(search, needle, result, TemplateMatchModes.SqDiff, mask);
            else
            {
                var box = Cv2.BoundingRect(mask);
                if (box.Width * box.Height == samples / 3)
                {
                    // A rectangular alpha mask is transparent padding. Trim the same
                    // margins on both sides to preserve the full template's valid origins.
                    var extent = new Rect(box.X, box.Y, search.Width - needle.Width + box.Width,
                        search.Height - needle.Height + box.Height);
                    using var content = new Mat(needle, box);
                    using var area = new Mat(search, extent);
                    Cv2.MatchTemplate(area, content, result, TemplateMatchModes.SqDiff);
                }
                else Cv2.MatchTemplate(search, needle, result, TemplateMatchModes.SqDiff, mask);
            }
        }
        else
        {
            if (searchGray.Empty()) Cv2.CvtColor(search, searchGray, ColorConversionCodes.BGR2GRAY);
            Cv2.MatchTemplate(searchGray, gray, result, TemplateMatchModes.CCoeffNormed);
        }

        token.ThrowIfCancellationRequested();
        var best = VisualMatchResult.NotFound;
        for (var candidate = 0; candidate < (useColorDistance ? 1 : 8); candidate++)
        {
            token.ThrowIfCancellationRequested();
            Cv2.MinMaxLoc(result, out _, out var max, out var minAt, out var maxAt);
            token.ThrowIfCancellationRequested();
            if (!useColorDistance && (!double.IsFinite(max) || max <= best.Similarity)) break;
            var point = useColorDistance ? minAt : maxAt;
            if (point.X < 0 || point.Y < 0) break;
            using var patch = new Mat(search, new Rect(point, needle.Size()));
            // Verify in RGB so identical silhouettes with a different team or button color
            // cannot beat the real template. Recheck exact matches without float roundoff.
            var difference = mask.Empty()
                ? Cv2.Norm(patch, needle, NormTypes.L2)
                : Cv2.Norm(patch, needle, NormTypes.L2, mask);
            var color = Math.Clamp(1 - difference / Math.Sqrt(samples) / 255, 0, 1);
            var score = useColorDistance || difference == 0 ? color : Math.Min(color, max);
            if (double.IsFinite(score)) scored = true;
            if (score > best.Similarity)
                best = new VisualMatchResult(score >= threshold, region.X + point.X + needle.Width / 2,
                    region.Y + point.Y + needle.Height / 2, score, needle.Width, needle.Height);
            if (useColorDistance || best.Similarity == 1 || max < threshold - 0.0001) break;
            result.Set(point.Y, point.X, -1f);
            // Repeated icons can exhaust the grayscale shortlist. Check all remaining
            // strong peaks in RGB when the work is bounded. A near match can still
            // be better than the first eight, even when no icon is pixel-perfect.
            if (candidate != 7) continue;
            var floor = Math.Max(best.Similarity, threshold - .0001);
            using var peaks = result.InRange(Scalar.All(floor), Scalar.All(1.0001));
            var count = Cv2.CountNonZero(peaks);
            if (count == 0) break;
            if (count <= 512 && (long)count * samples <= 24_000_000)
            {
                using var locations = peaks.FindNonZero();
                for (var i = 0; i < count; i++)
                {
                    CheckCandidate(locations.At<Point>(i));
                    if (best.Similarity == 1) break;
                }
            }
            else
            {
                // A dense repeating pattern must not create an unbounded list of points.
                using var rgb = new Mat();
                token.ThrowIfCancellationRequested();
                Cv2.MatchTemplate(search, needle, rgb, TemplateMatchModes.SqDiff);
                token.ThrowIfCancellationRequested();
                Cv2.MinMaxLoc(rgb, out _, out _, out var closest, out _);
                if (closest.X >= 0 && closest.Y >= 0) CheckCandidate(closest);
            }

            void CheckCandidate(Point at)
            {
                token.ThrowIfCancellationRequested();
                using var match = new Mat(search, new Rect(at, needle.Size()));
                var delta = Cv2.Norm(match, needle, NormTypes.L2);
                var value = delta == 0 ? 1 : Math.Min(1 - delta / Math.Sqrt(samples) / 255, result.At<float>(at.Y, at.X));
                if (value > best.Similarity)
                    best = new VisualMatchResult(value >= threshold, region.X + at.X + needle.Width / 2,
                        region.Y + at.Y + needle.Height / 2, value, needle.Width, needle.Height);
            }
        }
        return best;
    }
}
