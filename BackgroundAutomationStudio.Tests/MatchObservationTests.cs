using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using OpenCvSharp;

namespace BackgroundAutomationStudio.Tests;

public sealed class MatchObservationTests
{
    private const string Green = "#00FF00";
    private static readonly Scalar Ink = new(0, 255, 0);

    [Theory]
    [InlineData(121, true)]
    [InlineData(122, false)]
    [InlineData(1150, false)]
    public void TotalIsNotTheAreaOfTheLargestConnectedGroup(int required, bool found)
    {
        using var scene = Canvas(120, 88);
        for (int n = 0; n < 9; n++)
            Cv2.Rectangle(scene, new Rect(12 + n % 3 * 18, 12 + n / 3 * 18, 11, 11), Ink, -1);
        Cv2.Rectangle(scene, new Rect(70, 12, 10, 6), Ink, -1);
        Cv2.Rectangle(scene, new Rect(91, 10, 26, 59), Ink, -1); // Outside the selected region.
        var scan = VisualMatchingService.FindColorInPng(scene.ImEncode(".png"), Green, 0, required, 10, 10, 78, 52);
        var details = Assert.IsType<MatchObservation>(scan.Observation);
        Assert.Equal(found, scan.Found);
        Assert.Equal(found, details.MeetsThreshold);
        Assert.True(details.HasCandidate);
        Assert.Equal(1149, details.TotalMatchingPixels);
        Assert.Equal(121, details.LargestGroupPixels);
        Assert.Equal(required, details.RequiredPixels);
        Assert.Null(details.BestSimilarity);
        Assert.Null(details.RequiredSimilarity);
        Assert.Contains("121", details.Describe("en"));
        Assert.Contains("1,149", MatchObservation.Describe(scan, "en"));
        Assert.Contains("1.149", MatchObservation.Describe(scan, "vi"));
        Assert.Contains("liền nhau", details.Describe("vi"));
        if (found)
        {
            Assert.Equal((11, 11), (scan.Width, scan.Height));
            Assert.Equal(new Vec3b(0, 255, 0), scene.At<Vec3b>(scan.CenterY, scan.CenterX));
        }
        else AssertNoPoint(scan);
    }

    [Fact]
    public void AValidEmptyScanDoesNotCompareAsACandidateOrMutateTheSharedSentinel()
    {
        using var blank = Canvas(32, 12);
        var empty = Color(blank, 0);
        AssertNoPoint(empty);
        Assert.Equal(VisualMatchResult.NotFound, empty);
        Assert.Equal(VisualMatchResult.NotFound.GetHashCode(), empty.GetHashCode());
        var data = Assert.IsType<MatchObservation>(empty.Observation);
        Assert.False(data.HasCandidate);
        Assert.False(data.MeetsThreshold);
        Assert.Equal(0, data.TotalMatchingPixels);
        Assert.Equal(0, data.LargestGroupPixels);
        Assert.Equal(1, data.RequiredPixels);
        Assert.Empty(MatchObservation.Describe(null, "vi"));
        Assert.Empty(MatchObservation.Describe(VisualMatchResult.NotFound, "en"));
        Assert.Null(VisualMatchResult.NotFound.Observation);
    }

    [Fact]
    public void BelowMinimumStatisticsMatchNativeEightConnectivityOnRandomMasks()
    {
        var random = new Random(4821);
        foreach (var (width, height) in new[] { (1, 63), (67, 1), (17, 15), (32, 32), (96, 47) })
        {
            foreach (var percentage in new[] { 1, 16, 31, 48, 63, 88, 98 })
            {
                using var image = Canvas(width, height);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    if (random.Next(100) < percentage) image.Set(y, x, new Vec3b(0, 255, 0));
                image.Set(0, 0, new Vec3b(0, 255, 0));
                image.Set(height - 1, width - 1, new Vec3b(0, 0, 0));
                var png = image.ImEncode(".png");
                var accepted = VisualMatchingService.FindColorInPng(png, Green, 0, 1, 0, 0, 0, 0);
                var rejected = VisualMatchingService.FindColorInPng(png, Green, 0, width * height, 0, 0, 0, 0);
                Assert.True(accepted.Found);
                AssertNoPoint(rejected);
                Assert.Equal(accepted.Observation!.LargestGroupPixels, rejected.Observation!.LargestGroupPixels);
                Assert.Equal(accepted.Observation.TotalMatchingPixels, rejected.Observation.TotalMatchingPixels);
            }
        }
    }

