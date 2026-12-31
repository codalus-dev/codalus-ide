using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Codalus.Shell.Editor;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Solution Explorer's drag payload: macOS AppKit needs a format on each <see cref="DataTransferItem"/> that the
/// pasteboard holds, or <c>beginDraggingSessionWithItems</c> throws <c>NSGenericException</c> (#837); that format must
/// not be text, which the code editor and other apps would insert where the file is dropped.
/// </summary>
public sealed class SolutionExplorerDragDropTests
{
    [Fact]
    public void Drag_payload_has_a_platform_format_alongside_the_in_process_paths()
    {
        var path = Path.Combine(Path.GetTempPath(), "codalus-drag", "Program.cs");

        IDataTransfer transfer = SolutionExplorerView.CreateDragData([path]);

        var item = Assert.Single(transfer.Items);
        Assert.Equal([path], Assert.IsType<string[]>(item.TryGetValue(SolutionExplorerView.s_paths)));
        Assert.Equal(path, item.TryGetValue(SolutionExplorerView.s_platformPath));
        Assert.Equal(DataFormatKind.Application, SolutionExplorerView.s_platformPath.Kind);
        Assert.False(transfer.Contains(DataFormat.Text));
        Assert.False(transfer.Contains(DataFormat.File));
    }

    [AvaloniaFact]
    public void Dropping_a_file_on_the_code_editor_leaves_its_text_alone()
    {
        const string Code = "class C\n{\n}\n";
        var path = Path.Combine(Path.GetTempPath(), "codalus-drag", "Program.cs");
        var editor = new CodeTextEditor { Text = Code };
        var window = new Window { Width = 400, Height = 300, Content = editor };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Drop(window, SolutionExplorerView.CreateDragData([path]));
        Assert.Equal(Code, editor.Text);

        // The check above means something only if the editor takes a text drop here, as AvaloniaEdit does by default.
        var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("// dropped"));
        Drop(window, text);
        Assert.Contains("// dropped", editor.Text, StringComparison.Ordinal);
    }

    private static void Drop(Window window, IDataTransfer data)
    {
        var at = new Point(60, 20);
        window.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
        window.DragDrop(at, RawDragEventType.DragOver, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
        window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Move | DragDropEffects.Copy, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }
}
