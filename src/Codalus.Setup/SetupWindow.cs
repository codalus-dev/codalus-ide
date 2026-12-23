using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Codalus.Setup;

/// <summary>
/// Setup's dialogs: Windows' own task dialogs and folder picker, which bring the keyboard, screen readers, scaling and
/// high contrast with them.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class SetupWindow
{
    private const int InstallButton = 100;
    private const int ChangeButton = 101;
    private const int CancelButton = 2; // IDCANCEL: Escape and the close box too

    /// <summary>Shows the folder and lets the user change it. Null when they cancel.</summary>
    public static string? AskForFolder(SetupText text, SetupPayload payload, string defaultFolder, Func<string, DriveState> drive)
    {
        var size = payload.InstalledSize;
        var folder = InstallFolder.Default(defaultFolder, size, drive);
        var button = Show(new Dialog
        {
            Title = text["title"],
            Heading = text.Format("heading", payload.Version),
            Content = text.Describe(folder, size),
            Footer = text["scope"],
            Buttons = [(InstallButton, text["install"]), (ChangeButton, text["change"]), (CancelButton, text["cancel"])],
            Default = InstallButton,
            Created = window => Enable(window, InstallButton, folder.Problem == FolderProblem.None),
            Clicked = (window, id) =>
            {
                if (id != ChangeButton)
                {
                    return true;
                }

                if (PickFolder(window, text["pick"], folder.Path) is { } picked)
                {
                    folder = InstallFolder.For(picked, size, drive);
                    SetContent(window, text.Describe(folder, size));
                    Enable(window, InstallButton, folder.Problem == FolderProblem.None);
                }

                return false;
            },
        });
        return button == InstallButton ? folder.Path : null;
    }

    /// <summary>Whether to install over the app in <paramref name="folder"/>.</summary>
    public static bool AskToInstallOver(SetupText text, SetupPayload payload, string folder, Func<bool> isRunning) =>
        Show(new Dialog
        {
            Title = text["title"],
            Heading = text.Format("over", payload.Version),
            Content = folder,
            Footer = text["overScope"],
            Buttons = [(InstallButton, text["install"]), (CancelButton, text["cancel"])],
            Default = InstallButton,
            Clicked = (window, id) =>
            {
                if (id != InstallButton || !isRunning())
                {
                    return true;
                }

                SetContent(window, folder + "\n\n" + text["running"]);
                return false;
            },
        }) == InstallButton;

    /// <summary>Runs <paramref name="work"/> behind a progress bar that can't be cancelled.</summary>
    public static int Wait(SetupText text, Func<int> work)
    {
        var task = Task.Run(work);
        Show(new Dialog
        {
            Title = text["title"],
            Heading = text["installing"],
            Buttons = [(CancelButton, text["cancel"])],
            Default = CancelButton,
            Busy = true,
            Created = window => Enable(window, CancelButton, false),
            Clicked = (_, _) => task.IsCompleted,
            Tick = window =>
            {
                if (task.IsCompleted)
                {
                    Enable(window, CancelButton, true);
                    SendMessage(window, TdmClickButton, CancelButton, 0);
                }
            },
        });
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Runs <paramref name="work"/> behind a progress bar. Null when the user cancels.</summary>
    public static string? Prepare(SetupText text, Func<CancellationToken, string> work)
    {
        using var cancellation = new CancellationTokenSource();
        var task = Task.Run(() => work(cancellation.Token));
        if (!task.Wait(300))
        {
            Show(new Dialog
            {
                Title = text["title"],
                Heading = text["preparing"],
                Buttons = [(CancelButton, text["cancel"])],
                Default = CancelButton,
                Busy = true,
                Tick = window =>
                {
                    if (task.IsCompleted)
                    {
                        SendMessage(window, TdmClickButton, CancelButton, 0);
                    }
                },
            });
            if (!task.IsCompleted)
            {
                cancellation.Cancel();
            }
        }

        try
        {
            return task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static void ShowError(SetupText text, string message) =>
        Show(new Dialog { Title = text["title"], Heading = message, Error = true, Buttons = [], Default = 0 });

    // ------------------------------------------------------------------ the task dialog

    private sealed class Dialog
    {
        public required string Title { get; init; }

        public required string Heading { get; init; }

        public string Content { get; init; } = string.Empty;

        public string? Footer { get; init; }

        /// <summary>Its buttons; none for Windows' own Close.</summary>
        public required (int Id, string Text)[] Buttons { get; init; }

        public required int Default { get; init; }

        public bool Error { get; init; }

        public bool Busy { get; init; }

        public Action<nint>? Created { get; init; }

        /// <summary>Whether the button closes the dialog.</summary>
        public Func<nint, int, bool>? Clicked { get; init; }

        public Action<nint>? Tick { get; init; }

        /// <summary>What a handler threw, to be thrown again once the dialog is closed: nothing may cross Windows' frames.</summary>
        public Exception? Failure { get; set; }
    }

    private static int Show(Dialog dialog)
    {
        var strings = new List<nint>();
        nint Text(string value)
        {
            var pointer = Marshal.StringToHGlobalUni(value);
            strings.Add(pointer);
            return pointer;
        }

        var handle = GCHandle.Alloc(dialog);
        try
        {
            var buttons = stackalloc TaskDialogButton[Math.Max(1, dialog.Buttons.Length)];
            for (var i = 0; i < dialog.Buttons.Length; i++)
            {
                buttons[i] = new TaskDialogButton { Id = dialog.Buttons[i].Id, Text = Text(dialog.Buttons[i].Text) };
            }

            var config = new TaskDialogConfig
            {
                Size = (uint)sizeof(TaskDialogConfig),
                Instance = GetModuleHandle(null),
                Flags = TdfAllowCancellation | TdfSizeToContent
                    | (dialog.Tick is not null ? TdfCallbackTimer : 0)
                    | (dialog.Busy ? TdfShowMarqueeProgressBar : 0),
                CommonButtons = dialog.Buttons.Length == 0 ? TdcbfCloseButton : 0,
                WindowTitle = Text(dialog.Title),
                MainIcon = dialog.Error ? TdErrorIcon : ApplicationIcon,
                MainInstruction = Text(dialog.Heading),
                Content = dialog.Content.Length > 0 ? Text(dialog.Content) : 0,
                ButtonCount = (uint)dialog.Buttons.Length,
                Buttons = buttons,
                DefaultButton = dialog.Default,
                Footer = dialog.Footer is { } footer ? Text(footer) : 0,
                Callback = &OnNotification,
                CallbackData = GCHandle.ToIntPtr(handle),
            };
            if (!dialog.Error && LoadIcon(config.Instance, ApplicationIcon) == 0)
            {
                config.MainIcon = 0;
            }

            int pressed;
            Marshal.ThrowExceptionForHR(TaskDialogIndirect(&config, &pressed, null, null));
            if (dialog.Failure is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }

            return pressed;
        }
        finally
        {
            handle.Free();
            strings.ForEach(Marshal.FreeHGlobal);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnNotification(nint window, uint notification, nuint wParam, nint lParam, nint data)
    {
        var dialog = (Dialog)GCHandle.FromIntPtr(data).Target!;
        try
        {
            switch (notification)
            {
                case TdnCreated:
                    if (dialog.Busy)
                    {
                        SendMessage(window, TdmSetProgressBarMarquee, 1, 0);
                    }

                    // Started from a browser's download list, it would open behind the browser.
                    SetForegroundWindow(window);
                    dialog.Created?.Invoke(window);
                    break;
                case TdnTimer:
                    dialog.Tick?.Invoke(window);
                    break;
                case TdnButtonClicked:
                    return dialog.Failure is null && dialog.Clicked is { } clicked && !clicked(window, (int)wParam) ? KeepOpen : 0;
            }
        }
        catch (Exception ex)
        {
            dialog.Failure = ex;
            SendMessage(window, TdmClickButton, CancelButton, 0);
        }

        return 0;
    }

    private static void SetContent(nint window, string content)
    {
        fixed (char* text = content)
        {
            SendMessage(window, TdmSetElementText, TdeContent, (nint)text);
        }
    }

    private static void Enable(nint window, int button, bool enabled) => SendMessage(window, TdmEnableButton, (nuint)button, enabled ? 1 : 0);

    // ------------------------------------------------------------------ the folder picker

    private static string? PickFolder(nint owner, string title, string current)
    {
        var classId = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"); // FileOpenDialog
        var interfaceId = typeof(IFileDialog).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(in classId, 0, ClsctxInprocServer, in interfaceId, out var dialog));
        dialog.GetOptions(out var options);
        dialog.SetOptions(options | FosPickFolders | FosForceFileSystem | FosNoChangeDir);
        dialog.SetTitle(title);

        // Opens in the nearest folder that exists around the one shown.
        for (var start = Path.GetDirectoryName(current); start is not null; start = Path.GetDirectoryName(start))
        {
            if (Directory.Exists(start) && SHCreateItemFromParsingName(start, 0, typeof(IShellItem).GUID, out var startItem) >= 0)
            {
                dialog.SetFolder(startItem);
                break;
            }
        }

        var result = dialog.Show(owner);
        if (result == ErrorCancelled)
        {
            return null;
        }

        Marshal.ThrowExceptionForHR(result);
        dialog.GetResult(out var item);
        item.GetDisplayName(SigdnFileSystemPath, out var path);
        return path;
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
    internal partial interface IFileDialog
    {
        [PreserveSig]
        int Show(nint owner);

        void SetFileTypes(uint count, nint types);

        void SetFileTypeIndex(uint index);

        void GetFileTypeIndex(out uint index);

        void Advise(nint events, out uint cookie);

        void Unadvise(uint cookie);

        void SetOptions(uint options);

        void GetOptions(out uint options);

        void SetDefaultFolder(IShellItem folder);

        void SetFolder(IShellItem folder);

        void GetFolder(out IShellItem folder);

        void GetCurrentSelection(out IShellItem item);

        void SetFileName(string name);

        void GetFileName(out string name);

        void SetTitle(string title);

        void SetOkButtonLabel(string text);

        void SetFileNameLabel(string label);

        void GetResult(out IShellItem item);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    internal partial interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid interfaceId, out nint result);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint form, out string name);
    }

    // ------------------------------------------------------------------ Windows

    private const int ApplicationIcon = 32512; // the resource .NET gives a program's icon
    private const nint TdErrorIcon = 0xFFFE;
    private const uint TdfAllowCancellation = 0x0008;
    private const uint TdfShowMarqueeProgressBar = 0x0400;
    private const uint TdfCallbackTimer = 0x0800;
    private const uint TdfSizeToContent = 0x01000000;
    private const uint TdcbfCloseButton = 0x0020;
    private const uint TdnCreated = 0;
    private const uint TdnButtonClicked = 2;
    private const uint TdnTimer = 4;
    private const uint TdmClickButton = 0x0466;
    private const uint TdmSetProgressBarMarquee = 0x046B;
    private const uint TdmSetElementText = 0x046C;
    private const uint TdmEnableButton = 0x046F;
    private const nuint TdeContent = 0;
    private const int KeepOpen = 1; // S_FALSE
    private const uint ClsctxInprocServer = 1;
    private const uint FosNoChangeDir = 0x8;
    private const uint FosPickFolders = 0x20;
    private const uint FosForceFileSystem = 0x40;
    private const uint SigdnFileSystemPath = 0x80058000;
    private const int ErrorCancelled = unchecked((int)0x800704C7);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogButton
    {
        public int Id;
        public nint Text;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogConfig
    {
        public uint Size;
        public nint Parent;
        public nint Instance;
        public uint Flags;
        public uint CommonButtons;
        public nint WindowTitle;
        public nint MainIcon;
        public nint MainInstruction;
        public nint Content;
        public uint ButtonCount;
        public TaskDialogButton* Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public nint RadioButtons;
        public int DefaultRadioButton;
        public nint VerificationText;
        public nint ExpandedInformation;
        public nint ExpandedControlText;
        public nint CollapsedControlText;
        public nint FooterIcon;
        public nint Footer;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint, int> Callback;
        public nint CallbackData;
        public uint Width;
    }

    [LibraryImport("comctl32.dll")]
    private static partial int TaskDialogIndirect(TaskDialogConfig* config, int* button, int* radioButton, int* verification);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out IFileDialog dialog);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid interfaceId, out IShellItem item);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    private static partial nint LoadIcon(nint instance, nint name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);
}
