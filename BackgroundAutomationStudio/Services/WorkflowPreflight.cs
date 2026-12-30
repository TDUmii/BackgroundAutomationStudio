using System.Buffers.Binary;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal static class WorkflowPreflight
{
    // Preflight runs before launch and before the first key. Check every step, including function bodies.
    internal static void Validate(IReadOnlyList<AutomationAction> steps, WindowTarget? target,
        (int Width, int Height)? liveSize, CancellationToken token = default, string? playbackMode = null,
        StudioShortcuts? registeredShortcuts = null)
    {
        if (steps.Count == 0) throw new InvalidOperationException(L("Enable at least one step.", "Hãy bật ít nhất một bước."));
        var inspected = new HashSet<AutomationAction>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < steps.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = steps[i];
            if (!inspected.Add(source)) continue;
            try
            {
                if (source is KeyHoldAction hold) GameInputDispatcher.ResolveChord(hold.KeyName);
                if (source is KeyPressAction press) GameInputDispatcher.ResolveChord(press.KeyName);
                if (source is GamePointerAction gesture) PointerKeyRules.Validate(gesture, token, playbackMode);
                VisualConfirmation.Validate(source);
                if (source is IVisualKeyWait) VisualKeyWait.Validate(source, playbackMode);
                if (playbackMode == PlaybackModes.GameForeground) registeredShortcuts?.ValidateForeground(source, token);
                if (source is ImageScanAction image)
                {
                    CheckRegion(image.RegionX, image.RegionY, image.RegionWidth, image.RegionHeight);
                    FramePickerSession.ValidateTemplate(image.TemplatePng, InspectSize);
                    continue;
                }
                if (source is ColorScanAction color)
                {
                    if (!color.HasValidColor)
                        throw new InvalidOperationException(L("Enter a color as #RRGGBB.", "Nhập màu theo dạng #RRGGBB."));
                    CheckRegion(color.RegionX, color.RegionY, color.RegionWidth, color.RegionHeight);
                }
                if (source is ScrollAction { Delta: 0 })
                    throw new InvalidOperationException(L("Wheel distance must be non-zero.", "Khoảng cuộn phải khác 0."));
                if (source is PointerAction pointer) CheckPoint(pointer.ClientX, pointer.ClientY);
                if (source is DragAction drag)
                {
                    CheckPoint(drag.StartX, drag.StartY);
                    CheckPoint(drag.EndX, drag.EndY);
                    if (drag.Waypoints != null)
                        foreach (var point in drag.Waypoints)
                        {
                            token.ThrowIfCancellationRequested();
                            CheckPoint(point.ClientX, point.ClientY);
                        }
                }
                InspectSize(null);
                void InspectSize(OpenCvSharp.Mat? alpha)
                {
                    CheckFeasibility(source, Bounds(), alpha);
                    if (target?.ScaleToClient != true || !liveSize.HasValue) return;
                    var adapted = ClientGeometry.Adapt(source, target, liveSize.Value.Width, liveSize.Value.Height);
                    CheckFeasibility(adapted, liveSize, alpha);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
            {
                throw RunReportRecorder.AtStep(new InvalidOperationException(L($"Step {i + 1} - {ex.Message}", $"Bước {i + 1} - {ex.Message}"), ex), i + 1);
            }
        }

        (int Width, int Height)? Bounds() => target?.ScaleToClient == true
            ? (target.ReferenceClientWidth, target.ReferenceClientHeight) : liveSize;
        void CheckPoint(int x, int y)
        {
            if (Bounds() is { } size) GamePointer.ValidateBounds(x, y, size.Width, size.Height);
            else if (x < 0 || y < 0) throw new InvalidOperationException(L("Negative coordinates.", "Tọa độ không được âm."));
        }
        void CheckRegion(int x, int y, int width, int height)
        {
            if (width == 0 && height == 0) return;
            if (width <= 0 || height <= 0 || x < 0 || y < 0 ||
                Bounds() is { } size && ((long)x + width > size.Width || (long)y + height > size.Height))
                throw new InvalidOperationException(L("The search rectangle does not fit the client. Adjust the region or use the full frame.",
                    "Vùng quét vượt quá cửa sổ đích. Hãy chỉnh vùng quét hoặc quét toàn khung hình."));
        }
    }
    private static void CheckFeasibility(AutomationAction action, (int Width, int Height)? bounds, OpenCvSharp.Mat? alpha)
    {
        // An impossible search cannot prove a disappearance. Use the same scale limits
        // and pixel counts as the matcher, including after reference-size adjustment.
        if (action is ColorScanAction color)
        {
            var size = color.UsesFullClient ? bounds : (color.RegionWidth, color.RegionHeight);
            if (size is { } area) VisualMatchingService.ValidateColorArea(color.MinimumPixels, area.Item1, area.Item2);
        }
        else if (action is ImageScanAction image)
        {
            var size = image.UsesFullClient ? bounds : (image.RegionWidth, image.RegionHeight);
            if (size is not { } area) return;
            // ValidateTemplate has already decoded the PNG and checked its IHDR.
            var width = BinaryPrimitives.ReadInt32BigEndian(image.TemplatePng.AsSpan(16));
            var height = BinaryPrimitives.ReadInt32BigEndian(image.TemplatePng.AsSpan(20));
            VisualMatchingService.ValidateTemplateFit(width, height, image.TemplateScaleX, image.TemplateScaleY, area.Item1, area.Item2, alpha);
        }
    }
    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