    [Fact]
    public void LargeSparseMissHasNoSixteenBitComponentLimit()
    {
        using var image = Canvas(512, 512);
        for (int y = 0; y < image.Height; y += 2)
        for (int x = 0; x < image.Width; x += 2)
            image.Set(y, x, new Vec3b(0, 255, 0));
        var result = Color(image, 65537);
        AssertNoPoint(result);
        Assert.Equal(65536, result.Observation!.TotalMatchingPixels);
        Assert.Equal(1, result.Observation.LargestGroupPixels);
    }

    [Fact]
    public void CountsUseTheClippedRegionAndTheSameColorToleranceAsTheDecision()
    {
        using var scene = Canvas(24, 16);
        scene.Set(14, 22, new Vec3b(4, 251, 4));
        scene.Set(15, 23, new Vec3b(2, 254, 1));
        scene.Set(15, 22, new Vec3b(0, 250, 0));
        scene.Set(14, 21, new Vec3b(0, 255, 0));
        var result = VisualMatchingService.FindColorInPng(scene.ImEncode(".png"), Green, 4, 3,
            22, 14, int.MaxValue, int.MaxValue);
        AssertNoPoint(result);
        Assert.Equal(2, result.Observation!.TotalMatchingPixels);
        Assert.Equal(2, result.Observation.LargestGroupPixels);
        Assert.Equal(3, result.Observation.RequiredPixels);
    }

    [Fact]
    public void DiagonalLinksAndMergingArmsCountEveryPixelExactlyOnce()
    {
        using var image = Canvas(30, 20);
        for (int i = 0; i < 9; i++) image.Set(i, i, new Vec3b(0, 255, 0));
        Cv2.Rectangle(image, new Rect(6, 8, 9, 8), Ink, 1);
        Cv2.Rectangle(image, new Rect(20, 5, 4, 5), Ink, -1);
        var result = Color(image, 100);
        Assert.Equal(38, result.Observation!.LargestGroupPixels); // 30 border pixels + 8 new diagonal pixels.
        Assert.Equal(58, result.Observation.TotalMatchingPixels);
        AssertNoPoint(result);
        var hit = Color(image, 38);
        Assert.True(hit.Found);
        Assert.Equal(new Vec3b(0, 255, 0), image.At<Vec3b>(hit.CenterY, hit.CenterX));
    }

    [Fact]
    public void PreviewExplainsTheEffectiveScaledAreaAndPreservesDisappearanceSemantics()
    {
        using var image = Canvas(80, 60);
        Cv2.Rectangle(image, new Rect(12, 10, 5, 5), Ink, -1);
        var frame = new CapturedClientFrame(image.ImEncode(".png"), 80, 60, "synthetic");
        var target = new WindowTarget { ReferenceClientWidth = 40, ReferenceClientHeight = 30, ScaleToClient = true };
        var wait = new WaitForColorAction { ColorHex = Green, Tolerance = 0, MinimumPixels = 7, WaitForDisappear = true };
        var absent = FramePickerSession.Preview(wait, target, frame);
        Assert.True(absent.Satisfied);
        Assert.Null(absent.Point);
        Assert.Null(absent.Match);
        Assert.True(absent.Observation!.HasCandidate);
        Assert.False(absent.Observation.MeetsThreshold);
        Assert.Equal(28, absent.Observation.RequiredPixels);
        Assert.Equal(25, absent.Observation.LargestGroupPixels);
        Assert.Contains(absent.Observation.Describe(), absent.Message);
        Assert.Equal(7, wait.MinimumPixels);
        wait.MinimumPixels = 6;
        var present = FramePickerSession.Preview(wait, target, frame);
        Assert.False(present.Satisfied);
        Assert.True(present.Observation!.MeetsThreshold);
        Assert.NotNull(present.Point);
        Assert.Equal(24, present.Observation.RequiredPixels);
    }

