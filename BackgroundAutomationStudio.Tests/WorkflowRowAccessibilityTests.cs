using System.Globalization;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Tests;

public sealed class WorkflowRowAccessibilityTests
{
    [Theory]
    [InlineData("en", "Step 6, ", "Enable step 6, ", ", skipped", ", running")]
    [InlineData("vi", "Bước 6, ", "Bật bước 6, ", ", bỏ qua", ", đang chạy")]
    public void RowsIdentifyPositionAndStateWithoutReadingPrivateData(string language, string row, string toggle, string skip, string live)
    {
        var action = new TypeTextAction { Text = "private test input", Note = "private test note" };
        var converter = new ActionPresentation();
        string Label(string mode) => Assert.IsType<string>(converter.Convert(
            [action, language, 5], typeof(string), mode, CultureInfo.InvariantCulture));

        var initial = Label("Step");
        Assert.StartsWith(row, initial);
        Assert.StartsWith(toggle, Label("Enable"));
        Assert.DoesNotContain("private", initial);
        Assert.DoesNotContain("private", Label("Enable"));
        action.Enabled = false;
        Assert.Equal(initial + skip, Label("Step"));
        action.Enabled = true;
        action.IsCurrent = true;
        Assert.Equal(initial + live, Label("Step"));
        action.IsCurrent = false;
        Assert.Equal(initial, Label("Step"));
    }

    [Theory]
    [InlineData("en", "Hold left button")]
    [InlineData("vi", "Giữ chuột trái")]
    public void ARecycledRowDoesNotExposeNegativeOrStalePositions(string language, string name)
    {
        var action = new DragAction { StartX = 20, StartY = 10, EndX = 20, EndY = 10, Milliseconds = 500 };
        var converter = new ActionPresentation();
        string Label(object position) => Assert.IsType<string>(converter.Convert(
            [action, language, position], typeof(string), "Step", CultureInfo.InvariantCulture));

        Assert.Equal(name, Label(-1));
        Assert.Equal(name, Label(System.Windows.DependencyProperty.UnsetValue));
        Assert.Contains("1, " + name, Label(0));
        Assert.Contains("249999, " + name, Label(249998));
    }
}
