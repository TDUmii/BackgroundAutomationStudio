using System.Windows;

namespace BackgroundAutomationStudio.Services;

public static class LocalizationService
{
    private static string _language = "en";
    public static string Language => _language;
    public static event EventHandler? LanguageChanged;

    private static readonly Dictionary<string, (string En, string Vi)> Text = new()
    {
        ["MenuFile"] = ("File", "Tệp"), ["MenuEdit"] = ("Edit", "Chỉnh sửa"), ["MenuHotkey"] = ("Hotkey", "Phím tắt"), ["MenuSettings"] = ("Settings", "Cài đặt"), ["RunStopShort"] = ("Run/Stop", "Chạy/Dừng"), ["PauseShort"] = ("Pause", "Tạm dừng"),
        ["NewProject"] = ("New project", "Dự án mới"), ["Open"] = ("Open...", "Mở..."), ["Save"] = ("Save", "Lưu"), ["SaveAs"] = ("Save as...", "Lưu thành..."),
        ["EditAction"] = ("Edit action", "Sửa thao tác"), ["DuplicateAction"] = ("Duplicate action", "Nhân bản thao tác"), ["DeleteAction"] = ("Delete action", "Xóa thao tác"), ["CopyAction"] = ("Copy action", "Sao chép thao tác"), ["CutAction"] = ("Cut action", "Cắt thao tác"), ["PasteAction"] = ("Paste action", "Dán thao tác"), ["ToggleSkip"] = ("Skip / enable action", "Bỏ qua / bật thao tác"), ["Undo"] = ("Undo", "Hoàn tác"), ["Redo"] = ("Redo", "Làm lại"), ["MoveUp"] = ("Move up", "Di chuyển lên"), ["MoveDown"] = ("Move down", "Di chuyển xuống"),
        ["VersionLabel"] = ("Version 3.0.0", "Phiên bản 3.0.0"),
        ["PreviewMode"] = ("Preview only", "Đang xem trước"),
        ["PreviewModeHelp"] = ("Edit a copy and check the steps. Playback, recording, global shortcuts and window connections are off. Settings last for this session only.",
            "Bạn có thể sửa bản sao và kiểm tra các bước. Chế độ này tắt phát lại, ghi, phím tắt toàn hệ thống và kết nối cửa sổ. Cài đặt chỉ dùng trong phiên này."),
        ["DropProject"] = ("Drop one Studio project (.json) here to open it.", "Thả một tệp dự án Studio (.json) vào đây để mở."),
        ["OpenHelp"] = ("Open a project (Ctrl+O) or drop a .json file into the window.",
            "Mở dự án (Ctrl+O) hoặc thả tệp .json vào cửa sổ."),
        ["SteamLibrary"] = ("Steam library", "Thư viện Steam"),
        ["SteamSearch"] = ("Search by title or AppID", "Tìm theo tên hoặc AppID"),
        ["SteamIntro"] = ("Choose a game installed on this PC. Studio opens it through Steam and checks which window belongs to it.",
            "Chọn game đã cài trên máy. Studio mở game qua Steam và kiểm tra đúng cửa sổ trước khi gửi thao tác."),
        ["SteamLink"] = ("Link to project", "Chọn game"),
        ["SteamOpen"] = ("Open & connect", "Mở và kết nối"),
        ["SteamWarmup"] = ("Startup delay (s)", "Chờ khởi động (giây)"),
        ["LaunchOnRun"] = ("Launch on Run if closed", "Mở game khi chạy nếu đang đóng"),
        ["CancelWait"] = ("Stop waiting", "Dừng chờ"),
        ["Refresh"] = ("Refresh", "Làm mới"),
        ["ScaleToClient"] = ("Scale coordinates", "Co giãn tọa độ"),
        ["ScaleHelp"] = ("Adjust points, drag paths and visual regions from this reference size. Changing the game's layout can still move controls.",
            "Điều chỉnh điểm nhấp, đường kéo và vùng nhận diện theo kích thước gốc. Khi giao diện game đổi, các nút vẫn có thể lệch."),
        ["ProjectFilter"] = ("Automation project (*.json)|*.json", "Dự án tự động hóa (*.json)|*.json"),
        ["AllFilesFilter"] = ("All files (*.*)|*.*", "Tất cả tệp (*.*)|*.*"),
        ["RecordChoiceTitle"] = ("Where should the recording go?", "Bạn muốn đặt bản ghi ở đâu?"),
        ["RecordChoiceHelp"] = ("Append keeps your existing steps. Replace swaps them for the new recording when you stop. Cancelling a recording keeps all your steps.",
            "Ghi nối tiếp sẽ giữ các bước cũ. Ghi thay thế sẽ đổi toàn bộ các bước khi bạn dừng ghi. Nếu hủy ghi, quy trình cũ vẫn được giữ lại."),
        ["RecordAppend"] = ("Append", "Ghi nối tiếp"),
        ["RecordReplace"] = ("Replace", "Ghi thay thế"),
        ["ContinueHeldKeys"] = ("Keep shared keys down from the previous hold", "Giữ tiếp phím chung với bước trước"),
        ["ContinueHeldKeysHelp"] = ("Game modes only. For W followed by W+D, W stays down while D is pressed. A delay, skipped step or function call starts a new hold.",
            "Dùng cho hai chế độ game. Khi W nối với W+D, Studio vẫn giữ W lúc nhấn D. Độ trễ, bước bị bỏ qua hoặc lệnh gọi hàm sẽ ngắt chuỗi."),
        ["RecordHotkey"] = ("Record / stop", "Ghi / dừng ghi"),
        ["RunOnce"] = ("Run step", "Thử bước này"),
        ["RunFromHere"] = ("Run from here once", "Chạy từ đây một lần"),
        ["RunHistory"] = ("Run log", "Nhật ký chạy"),
        ["ClearLog"] = ("Clear log", "Xóa nhật ký"),
        ["LogIntro"] = ("Run a workflow to see its progress here.", "Chạy quy trình để xem diễn biến ở đây."),
        ["LogPrivacy"] = ("Only this session. Typed text and screenshots stay out of the log.",
            "Chỉ lưu trong phiên này. Nhật ký không chứa văn bản đã gõ hoặc ảnh chụp."),
        ["CheckWorkflow"] = ("Check workflow", "Kiểm tra"),
        ["CheckWorkflowHelp"] = ("Check steps and target without launching a game or sending input.",
            "Kiểm tra các bước và cửa sổ đích mà không mở game hay gửi thao tác."),
        ["DiscardScript"] = ("Restore last valid script", "Khôi phục mã hợp lệ gần nhất"),
        ["RunStepHint"] = ("Run just the selected step once, ignoring the repeat schedule.",
            "Chỉ chạy bước đang chọn một lần, bỏ qua lịch lặp."),
        ["Shortcuts"] = ("Shortcuts", "Phím tắt"),
        ["HotkeyUnavailable"] = ("Shortcut unavailable", "Phím tắt đang bận"),
        ["RecordingPaused"] = ("Waiting for target", "Chờ về cửa sổ đích"),
        ["SampleSteps"] = ("Add an example", "Thêm ví dụ"),
        ["RunOnceHelp"] = ("Inspect this example first. Choose a target and press Run when ready.",
            "Xem từng bước của ví dụ, chọn cửa sổ đích rồi nhấn Chạy khi sẵn sàng."),
        ["TargetSource"] = ("Choose a target", "Chọn đích"),
        ["EngineHelpShort"] = ("How Studio sends actions", "Cách Studio gửi thao tác"),
        ["OpenShort"] = ("Open", "Mở"),
        ["ScriptFix"] = ("Fix script", "Sửa mã lệnh"),
        ["ViewLog"] = ("View log", "Xem nhật ký"),
        ["StopRecordingShortcut"] = ("Record", "Ghi"),
        ["ExecutionDetails"] = ("Last run", "Lần chạy gần nhất"),
        ["StepCounter"] = ("steps", "bước"),
        ["TryGameMode"] = ("For games, choose 2 for foreground input or try 3 for background playback.",
            "Với game, chọn chế độ 2 để điều khiển phía trước hoặc thử chế độ 3 để chạy nền."),
        ["ShowActionBlocks"] = ("Show blocks", "Mở bảng khối"), ["HideActionBlocks"] = ("Hide blocks", "Ẩn bảng khối"), ["ShowActionBlocksHelp"] = ("Open the palette to click or drag an action into the workflow.", "Mở bảng để nhấp hoặc kéo thao tác vào quy trình."), ["HideActionBlocksHelp"] = ("Hide the palette to give the workflow more room.", "Ẩn bảng để dành thêm chỗ cho quy trình."),
        ["PinWindow"] = ("Keep window on top", "Ghim cửa sổ lên trên"), ["UnpinWindow"] = ("Stop keeping window on top", "Bỏ ghim cửa sổ"), ["MinimizeWindow"] = ("Minimize", "Thu nhỏ"), ["MaximizeWindow"] = ("Maximize", "Phóng to"), ["RestoreWindow"] = ("Restore", "Khôi phục"), ["CloseWindow"] = ("Close", "Đóng"),
        ["TargetWindow"] = ("Target window", "Cửa sổ đích"), ["ClientCoordinates"] = ("CLIENT COORDINATES", "TỌA ĐỘ VÙNG KHÁCH"), ["TargetHelp"] = ("Pick a running window or open an installed game through Steam.", "Chọn cửa sổ đang mở hoặc khởi động game đã cài qua Steam."), ["SelectWindow"] = ("Select window", "Chọn cửa sổ"), ["WindowDetails"] = ("Window details", "Thông tin cửa sổ"),
        ["Application"] = ("APPLICATION", "ỨNG DỤNG"), ["WindowTitle"] = ("WINDOW TITLE", "TIÊU ĐỀ CỬA SỔ"), ["Class"] = ("CLASS", "LỚP"), ["NotSelected"] = ("Not selected", "Chưa chọn"), ["NotCaptured"] = ("Not captured", "Chưa ghi nhận"), ["RecordedLayout"] = ("RECORDED WINDOW LAYOUT", "BỐ CỤC CỬA SỔ ĐÃ GHI"),
        ["CapturePlayback"] = ("Capture & playback", "Ghi & phát lại"), ["Recording"] = ("RECORDING", "ĐANG GHI"), ["Record"] = ("Record", "Ghi"), ["StopRecord"] = ("Stop record", "Dừng ghi"), ["CancelRecord"] = ("Cancel record", "Hủy ghi"), ["RunWorkflow"] = ("Run workflow", "Chạy quy trình"), ["Pause"] = ("Pause", "Tạm dừng"), ["Resume"] = ("Resume", "Tiếp tục"), ["StopRun"] = ("Stop run", "Dừng chạy"),
        ["RepeatMode"] = ("Run schedule", "Lịch chạy"), ["RepeatCount"] = ("Number of runs", "Số lượt chạy"), ["RepeatHelp"] = ("Choose a count, run forever, run for a duration, or stop at a clock time.", "Chọn số lần, chạy vô tận, chạy theo thời lượng hoặc dừng tại một giờ cụ thể."),
        ["RepeatCountMode"] = ("Repeat a set number", "Lặp theo số lần"), ["RepeatInfiniteMode"] = ("Run until stopped", "Chạy vô tận đến khi dừng"), ["RepeatDurationMode"] = ("Run for a duration", "Chạy trong một khoảng thời gian"), ["RepeatUntilTimeMode"] = ("Stop at a clock time", "Dừng vào giờ đã đặt"),
        ["DurationMinutes"] = ("Minutes", "Số phút"), ["StopAtTime"] = ("Stop at (HH:mm)", "Dừng lúc (HH:mm)"), ["InfiniteHelp"] = ("Runs continuously until you press Stop or the global hotkey.", "Chạy liên tục đến khi bạn nhấn Dừng hoặc phím tắt toàn cục."),
        ["Project"] = ("Project", "Dự án"), ["ModifiedHelp"] = ("An asterisk marks changes that have not been saved.", "Dấu hoa thị đánh dấu thay đổi chưa được lưu."),
        ["Workflow"] = ("Workflow", "Quy trình"), ["WorkflowHelp"] = ("Drag steps to reorder, or edit the same workflow as script.", "Kéo để đổi thứ tự, hoặc sửa cùng quy trình bằng mã lệnh."), ["AddAction"] = ("Add action", "Thêm thao tác"), ["VisualEditor"] = ("Steps", "Các bước"), ["ScriptEditor"] = ("Script", "Mã lệnh"),
        ["NoActions"] = ("Create your first workflow", "Tạo quy trình đầu tiên"), ["NoActionsHelp"] = ("Choose a window or a Steam game and press Record. You can also add steps by hand or start with an example.", "Chọn cửa sổ hoặc game Steam rồi nhấn Ghi. Bạn cũng có thể thêm từng thao tác hoặc bắt đầu từ ví dụ."), ["Edit"] = ("Edit", "Sửa"), ["Duplicate"] = ("Duplicate", "Nhân bản"), ["Delete"] = ("Delete", "Xóa"), ["ClearAll"] = ("Clear all", "Xóa tất cả"), ["Current"] = ("CURRENT", "HIỆN TẠI"),
        ["ScriptHelp"] = ("Commands include pointer, keyboard, WAIT_IMAGE, CLICK_IMAGE, WAIT_COLOR, CLICK_COLOR, WAIT, and CALL. Add # NOTE before a step.", "Các lệnh gồm chuột, bàn phím, WAIT_IMAGE, CLICK_IMAGE, WAIT_COLOR, CLICK_COLOR, WAIT và CALL. Thêm # NOTE trước một bước."),
        ["BackgroundMode"] = ("Input mode", "Chế độ điều khiển"), ["EngineActive"] = ("Engine", "Engine"),
        ["Click"] = ("Click", "Nhấp trái"), ["RightClick"] = ("Right click", "Nhấp phải"), ["DoubleClick"] = ("Double click", "Nhấp đúp"), ["Drag"] = ("Drag", "Kéo chuột"), ["Scroll"] = ("Mouse scroll", "Cuộn chuột"), ["MovePointer"] = ("Move pointer", "Di chuyển con trỏ"), ["TypeText"] = ("Type text", "Nhập văn bản"), ["KeyPress"] = ("Key press", "Nhấn phím"), ["KeyHold"] = ("Hold key", "Giữ phím"), ["Wait"] = ("Wait", "Chờ"), ["WaitForImage"] = ("Wait for image", "Chờ hình ảnh"), ["ClickImage"] = ("Click matched image", "Nhấp hình ảnh khớp"), ["WaitForColor"] = ("Wait for color", "Chờ màu"), ["ClickColor"] = ("Click matched color", "Nhấp màu khớp"), ["CallFunction"] = ("Call function", "Gọi hàm"),
        ["FunctionsTitle"] = ("Reusable functions", "Hàm dùng lại"), ["FunctionsHelp"] = ("Name a sequence once, then insert it anywhere with CALL.", "Đặt tên cho một chuỗi thao tác rồi chèn lại ở mọi nơi bằng CALL."), ["NewFunction"] = ("New function", "Hàm mới"), ["NoFunctions"] = ("No reusable functions", "Chưa có hàm dùng lại"), ["NoFunctionsHelp"] = ("Create a focused sequence for steps you use more than once.", "Tạo một chuỗi ngắn cho các bước bạn cần dùng nhiều lần."), ["FunctionEditorTitle"] = ("Edit reusable function", "Sửa hàm dùng lại"), ["FunctionEditorHelp"] = ("Write this function with the same concise commands as the main workflow.", "Viết hàm bằng cùng hệ lệnh ngắn gọn như quy trình chính."), ["FunctionName"] = ("FUNCTION NAME", "TÊN HÀM"), ["FunctionSteps"] = ("FUNCTION STEPS", "CÁC BƯỚC TRONG HÀM"), ["SaveFunction"] = ("Save function", "Lưu hàm"), ["ApplyFunctions"] = ("Apply changes", "Áp dụng thay đổi"), ["StepsLabel"] = ("steps", "bước"), ["FunctionToCall"] = ("Function to call", "Hàm cần gọi"), ["CallFunctionHelp"] = ("The called steps run here in order. Nested calls are supported; circular calls are blocked.", "Các bước trong hàm chạy lần lượt tại đây. Có thể gọi hàm lồng nhau; vòng gọi lặp sẽ bị chặn."),
        ["ScreenOverlay"] = ("Screen grid", "Lưới tọa độ"), ["ScreenOverlayHelp"] = ("Switch to the target window to see its 25-pixel client grid, current points, and the X | Y label above your pointer. The overlay never accepts input.", "Chuyển sang cửa sổ đích để xem lưới vùng khách 25 pixel, các điểm hiện có và nhãn X | Y phía trên con trỏ. Overlay không nhận thao tác."), ["ShowGrid"] = ("Grid lines", "Đường lưới"), ["MarkerColor"] = ("Marker color", "Màu điểm"), ["MarkerShape"] = ("Marker icon", "Biểu tượng điểm"), ["MarkerBlue"] = ("Blue", "Xanh dương"), ["MarkerRed"] = ("Red", "Đỏ"), ["MarkerGreen"] = ("Green", "Xanh lá"), ["MarkerAmber"] = ("Amber", "Hổ phách"), ["MarkerPurple"] = ("Purple", "Tím"), ["MarkerPin"] = ("Pin", "Ghim"), ["MarkerDiamond"] = ("Diamond", "Kim cương"), ["MarkerCrosshair"] = ("Crosshair", "Tâm ngắm"),
        ["SettingsTitle"] = ("Settings", "Cài đặt"), ["Language"] = ("Language", "Ngôn ngữ"), ["English"] = ("English", "Tiếng Anh"), ["Vietnamese"] = ("Vietnamese", "Tiếng Việt"), ["GlobalHotkeys"] = ("Global hotkeys", "Phím tắt toàn cục"), ["RunHotkey"] = ("Run / emergency stop", "Chạy / dừng khẩn cấp"), ["PauseHotkey"] = ("Pause / resume", "Tạm dừng / tiếp tục"), ["PressShortcut"] = ("Select a field and press a shortcut. Run/Stop also stops recording and releases held inputs.", "Chọn một ô rồi nhấn tổ hợp phím. Chạy/Dừng cũng dừng ghi và nhả các phím đang giữ."), ["SaveSettings"] = ("Save settings", "Lưu cài đặt"), ["Cancel"] = ("Cancel", "Hủy"), ["InputMode"] = ("Input mode", "Chế độ điều khiển"),
        ["GamePressDuration"] = ("Game key and button duration", "Thời gian giữ phím và nút chuột"),
        ["GamePressDurationHelp"] = ("Engines 2 and 3 use this duration for a tap or click. Increase it if a game misses short presses.",
            "Chế độ 2 và 3 dùng thời lượng này khi nhấn phím hoặc nhấp chuột. Hãy tăng nếu game bỏ sót thao tác nhanh."),
        ["RecordPointerPath"] = ("Record physical pointer path", "Ghi đường đi con trỏ thật"), ["RecordPointerPathHelp"] = ("Engine 2 only. Samples normal mouse movement inside the focused target and replays it with the physical pointer. Leave off when clicks alone are enough.", "Chỉ dành cho Engine 2. Lấy mẫu chuyển động chuột trong cửa sổ đích có focus và phát lại bằng con trỏ thật. Hãy tắt nếu chỉ cần các lần nhấp."),
        ["Compatibility"] = ("Foreground playback can use the physical pointer. Background playback never activates the target, but software that accepts only raw input may ignore it. No mode bypasses security or service rules.", "Phát phía trước có thể dùng con trỏ vật lý. Phát nền không kích hoạt cửa sổ đích, nhưng phần mềm chỉ nhận raw input có thể bỏ qua. Không chế độ nào vượt cơ chế bảo vệ hoặc quy định dịch vụ."),
        ["PlaybackModeHelp"] = ("Choose the engine that matches how the target receives input and whether your own focus must remain untouched.", "Chọn engine theo cách cửa sổ đích nhận input và yêu cầu giữ nguyên focus bạn đang dùng."),
        ["AutomaticMode"] = ("1 - Strict background", "1 - Nền nghiêm ngặt"), ["AutomaticModeName"] = ("Strict background", "Nền nghiêm ngặt"), ["AutomaticModeHelp"] = ("Best for standard controls. Sends semantic or Win32 input without activating the target. Games that require raw input usually ignore this mode.", "Phù hợp với điều khiển tiêu chuẩn. Gửi input ngữ nghĩa hoặc Win32 mà không kích hoạt cửa sổ đích. Game yêu cầu raw input thường bỏ qua chế độ này."),
        ["GameForegroundMode"] = ("2 - Foreground game", "2 - Game ở phía trước"), ["GameForegroundModeName"] = ("Foreground game", "Game ở phía trước"), ["GameForegroundModeHelp"] = ("Most reliable for raw-input games. Run activates the selected target once, then uses the physical pointer and normal Windows input stream.", "Tin cậy nhất với game dùng raw input. Chạy sẽ kích hoạt cửa sổ đích một lần, sau đó dùng con trỏ vật lý và luồng input Windows thông thường."),
        ["GameBackgroundMode"] = ("3 - Background game (beta)", "3 - Game chạy nền (thử nghiệm)"), ["GameBackgroundModeName"] = ("Background game", "Game chạy nền"), ["GameBackgroundModeHelp"] = ("Targets child controls and sends synthetic focus messages without activation. Delivery can be queued, but raw-input software may ignore it and processing cannot be verified.", "Nhắm tới control con và gửi thông điệp focus giả mà không kích hoạt. Input có thể được xếp gửi nhưng phần mềm raw input vẫn có thể bỏ qua và app không thể xác minh đã xử lý."),
        ["UiAutomationMode"] = ("4 - Modern controls", "4 - Điều khiển hiện đại"), ["UiAutomationModeName"] = ("Modern controls", "Điều khiển hiện đại"), ["UiAutomationModeHelp"] = ("Compatibility mode for custom modern controls. It may activate the target and interrupt typing.", "Chế độ tương thích cho điều khiển hiện đại tùy biến. Có thể kích hoạt cửa sổ đích và làm gián đoạn việc gõ."),
        ["Win32Mode"] = ("5 - Classic Win32 messages", "5 - Thông điệp Win32 cổ điển"), ["Win32ModeName"] = ("Classic Win32 messages", "Thông điệp Win32 cổ điển"), ["Win32ModeHelp"] = ("Sends direct window messages to legacy controls while leaving your pointer and focus free. Raw-input games usually ignore these messages.", "Gửi thông điệp cửa sổ trực tiếp tới điều khiển cũ, đồng thời giữ con trỏ và focus của bạn tự do. Game dùng raw input thường bỏ qua các thông điệp này."),
        ["ClientPoint"] = ("Client point", "Điểm vùng khách"), ["XCoordinate"] = ("X coordinate", "Tọa độ X"), ["YCoordinate"] = ("Y coordinate", "Tọa độ Y"), ["PickNewPoint"] = ("Pick new point", "Chọn điểm mới"), ["TestPoint"] = ("Test point", "Kiểm tra điểm"), ["CoordinateHelp"] = ("Coordinates are relative to the target's client area, not the screen.", "Tọa độ tính theo vùng khách của cửa sổ đích, không phải màn hình."),
        ["TextToType"] = ("Text to type", "Văn bản cần nhập"), ["KeyOrShortcut"] = ("Key or shortcut", "Phím hoặc tổ hợp phím"), ["ShortcutHelp"] = ("Shortcuts such as CTRL+C and ALT+F4 are also accepted.", "Cũng chấp nhận tổ hợp như CTRL+C và ALT+F4."), ["HoldDuration"] = ("Duration (milliseconds)", "Thời lượng (mili giây)"), ["HoldHelp"] = ("Held input is released when paused, stopped, or when a foreground game loses focus.", "Input đang giữ sẽ được nhả khi tạm dừng, dừng hoặc khi game phía trước mất focus."), ["StartX"] = ("Start X", "X bắt đầu"), ["StartY"] = ("Start Y", "Y bắt đầu"), ["EndX"] = ("End X", "X kết thúc"), ["EndY"] = ("End Y", "Y kết thúc"), ["DragHelp"] = ("Game foreground mode moves the physical pointer along this client-relative path.", "Chế độ game phía trước di chuyển con trỏ thật theo đường đi tương đối với vùng khách này."), ["WaitDuration"] = ("Wait duration", "Thời gian chờ"), ["Milliseconds"] = ("Milliseconds", "Mili giây"), ["MillisecondHelp"] = ("1000 milliseconds equals one second.", "1000 mili giây bằng một giây."),
        ["ImageTemplate"] = ("Image template", "Ảnh mẫu"), ["NoImageTemplate"] = ("No PNG selected", "Chưa chọn PNG"), ["ChoosePng"] = ("Choose PNG", "Chọn PNG"), ["ClearTemplate"] = ("Clear image", "Xóa ảnh"), ["Similarity"] = ("Similarity (percent)", "Độ tương đồng (phần trăm)"), ["ImageTimeout"] = ("Timeout (ms)", "Thời gian chờ tối đa (ms)"), ["PollInterval"] = ("Scan interval (ms)", "Chu kỳ quét (ms)"), ["SearchRegion"] = ("Search region", "Vùng quét"), ["ImageScanHelp"] = ("Set W and H to zero to scan the full client area. A smaller region is faster and reduces false matches.", "Đặt W và H bằng 0 để quét toàn vùng khách. Vùng nhỏ hơn sẽ nhanh hơn và giảm khớp nhầm."), ["WaitForDisappear"] = ("Continue when the image disappears", "Tiếp tục khi hình ảnh biến mất"), ["RightClickMatchedImage"] = ("Right click the matched image", "Nhấp phải hình ảnh khớp"), ["OffsetX"] = ("Click offset X", "Độ lệch nhấp X"), ["OffsetY"] = ("Click offset Y", "Độ lệch nhấp Y"),
        ["TargetColor"] = ("Target color", "Màu mục tiêu"), ["HexColor"] = ("HEX", "HEX"), ["RGBColor"] = ("RGB", "RGB"), ["ColorTolerance"] = ("Color tolerance", "Sai số màu"), ["MinimumPixels"] = ("Minimum pixel area", "Diện tích pixel tối thiểu"), ["ColorStripHelp"] = ("Choose on the color strip or enter #RRGGBB or RGB. Tolerance allows nearby shades.", "Chọn trên thanh màu hoặc nhập #RRGGBB hay RGB. Sai số cho phép nhận các sắc độ gần nhau."), ["WaitForColorDisappear"] = ("Continue when the color disappears", "Tiếp tục khi màu biến mất"), ["RightClickMatchedColor"] = ("Right click the matched color", "Nhấp phải màu khớp"),
        ["WheelDelta"] = ("Wheel delta", "Độ cuộn bánh xe"), ["ScrollHelp"] = ("Positive scrolls up, negative scrolls down. One wheel notch is 120.", "Số dương cuộn lên, số âm cuộn xuống. Một nấc bánh xe là 120."),
        ["EditActionHelp"] = ("Edit the action, then save it back to the workflow.", "Sửa thao tác rồi lưu lại vào quy trình."), ["DelayBefore"] = ("Delay before this action (ms)", "Độ trễ trước thao tác (ms)"), ["ActionEnabled"] = ("Action enabled", "Bật thao tác"), ["ActionNote"] = ("Optional note", "Ghi chú tùy chọn"), ["ActionNoteHelp"] = ("Shown inline in the workflow and preserved in project files and DSL.", "Hiển thị ngay trong quy trình và được giữ trong tệp dự án lẫn DSL."), ["SaveAction"] = ("Save action", "Lưu thao tác"),
        ["Add"] = ("Add", "Thêm"), ["OpenProjectDialog"] = ("Open automation project", "Mở dự án tự động hóa"), ["SaveProjectDialog"] = ("Save automation project", "Lưu dự án tự động hóa"),
        ["Ready"] = ("Ready - Select a target window to begin", "Sẵn sàng - Chọn cửa sổ đích để bắt đầu"), ["NoTarget"] = ("No target selected", "Chưa chọn cửa sổ đích")
    };

    public static string Get(string key) => Text.TryGetValue(key, out var value) ? (_language == "vi" ? value.Vi : value.En) : key;

    public static void Apply(string language)
    {
        _language = language.Equals("vi", StringComparison.OrdinalIgnoreCase) ? "vi" : "en";
        if (Application.Current is { } app) foreach (var item in Text) app.Resources[item.Key] = _language == "vi" ? item.Value.Vi : item.Value.En;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }
}
