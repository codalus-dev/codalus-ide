# 0136. The live agent in Windows Forms and WinUI 3 apps

- **Status:** accepted (M72c, 2026-12-16; D64's defaults, under the maintainer's standing go-ahead for the milestones, pending their review)
- **Date:** 2026-12-16
- **Deciders:** maintainer
- **Builds on:** [ADR 0052](0052-live-visual-tree.md) (the Live Visual Tree's agent and its protocol), [ADR 0072](0072-wpf-previewer-hosting.md) (the WPF agent), [ADR 0074](0074-maui-on-windows-and-winui.md) (WinUI 3 apps), [ADR 0135](0135-maui-live-agent.md) (the MAUI agent)

## Context

M72's last part gives the Live Visual Tree to the two Windows UI frameworks that had none: Windows Forms and WinUI 3. D64 settled that the live trees come from an agent in the app, with nothing of the platform vendors' shipped.

- **Windows Forms** is part of .NET's Windows Desktop framework, which every Windows Forms app has: `Application.OpenForms`, the controls' `Controls`, `TypeDescriptor` for the properties the Properties window shows (with their converters and `ShouldSerializeValue`), `DataBindings`. A form's controls are declared in its `InitializeComponent`, not in XAML.
- **WinUI 3** is the app's own Windows App SDK (`Microsoft.WinUI`, a C#/WinRT projection). Its public API has the visual tree (`VisualTreeHelper`), hit testing (`FindElementsInHostCoordinates`), dependency properties (static `…Property` properties on each type), `ReadLocalValue`, conversion as XAML does it (`XamlBindingHelper.ConvertValue`) and each window's `DispatcherQueue`. It has no list of the app's windows (`Window.Current` is null in desktop apps), no logical tree, and no adorner layer. Its XAML diagnostics interface (`InitializeXamlDiagnosticsEx`) is native COM, which the classic IDE's tools use; a .NET agent can't host it without a native component.
- An unpackaged WinUI app is a .NET process the IDE starts, so `DOTNET_STARTUP_HOOKS` reaches it; a packaged one is started by Windows (ADR 0074), which doesn't pass the IDE's environment.

## Decisions

1. **One agent for both, `Codalus.Windows.LiveAgent`** (net8.0-windows, Windows Forms referenced, WinUI by reflection), shipped in `wpfpreviewer/liveagent/`, the Windows-only helper folder. The hook finds which app it's in (WinUI's application type first, then Windows Forms'), and does nothing in a process with neither, as the other agents do. It speaks ADR 0052's protocol, so the shell's tool windows serve it as they are. `LiveAgentFor` picks it for a Windows Forms app or an unpackaged WinUI app on .NET 8 or later, after WPF.
2. **WinUI through reflection** on the app's loaded projection: no reference to the Windows App SDK, so the agent ships nothing of it and works with the version the app has.
3. **The windows of a WinUI app** are the windows the app's `Application` keeps in its fields (and static fields), and the windows those keep, open ones only (their `AppWindow` isn't null). That covers the templates' `App` (`m_window`) and apps that open more windows from the first; a window kept nowhere isn't listed (the docs say so).
4. **The trees.** Windows Forms: a form's controls, a tool strip's items, a drop-down item's items; the logical and visual trees are the same. WinUI: the declared tree is a window's content, a content or user control's content, a panel's children, a border's or viewbox's child, an items control's element items; the visual tree is `VisualTreeHelper`'s, and what the declared tree of its window doesn't have is templated.
5. **Properties.** Windows Forms: `TypeDescriptor`'s browsable properties, sourced `Binding` (a data binding), `Local` (`ShouldSerializeValue`, what the designer writes) or `Default`; set through the property's converter. WinUI: the type's dependency properties that have a CLR property, and common attached ones set locally (`Grid`, `Canvas`, `ToolTipService`, `AutomationProperties`), sourced `Binding` (the local value is a binding expression), `Local`, `Style` (a setter of the element's style or what it's based on) or `Default`; set with `XamlBindingHelper.ConvertValue`.
6. **Highlight and pick are the agent's own Win32 windows**, the same for both: four thin topmost windows along the element's screen bounds that clicks pass through, and for pick an almost transparent window over each app window that takes the next click (so it selects without clicking) and gives its screen point. WinUI's bounds are its element's bounds in the window times the rasterization scale, from the window's client origin.
7. **Go to XAML.** WinUI: the nearest XAML class around the element (its type implements the XAML compiler's `IComponentConnector`) and the declared steps from it, as the C# host's XAML tree names them, so the shell's existing path matching opens the tag. Windows Forms: the class whose `InitializeComponent` creates the control (the nearest container with its own `InitializeComponent`: the form, or the user control the control is in) and the control's name; the shell finds `name = new …` (`this.`, `Me.`) in that class's files, the designer file first, else the method (`WinFormsSourceLocator`).
8. **Not yet** (`TODO(issue)`): XAML Hot Reload for WinUI (it has no runtime loader into an existing instance; the shell doesn't send WinUI files), failed bindings, XAML breakpoints, Break When Value Changes, the style explanation and the desktop-app tools for agents; packaged WinUI apps.

## Consequences

- Every Windows UI framework the IDE runs has a Live Visual Tree, with no vendor binary shipped.
- The WinUI side depends on the projection's names (types, members), not a version: a rename in a future Windows App SDK costs a feature, and its error names the missing type.
- The agent's windows are plain Win32, so they work the same in both frameworks and never touch the app's own tree.
- Tests run on Windows: the agent in samples/WindowsDesktop's Windows Forms app end to end, the shell's Go to code, and the WinUI app's tree and Go to XAML in the shell's WinUI run; the designer-code locator and the hook's "neither kind of app" check run on every OS.
