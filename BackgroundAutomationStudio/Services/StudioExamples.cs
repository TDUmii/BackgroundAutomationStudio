using System.IO;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

/// <summary>Static, editable local examples. Loading a template never touches a running window or Steam.</summary>
internal static class StudioExamples
{
    private static readonly string[] VietnameseNotes =
    [
        "Chờ thanh tiêu đề và hai nhân vật xuất hiện ở vị trí ban đầu.",
        "Chỉ tiếp tục khi thấy mục chơi cục bộ.",
        "Chờ màn hình chọn hai người chơi.",
        "Chỉ xác nhận khi ô Có được tô sáng.",
        "Kiểm tra cửa giữa sảnh đã mở.",
        "Đưa cả hai nhân vật đến cửa giữa sảnh.",
        "Chờ khung chọn bao quanh màn đầu tiên.",
        "Đợi chìa khóa và cả hai nhân vật xuất hiện rồi mới di chuyển.",
        "Đẩy khối bên trái, nhảy lấy chìa khóa rồi kiểm tra lại.",
        "Hai nhân vật cùng đẩy khối bên phải đến khi cửa mở.",
        "Lùi lại, kiểm tra cả hai cùng đứng trước cửa rồi đi vào.",
        "Kiểm tra thông báo qua màn và vương miện khi quay lại màn chọn."
    ];

    internal static AutomationProject PicoParkClassic(string language)
    {
        using var resource = typeof(StudioExamples).Assembly.GetManifestResourceStream("Studio.Examples.PicoParkClassic.json")
            ?? throw new InvalidDataException("The bundled example is unavailable.");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        var project = ProjectIntegrity.Read(bytes.ToArray(), CancellationToken.None);
        if (project.GameLock is not { AppId: 461040, Mode: PlaybackModes.GameForeground })
            throw new InvalidDataException("Unexpected Steam profile.");
        if (language == "vi")
        {
            project.Name = "PICO PARK Classic - Cục bộ 1-1";
            var annotated = project.Actions.Where(step => step.Note.Length > 0).ToArray();
            if (annotated.Length != VietnameseNotes.Length) throw new InvalidDataException("Missing example notes.");
            for (var i = 0; i < annotated.Length; i++) annotated[i].Note = VietnameseNotes[i];
        }
        return project;
    }
}
