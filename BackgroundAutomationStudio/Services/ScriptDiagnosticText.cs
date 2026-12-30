using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal enum ScriptIssue
{
    DuplicateDelay, InvalidDelay, MissingStep, UnknownCommand, PointArguments, XCoordinate, YCoordinate, NegativeMove, NegativePointer,
    WaitNumber, NegativeWait, KeyRequired, UnsupportedKey, HoldArguments, HoldDuration, WaitHoldKeys, WaitHoldTimeout,
    DuplicateContinue, ContinueRequiresHold, ContinueArgument,
    DuplicateConfirm, ConfirmCount, ConfirmVisual, ConfirmHold,
    PointerKeys, DuplicatePointerKeys, PointerStepRequired, DragStepRequired, DragKeyTime, DragKeyUnchanged,
    DragPointArguments, DragPointTime, DragPointLimit, DragPointRequired,
    DragArguments, DragNumbers, DragCoordinates, DragDuration, ScrollArguments, ScrollNumbers, ScrollCoordinates, WheelDelta,
    TextQuotes, FunctionQuotes, FunctionRequired, IncompleteEscape, UnknownEscape, ImageNameEscape,
    WaitImageArguments, ClickImageArguments, ImageNumbers, ImageOffset, ImageBase64, ImageTooLarge, Similarity,
    ImageTiming, ImageRegion, WaitColorArguments, ClickColorArguments, ColorMode, ColorButton, ColorOffset, ColorFormat,
    ColorNumbers, ColorBounds, ColorRegion, OffsetBounds, PollBounds, TimeoutBounds, AreaBounds, ToleranceBounds
}

/// <summary>All display messages are bounded. Do not pass arbitrary source lines or text payloads here.</summary>
internal static class ScriptDiagnosticText
{
    internal static ScriptError ConfirmationTimeout(int line, int column, VisualScanAction visual, bool vietnamese)
    {
        var gap = (long)(visual.Confirmations - 1) * visual.PollIntervalMilliseconds;
        var message = vietnamese
            ? $"Với {visual.Confirmations} lần xác nhận, hãy đặt thời gian chờ trên {gap} ms và tính thêm thời gian chụp ảnh"
            : $"For {visual.Confirmations} confirmations, use a timeout longer than {gap} ms and allow time to capture each frame";
        return new ScriptError(line, message) { Column = column, Vietnamese = vietnamese };
    }

