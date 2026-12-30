using System.Globalization;
using System.Text;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal enum ActionGroup { All, Pointer, Keyboard, Vision, Flow }

/// <summary>Only editor commands, never values from the open project or its history.</summary>
internal sealed record ActionChoice(string Key, ActionGroup Group, string English, string Vietnamese,
    string Keywords, Func<AutomationAction> Create)
{
    public string Name => LocalizationService.Get(Key);
    public string Description => LocalizationService.Language == "vi" ? Vietnamese : English;
    public string Category => ActionCatalog.GroupName(Group);
    public string AccessibleName => $"{Name}. {Description}";
}

internal static class ActionCatalog
{
    internal static readonly IReadOnlyList<ActionChoice> All = Array.AsReadOnly<ActionChoice>(
    [
        new("Click", ActionGroup.Pointer, "Click a point in the target window.", "Nhấp một điểm trong cửa sổ đã chọn.",
            "click left click nhap trai bam chuot", () => new ClickAction()),
        new("RightClick", ActionGroup.Pointer, "Open a context menu at a point.", "Mở trình đơn chuột phải tại một điểm.",
            "right click right_click nhap phai menu", () => new RightClickAction()),
        new("DoubleClick", ActionGroup.Pointer, "Click twice at the same point.", "Nhấp hai lần vào cùng một điểm.",
            "double click double_click nhap dup 2 lan", () => new DoubleClickAction()),
        new("Drag", ActionGroup.Pointer, "Hold the left button or drag along a path.", "Giữ chuột trái tại chỗ hoặc kéo theo đường đi.",
            "drag drop hold mouse keo tha giu chuot duong di", () => new DragAction()),
        new("Scroll", ActionGroup.Pointer, "Scroll up or down at a point.", "Cuộn lên hoặc xuống tại một điểm.",
            "mouse scroll wheel cuon chuot lan", () => new ScrollAction()),
        new("MovePointer", ActionGroup.Pointer, "Move to a point without clicking.", "Di chuyển con trỏ tới một điểm mà không nhấp.",
            "move pointer cursor hover di chuyen con tro", () => new MovePointerAction()),
        new("KeyPress", ActionGroup.Keyboard, "Press a key or shortcut once.", "Nhấn một phím hoặc tổ hợp phím một lần.",
            "key press hotkey shortcut nhan phim to hop phim tat", () => new KeyPressAction()),
        new("KeyHold", ActionGroup.Keyboard, "Hold one or more keys for a set time.", "Giữ một hoặc nhiều phím trong khoảng thời gian đặt trước.",
            "hold key giu phim W+D", () => new KeyHoldAction()),
        new("TypeText", ActionGroup.Keyboard, "Enter a line of text in the target.", "Nhập nội dung vào cửa sổ đã chọn.",
            "type text nhap van ban go chu", () => new TypeTextAction()),
        new("WaitForColor", ActionGroup.Vision, "Wait for a color to appear or disappear.", "Chờ một màu xuất hiện hoặc biến mất.",
            "wait_color wait for color colour cho mau doi mau bien mat", () => new WaitForColorAction()),
        new("ClickColor", ActionGroup.Vision, "Click the area that matches a color.", "Tìm vùng đúng màu rồi nhấp vào đó.",
            "click_color click matched color colour nhap mau khop tim mau", () => new ClickColorAction()),
        new("WaitForImage", ActionGroup.Vision, "Wait for an image to appear or disappear.", "Chờ một ảnh mẫu xuất hiện hoặc biến mất.",
            "wait_image wait for image template png cho hinh anh bien mat", () => new WaitForImageAction()),
        new("ClickImage", ActionGroup.Vision, "Find an image and click its position.", "Tìm ảnh mẫu rồi nhấp vào vị trí khớp.",
            "click_image click matched image template png nhap hinh anh khop tim anh", () => new ClickImageAction()),
        new("Wait", ActionGroup.Flow, "Pause for a fixed time between steps.", "Chờ một khoảng thời gian rồi chạy bước tiếp theo.",
            "wait delay sleep pause time milliseconds cho dung doi giay", () => new WaitAction()),
        new("CallFunction", ActionGroup.Flow, "Reuse a named group of steps.", "Gọi lại một nhóm bước đã đặt tên.",
            "call function reuse goi ham dung lai", () => new CallFunctionAction())
    ]);

    // Show one-click, keyboard and visual steps above the fold. The block shelf
    // and filtered groups retain their consistent, category-specific order.
    private static readonly string[] FirstChoices = ["Click", "KeyPress", "KeyHold", "Wait", "WaitForColor", "Drag", "WaitForImage"];
    private static readonly IReadOnlyList<ActionChoice> Browse = All.OrderBy(item =>
        Array.IndexOf(FirstChoices, item.Key) is var position && position >= 0 ? position : FirstChoices.Length).ToArray();

    internal static ActionChoice? Find(string key) =>
        All.FirstOrDefault(item => item.Key.Equals(key, StringComparison.Ordinal));

    internal static string GroupName(ActionGroup group) => LocalizationService.Get("ActionGroup" + group);

    internal static IReadOnlyList<ActionChoice> Search(string? query, ActionGroup group = ActionGroup.All)
    {
        var term = Fold(query ?? "");
        var tokens = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = All.Where(choice => group == ActionGroup.All || choice.Group == group);
        if (tokens.Length == 0) return group == ActionGroup.All ? Browse : matches.ToArray();
        return matches.Select(choice => (choice, rank: Rank(choice, term, tokens)))
            .Where(hit => hit.rank >= 0).OrderBy(hit => hit.rank).Select(hit => hit.choice).ToArray();
    }

    private static int Rank(ActionChoice item, string term, string[] tokens)
    {
        var title = Fold(item.Name);
        var id = Fold(item.Key);
        if (title == term || id == term) return 0;
        if (title.StartsWith(term, StringComparison.Ordinal) || id.StartsWith(term, StringComparison.Ordinal)) return 1;
        var words = title + " " + id + " " + Fold(item.Keywords) + " " + GroupKeywords(item.Group);
        if (tokens.All(t => words.Contains(t, StringComparison.Ordinal))) return 2;
        return -1;
    }

    private static string GroupKeywords(ActionGroup group) => group switch
    {
        ActionGroup.Pointer => "mouse chuot",
        ActionGroup.Keyboard => "keyboard ban phim",
        ActionGroup.Vision => "vision nhan dien",
        ActionGroup.Flow => "flow luong",
        _ => ""
    };

    private static string Fold(string text)
    {
        try { text = text.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { return text.Trim().ToLowerInvariant(); }
        var result = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(ch) || ch is '_' or '-')
            {
                if (result.Length != 0 && result[^1] != ' ') result.Append(' ');
                continue;
            }
            result.Append(ch is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(ch));
        }
        return result.ToString().TrimEnd();
    }
}