    [Fact]
    public void AnImageNearMissRetainsTheBestScoreButExposesNoActionableCoordinates()
    {
        using var scene = new Mat(18, 20, MatType.CV_8UC3, Scalar.All(190));
        using var template = new Mat(8, 9, MatType.CV_8UC3, Scalar.White);
        var image = scene.ImEncode(".png");
        var sample = template.ImEncode(".png");
        var scan = VisualMatchingService.FindInPng(image, sample, 0, 0, 0, 0, .9);
        AssertNoPoint(scan);
        Assert.InRange(scan.Similarity, .74, .75);
        var details = Assert.IsType<MatchObservation>(scan.Observation);
        Assert.Equal(scan.Similarity, details.BestSimilarity);
        Assert.Equal(.9, details.RequiredSimilarity);
        Assert.True(details.HasCandidate);
        Assert.False(details.MeetsThreshold);
        Assert.Null(details.TotalMatchingPixels);
        Assert.Contains("Best similarity", details.Describe("en"));
        Assert.Contains("Độ khớp", details.Describe("vi"));
        var frame = new CapturedClientFrame(image, scene.Width, scene.Height, "synthetic");
        var action = new ClickImageAction { TemplatePng = sample, SimilarityPercent = 90, OffsetX = 500 };
        var preview = FramePickerSession.Preview(action, new WindowTarget(), frame);
        Assert.False(preview.Satisfied);
        Assert.Null(preview.Point);
        Assert.Null(preview.Match);
        Assert.Contains(details.Describe(), preview.Message);
        var accepted = VisualMatchingService.FindInPng(image, sample, 0, 0, 0, 0, .7);
        Assert.True(accepted.Found);
        Assert.True(accepted.Observation!.MeetsThreshold);
        Assert.Equal(scan.Similarity, accepted.Similarity);
    }