    internal static ScriptError Create(int line, int column, ScriptIssue issue, bool vietnamese, ReadOnlySpan<char> identifier = default)
    {
        var detail = DisplayName(identifier);
        var (en, vi) = issue switch
        {
            ScriptIssue.DuplicateDelay => ("Only one delay is allowed before a step", "Mỗi bước chỉ được có một dòng # DELAY"),
            ScriptIssue.InvalidDelay => ("Step delay must be a non-negative number of milliseconds", "Sau # DELAY, hãy nhập số mili giây nguyên không âm"),
            ScriptIssue.DuplicateConfirm => ("Only one # CONFIRM is allowed per step", "Mỗi bước chỉ được có một dòng # CONFIRM"),
            ScriptIssue.ConfirmCount => ("Use # CONFIRM with one count from 1 to 5", "Sau # CONFIRM, hãy nhập một số nguyên từ 1 đến 5"),
            ScriptIssue.ConfirmVisual => ("Follow # CONFIRM with an image or color wait or click", "Sau # CONFIRM cần có một bước chờ hoặc nhấp theo ảnh hay màu"),
            ScriptIssue.ConfirmHold => ("Use one confirmation when holding keys during a visual wait", "Khi giữ phím trong lúc chờ, chỉ dùng một lần xác nhận"),
            ScriptIssue.MissingStep => ("A step must follow the delay", "Hãy thêm một thao tác sau # DELAY"),
            ScriptIssue.DuplicateContinue => ("Only one # CONTINUE_KEYS is allowed before a hold", "Mỗi lệnh HOLD chỉ được có một dòng # CONTINUE_KEYS"),
            ScriptIssue.ContinueRequiresHold => ("Use # CONTINUE_KEYS with HOLD or a pointer step with # WITH_KEYS", "Dùng # CONTINUE_KEYS cho HOLD hoặc thao tác chuột có # WITH_KEYS"),
            ScriptIssue.PointerKeys => ("Provide valid, distinct keys such as SHIFT+W", "Nhập các phím hợp lệ, không trùng nhau, ví dụ SHIFT+W"),
            ScriptIssue.DuplicatePointerKeys => ("Only one # WITH_KEYS is allowed per step", "Mỗi bước chỉ được có một dòng # WITH_KEYS"),
            ScriptIssue.PointerStepRequired => ("A pointer action must follow # WITH_KEYS", "Hãy thêm thao tác chuột sau # WITH_KEYS"),
            ScriptIssue.DragStepRequired => ("A DRAG must follow # DRAG_KEYS", "Hãy thêm lệnh DRAG sau # DRAG_KEYS"),
            ScriptIssue.DragKeyTime => ("Use increasing millisecond offsets greater than zero and less than the drag duration", "Mốc đổi phím phải tăng dần, lớn hơn 0 và nhỏ hơn thời gian kéo tính bằng mili giây"),
            ScriptIssue.DragKeyUnchanged => ("The key set must change at this offset", "Mốc này phải thay đổi tổ hợp phím đang giữ"),
            ScriptIssue.DragPointArguments => ("Use # DRAG_POINT followed by milliseconds and nonnegative client X Y coordinates",
                "Sau # DRAG_POINT, nhập số mili giây và hai tọa độ X Y không âm trong cửa sổ"),
            ScriptIssue.DragPointTime => ("Use strictly increasing times greater than zero and less than the drag duration",
                "Mốc đường kéo phải tăng dần, lớn hơn 0 và nhỏ hơn thời gian kéo"),
            ScriptIssue.DragPointLimit => ($"Use no more than {DragPath.MaximumWaypoints} intermediate points per drag",
                $"Mỗi lần kéo chỉ hỗ trợ tối đa {DragPath.MaximumWaypoints} điểm trung gian"),
            ScriptIssue.DragPointRequired => ("A DRAG must follow # DRAG_POINT", "Hãy thêm lệnh DRAG sau # DRAG_POINT"),
            ScriptIssue.ContinueArgument => ("# CONTINUE_KEYS takes no arguments", "Không nhập tham số sau # CONTINUE_KEYS"),
            ScriptIssue.UnknownCommand => ($"Unknown command{detail}", $"Không nhận ra lệnh{detail}. Hãy kiểm tra tên lệnh"),
            ScriptIssue.PointArguments => ("Expected X and Y coordinates", "Cần hai tọa độ X và Y"),
            ScriptIssue.XCoordinate => ("X must be a number", "Tọa độ X phải là số nguyên"),
            ScriptIssue.YCoordinate => ("Y must be a number", "Tọa độ Y phải là số nguyên"),
            ScriptIssue.NegativeMove => ("Move coordinates cannot be negative", "Tọa độ di chuyển không được âm"),
            ScriptIssue.NegativePointer => ("Pointer coordinates cannot be negative", "Tọa độ con trỏ không được âm"),
            ScriptIssue.WaitNumber => ("Milliseconds must be a number", "Hãy nhập thời gian chờ bằng số mili giây nguyên"),
            ScriptIssue.NegativeWait => ("Milliseconds cannot be negative", "Thời gian chờ không được âm"),
            ScriptIssue.KeyRequired => ("Key name is required", "Hãy nhập tên phím sau KEY"),
            ScriptIssue.UnsupportedKey => ($"Unsupported key{detail}", $"Không hỗ trợ phím hoặc tổ hợp{detail}. Ví dụ hợp lệ: W, SHIFT+W"),
            ScriptIssue.HoldArguments => ("Expected a key name and hold duration in milliseconds", "Cần tên phím và thời gian giữ tính bằng mili giây"),
            ScriptIssue.HoldDuration => ("Hold duration must be a positive number", "Thời gian giữ phím phải là số nguyên lớn hơn 0"),
            ScriptIssue.WaitHoldKeys => ("After HOLD, enter one valid chord such as SHIFT+W",
                "Sau HOLD, hãy nhập tổ hợp phím hợp lệ, chẳng hạn SHIFT+W"),
            ScriptIssue.WaitHoldTimeout => ("When holding keys, the timeout must exceed the scan interval",
                "Khi giữ phím, thời gian chờ phải lớn hơn chu kỳ quét"),
            ScriptIssue.DragArguments => ("Expected start X/Y, end X/Y, and duration", "Cần X, Y đầu, X, Y cuối và thời gian kéo"),
            ScriptIssue.DragNumbers => ("Drag values must be numbers", "Các tọa độ và thời gian kéo phải là số nguyên"),
            ScriptIssue.DragCoordinates => ("Drag coordinates cannot be negative", "Tọa độ kéo không được âm"),
            ScriptIssue.DragDuration => ("Drag duration must be positive", "Thời gian kéo phải lớn hơn 0"),
            ScriptIssue.ScrollArguments => ("Expected X, Y, and wheel delta", "Cần X, Y và mức cuộn chuột"),
            ScriptIssue.ScrollNumbers => ("Scroll values must be numbers", "Tọa độ và mức cuộn phải là số nguyên"),
            ScriptIssue.ScrollCoordinates => ("Scroll coordinates cannot be negative", "Tọa độ cuộn chuột không được âm"),
            ScriptIssue.WheelDelta => ("Wheel delta must be between -12000 and 12000, excluding zero", "Mức cuộn phải từ -12000 đến 12000 và khác 0"),
            ScriptIssue.TextQuotes => ("Text must be enclosed in double quotes", "Đặt nội dung sau TYPE trong dấu ngoặc kép"),
            ScriptIssue.FunctionQuotes => ("Function name must be enclosed in double quotes", "Đặt tên hàm sau CALL trong dấu ngoặc kép"),
            ScriptIssue.FunctionRequired => ("Function name is required", "Tên hàm không được để trống"),
            ScriptIssue.IncompleteEscape => ("Text ends with an incomplete escape sequence", "Thiếu ký tự sau dấu gạch chéo ngược ở cuối chuỗi"),
            ScriptIssue.UnknownEscape => ("Unsupported escape sequence", @"Cách viết ký tự đặc biệt không hợp lệ. Dùng \\, \"", \n, \r, \t, \f, \u0085, \u2028 hoặc \u2029"),
            ScriptIssue.ImageNameEscape => ("Unsupported escape sequence in the image template name", @"Tên ảnh mẫu có ký tự đặc biệt không hợp lệ. Dùng \\ cho dấu gạch chéo ngược"),
            ScriptIssue.WaitImageArguments => ("Expected similarity, timeout, poll interval, APPEAR or DISAPPEAR, region X/Y/width/height, template name, and PNG data",
                "Cần độ khớp, thời gian chờ, chu kỳ quét, APPEAR hoặc DISAPPEAR, vùng X Y W H, tên ảnh trong ngoặc kép và PNG Base64"),
            ScriptIssue.ClickImageArguments => ("Expected similarity, timeout, poll interval, LEFT or RIGHT, offsets, region X/Y/width/height, template name, and PNG data",
                "Cần độ khớp, thời gian chờ, chu kỳ quét, LEFT hoặc RIGHT, hai độ lệch, vùng X Y W H, tên ảnh trong ngoặc kép và PNG Base64"),
            ScriptIssue.ImageNumbers => ("Image scan values must be whole numbers", "Các thông số quét ảnh phải là số nguyên"),
            ScriptIssue.ImageOffset => ("Image click offsets must be whole numbers", "Độ lệch khi nhấp ảnh phải là số nguyên"),
            ScriptIssue.ImageBase64 => ("Image template data must be valid Base64", "Dữ liệu ảnh mẫu phải ở dạng Base64 hợp lệ. Hãy chọn lại ảnh PNG"),
            ScriptIssue.ImageTooLarge => ("Image template exceeds 10 MB", "Ảnh mẫu vượt quá 10 MB. Hãy cắt một vùng nhỏ hơn"),
            ScriptIssue.Similarity => ("Similarity must be from 1 to 100", "Độ khớp phải từ 1 đến 100 phần trăm"),
            ScriptIssue.ImageTiming => ("Image scan timeout and region values are invalid", "Thời gian chờ và các tọa độ vùng quét ảnh không được âm"),
            ScriptIssue.ImageRegion => ("Image scan region width and height must both be zero or both be positive", "Chiều rộng và chiều cao vùng quét ảnh phải cùng bằng 0 hoặc cùng lớn hơn 0"),
            ScriptIssue.WaitColorArguments => ("Expected HEX color, tolerance, minimum pixels, timeout, poll interval, APPEAR or DISAPPEAR, and region X/Y/width/height",
                "Cần mã màu HEX, sai số, số pixel tối thiểu, thời gian chờ, chu kỳ quét, APPEAR hoặc DISAPPEAR và vùng X Y W H"),
            ScriptIssue.ClickColorArguments => ("Expected HEX color, tolerance, minimum pixels, timeout, poll interval, LEFT or RIGHT, offsets, and region X/Y/width/height",
                "Cần mã màu HEX, sai số, số pixel tối thiểu, thời gian chờ, chu kỳ quét, LEFT hoặc RIGHT, hai độ lệch và vùng X Y W H"),
            ScriptIssue.ColorMode => ("Color wait mode must be APPEAR or DISAPPEAR", "Lệnh chờ màu cần APPEAR hoặc DISAPPEAR"),
            ScriptIssue.ColorButton => ("Color click button must be LEFT or RIGHT", "Chọn nút chuột LEFT hoặc RIGHT khi nhấp màu"),
            ScriptIssue.ColorOffset => ("Color click offsets must be whole numbers", "Độ lệch khi nhấp màu phải là số nguyên"),
            ScriptIssue.ColorFormat => ("Color must use #RRGGBB format", "Mã màu phải có dạng #RRGGBB"),
            ScriptIssue.ColorNumbers => ("Color scan values must be whole numbers", "Các thông số quét màu phải là số nguyên"),
            ScriptIssue.ColorBounds => ("Color scan tolerance, timing, minimum pixels, or region is invalid", "Tọa độ và kích thước vùng quét màu không được âm"),
            ScriptIssue.ColorRegion => ("Color scan region width and height must both be zero or both be positive", "Chiều rộng và chiều cao vùng quét màu phải cùng bằng 0 hoặc cùng lớn hơn 0"),
            ScriptIssue.OffsetBounds => ("Click offsets must be from -10000 to 10000", "Độ lệch khi nhấp phải từ -10000 đến 10000"),
            ScriptIssue.PollBounds => ("Scan interval must be from 50 to 10000 milliseconds", "Chu kỳ quét phải từ 50 đến 10000 mili giây"),
            ScriptIssue.TimeoutBounds => ("Scan timeout must be from 0 to 3600000 milliseconds", "Thời gian chờ phải từ 0 đến 3600000 mili giây"),
            ScriptIssue.AreaBounds => ("Minimum pixels must be from 1 to 1000000", "Số pixel tối thiểu phải từ 1 đến 1000000"),
            ScriptIssue.ToleranceBounds => ("Color tolerance must be from 0 to 255", "Sai số màu phải từ 0 đến 255"),
            _ => throw new ArgumentOutOfRangeException(nameof(issue))
        };
        return new ScriptError(line, vietnamese ? vi : en) { Column = Math.Max(1, column), Vietnamese = vietnamese };
    }

    private static string DisplayName(ReadOnlySpan<char> identifier)
    {
        // Echo only short command/key identifiers, never a quoted payload or a pasted image.
        if (identifier.IsEmpty || identifier.Length > 32) return string.Empty;
        foreach (var ch in identifier)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '+' or '?' or '!')) return string.Empty;
        return $" \"{identifier.ToString().ToUpperInvariant()}\"";
    }
}
