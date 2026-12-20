using Avalonia.Input;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Regression tests for Solution Explorer drag-and-drop payloads: macOS AppKit requires at least one
/// pasteboard-serializable format on each <see cref="DataTransferItem"/> or <c>beginDraggingSessionWithItems</c>
/// throws <c>NSGenericException</c>.
/// </summary>
public sealed class SolutionExplorerDragDropTests
{
    [Fact]
    public void Drag_payload_includes_pasteboard_text_alongside_in_process_paths()
    {
        var path = Path.Combine(Path.GetTempPath(), "codalus-drag", "Program.cs");

        IDataTransfer transfer = SolutionExplorerView.CreateDragData(path);

        var item = Assert.Single(transfer.Items);
        Assert.Equal([path], Assert.IsType<string[]>(item.TryGetValue(SolutionExplorerView.s_paths)));
        Assert.Equal(path, item.TryGetValue(DataFormat.Text));
        Assert.True(transfer.Contains(SolutionExplorerView.s_paths));
        Assert.False(transfer.Contains(DataFormat.File));
    }
}