    [Fact]
    public void ScoredZeroAndNoCorrelatedCandidateAreDifferent()
    {
        using var background = Canvas(8, 8);
        using var white = new Mat(2, 2, MatType.CV_8UC3, Scalar.White);
        var png = background.ImEncode(".png");
        var zero = VisualMatchingService.FindInPng(png, white.ImEncode(".png"), 0, 0, 0, 0, .9);
        AssertNoPoint(zero);
        Assert.True(zero.Observation!.HasCandidate);
        Assert.Equal(0, zero.Observation.BestSimilarity!.Value, 12);
        // A textured template against a uniform frame has no positive correlation.
        // This is a valid negative observation, unlike a vanished alpha mask.
        using var pattern = new Mat(4, 4, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(pattern, new Rect(1, 1, 2, 2), Scalar.White, -1);
        var missing = VisualMatchingService.FindInPng(png, pattern.ImEncode(".png"), 0, 0, 0, 0, .9);
        AssertNoPoint(missing);
        Assert.False(missing.Observation!.HasCandidate);
        Assert.Null(missing.Observation.BestSimilarity);
        Assert.False(missing.Observation.MeetsThreshold);
        Assert.Contains("No scored", missing.Observation.Describe("en"));
        Assert.Contains("Không có", missing.Observation.Describe("vi"));
        Assert.Equal(VisualMatchResult.NotFound, missing);
    }

    [Fact]
    public void InfeasibleAlphaMaskAfterScalingCannotCountAsNoMatch()
    {
        using var background = Canvas(8, 8);
        using var thin = new Mat(16, 16, MatType.CV_8UC4, Scalar.All(0));
        thin.Set(15, 15, new Vec4b(255, 255, 255, 255));
        Assert.Throws<InvalidOperationException>(() => VisualMatchingService.FindInPng(
            background.ImEncode(".png"), thin.ImEncode(".png"), 0, 0, 0, 0, .9, .1, .1));
    }

    [Theory]
    [InlineData(.89999, .9, "89.999%", "89,999%")]
    [InlineData(.89999999999, .9, "<90%", "<90%")]
    [InlineData(.99999999999, 1, "<100%", "<100%")]
    [InlineData(.90996, .91, "90.996%", "90,996%")]
    [InlineData(.89951, .9, "89.95%", "89,95%")]
    public void RoundedNearMissNeverDisplaysThePassingThreshold(double best, double threshold, string english, string vietnamese)
    {
        var detail = MatchObservation.Image(best, threshold);
        Assert.False(detail.MeetsThreshold);
        Assert.Contains(english, detail.Describe("en"));
        Assert.Contains(vietnamese, detail.Describe("vi"));
        var hit = MatchObservation.Image(threshold, threshold);
        Assert.True(hit.MeetsThreshold);
        Assert.DoesNotContain("<", hit.Describe("en"));
        Assert.DoesNotContain("<", hit.Describe("vi"));
    }

    [Fact]
    public void AllEditorThresholdsRespectTheLastRepresentableValueBelowTheBoundary()
    {
        for (int percent = 1; percent <= 100; percent++)
        {
            var threshold = percent / 100d;
            var miss = MatchObservation.Image(Math.BitDecrement(threshold), threshold);
            Assert.False(miss.MeetsThreshold);
            Assert.Contains($"<{percent}%", miss.Describe("en"));
            Assert.Contains($"<{percent}%", miss.Describe("vi"));
            var hit = MatchObservation.Image(threshold, threshold);
            Assert.True(hit.MeetsThreshold);
            Assert.DoesNotContain("<", hit.Describe("en"));
            Assert.DoesNotContain("<", hit.Describe("vi"));
        }
    }

    [Fact]
    public void CancelledPreviewsNeverDecodeAnUnusableFrameOrProduceNegativeEvidence()
    {
        var token = new CancellationToken(canceled: true);
        var frame = new CapturedClientFrame([], 64, 64, "synthetic");
        Assert.ThrowsAny<OperationCanceledException>(() => FramePickerSession.Preview(
            new WaitForColorAction { WaitForDisappear = true }, new WindowTarget(), frame, token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            VisualMatchingService.FindColorInPng([], Green, 0, 1, 0, 0, 0, 0, token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            VisualMatchingService.FindInPng([], [], 0, 0, 0, 0, .8, token: token));
    }

    [Fact]
    public void TheLiveAndOfflinePathsAgreeWithoutKeepingOrReusingAnOldObservation()
    {
        var camera = new SyntheticCapture();
        var matcher = new VisualMatchingService(camera.CaptureAsync);
        using var cancel = new CancellationTokenSource();
        var one = matcher.FindColor(new IntPtr(77), Green, 0, 8, 0, 0, 0, 0, cancel.Token);
        Assert.True(one.Found);
        Assert.Equal(9, one.Observation!.TotalMatchingPixels);
        Assert.True(camera.Last!.IsDisposed);
        var two = matcher.FindColor(new IntPtr(77), Green, 0, 8, 0, 0, 0, 0, cancel.Token);
        AssertNoPoint(two);
        Assert.Equal(0, two.Observation!.TotalMatchingPixels);
        Assert.Equal(9, one.Observation.TotalMatchingPixels);
        Assert.True(camera.Last!.IsDisposed);
        camera.OnRead = cancel.Cancel;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            matcher.FindColor(new IntPtr(77), Green, 0, 8, 0, 0, 0, 0, cancel.Token));
        Assert.True(camera.Last!.IsDisposed);
        Assert.Equal(3, camera.Reads);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            matcher.FindColor(new IntPtr(77), Green, 0, 8, 0, 0, 0, 0, cancel.Token));
        Assert.Equal(3, camera.Reads);
    }

    private static void AssertNoPoint(VisualMatchResult scan)
    {
        Assert.False(scan.Found);
        Assert.Equal((0, 0, 0, 0), (scan.CenterX, scan.CenterY, scan.Width, scan.Height));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickImageAction(), scan, 1024, 768));
        Assert.Throws<InvalidOperationException>(() => BackgroundAutomationRunner.CreateVisualClick(
            new ClickColorAction(), scan, 1024, 768));
    }

    private static Mat Canvas(int width, int height) => new(height, width, MatType.CV_8UC3, Scalar.Black);
    private static VisualMatchResult Color(Mat input, int required) =>
        VisualMatchingService.FindColorInPng(input.ImEncode(".png"), Green, 0, required, 0, 0, 0, 0);

    private sealed class SyntheticCapture
    {
        public Action? OnRead { get; set; }
        public int Reads { get; private set; }
        public Mat? Last { get; private set; }
        public Task<CapturedPixels> CaptureAsync(IntPtr hwnd, CancellationToken token)
        {
            Last = Canvas(40, 30);
            if (++Reads == 1) Cv2.Rectangle(Last, new Rect(3, 4, 3, 3), Ink, -1);
            OnRead?.Invoke();
            return Task.FromResult(new CapturedPixels(Last, "synthetic"));
        }
    }
}
