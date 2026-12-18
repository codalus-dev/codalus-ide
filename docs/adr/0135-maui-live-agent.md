# 0135. The live agent in .NET MAUI apps

- **Status:** accepted (M72b, 2026-12-16; D64's defaults, under the maintainer's standing go-ahead for the milestones, pending their review)
- **Date:** 2026-12-16
- **Deciders:** maintainer
- **Builds on:** [ADR 0052](0052-live-visual-tree.md) (the Live Visual Tree's agent and its protocol), [ADR 0072](0072-wpf-previewer-hosting.md) (an agent of its own per UI framework), [ADR 0134](0134-maui-previewer.md) (the MAUI previewer, its paths)

## Context

Avalonia and WPF apps load an agent (a .NET startup hook) that serves the Live Visual Tree, the Live Property Explorer, failed bindings and XAML Hot Reload (M19, M40b, M64). D64 chose the same route for MAUI: an agent in the app. A probe of MAUI 10.0.110 found:

- **XAML loads at run time.** `Extensions.LoadFromXaml(this BindableObject, string)` is public. Loading a second time into the same instance fails ("An element with the name … already exists in this NameScope"): the instance keeps its name scope. Clearing `NameScope.NameScopeProperty` and setting a new scope first makes it load again (`SetNameScope` alone keeps an existing scope).
- **Failed bindings are reported** through `BindingDiagnostics.BindingFailed` (`Microsoft.Maui.Controls.Xaml.Diagnostics`), but only after the switch `Microsoft.Maui.RuntimeFeature.EnableMauiDiagnostics` is set, before MAUI first reads it. A startup hook runs before `Main`, so it can set it.
- **The trees are public.** `IVisualTreeElement` gives the visual tree; `IElementController.LogicalChildren` the logical one (`Element.LogicalChildren` is obsolete).
- **Highlight and pick are public too.** `Window.VisualDiagnosticsOverlay` (an `IVisualDiagnosticsOverlay`) adds an adorner to an element and, as an `IWindowOverlay`, reports a tap with the elements under it.
- **Where a value comes from** is internal: `BindableObject.GetContext(BindableProperty)` and its `SetterSpecificity` (default, binding, dynamic resource, visual state, handler, manual, a trigger's index).
- **Which file a class came from** is `XamlFilePathAttribute`, which MAUI's source generator puts on every XAML class.
- **Where a MAUI app runs.** On a phone, a simulator or an emulator the app can't reach `127.0.0.1` of this machine without a tunnel, a startup hook isn't honored by Mono, and iOS apps are trimmed. On the Windows target (unpackaged) and on Avalonia's MAUI backend (`Avalonia.Controls.Maui`, any OS), the app is a process on this machine that `DOTNET_STARTUP_HOOKS` reaches, as Avalonia's and WPF's are. The Mac session (`codalus-mac`) wasn't reachable when M72b was built, so no device route could be tried.

## Decisions

1. **An agent of its own, `Codalus.Maui.LiveAgent`**, compiled against MAUI 10 (`net10.0`, MAUI's packages compile-only), shipped beside the MAUI previewer in `mauipreviewer/liveagent/`. It speaks the Live Visual Tree's protocol of ADR 0052 (`windows`, `tree`, `props`, `set`, `highlight`, `pick`, `path`, `bindings`, `reload`), so the shell's Live Visual Tree, Live Property Explorer, Go to XAML and XAML Hot Reload need nothing new beyond choosing it. `LiveAgentFor` picks it for a MAUI project (`PreviewService.IsMaui`), before Avalonia's and WPF's, and WPF's diagnostics variable isn't set for it.
2. **This machine only, for now.** It reaches a MAUI app that runs as a process here: the Windows target, unpackaged, and MAUI on Avalonia's backend on any OS. Apps on Android, iOS and Mac Catalyst, on a paired machine, and packaged Windows apps get no agent (`TODO(issue)`): they need the connection to go through the device's debugger connection (ADR 0115–0117) and an agent that a trimmed app keeps. The docs say so.
3. **The hook does nothing outside a MAUI app** (no `Microsoft.Maui.Controls.Application` type), removes itself from `DOTNET_STARTUP_HOOKS` and the port and token from the environment, so child processes don't inherit it, and turns on MAUI's diagnostics switch before `Main` so failed bindings are reported.
4. **The trees.** Windows are `Application.Current.Windows`, named by their current page (through Shell, navigation, tabbed and flyout pages). The logical tree is MAUI's logical children plus each layout's and content view's children; the visual tree is `IVisualTreeElement`. An element is templated when the nearest class with XAML (`XamlFilePathAttribute`), else the nearest page, doesn't declare it. Paths are made as the MAUI previewer makes them (`MauiElements`, shared with `codalus-mauipreviewer`), starting at the class's type name, so the shell matches them against the C# host's XAML tree as it does for the previewer.
5. **Properties** are an element's bindable properties, then the attached ones set on it (`Grid`, `AbsoluteLayout`, `FlexLayout`, `SemanticProperties`, `AutomationProperties`, `ToolTipProperties`, `Shell`, `NavigationPage`, `VisualStateManager`, and the parent's own type), named `Owner.Property`. The source is read from the internal specificity by reflection; when that isn't there, local when the value is set, else default. A value is set through the property's type converter.
6. **XAML Hot Reload.** A saved page's or view's `.xaml` names its `x:Class`; the agent first loads it into a fresh instance (made as the previewer makes one: uninitialized, with its MAUI base's constructor), so a broken file changes nothing. Then each open instance of the class (the app, the windows' trees, navigation and modal stacks) has its resources, its layout's children and its content cleared and its name scope replaced, the XAML loaded into it and its named fields set again. A failure puts back what was there and returns the line and column from `XamlParseException`. A file with no `x:Class`, or a class with no open instance, applies to nothing.
7. **Not yet:** XAML breakpoints, Break When Value Changes, the style explanation and the desktop-app tools for agents answer "MAUI apps don't have this yet" (`TODO(issue)`).
8. **On Avalonia's MAUI backend, Avalonia's adorner** (2026-12-17, from the 1.4 hand checks). There MAUI's window overlay has no platform side (the backend targets plain .NET): it draws no adorner and no tap reaches it. When an element's platform view is an Avalonia control, the agent draws the Avalonia agent's adorner over it and, in pick mode, takes the window's pointer presses (tunneling, handled ones too) and selects the MAUI element whose platform view is the nearest ancestor of the pressed control, by reflection, since the agent ships without Avalonia (`AvaloniaOverlay`).

## Consequences

- A MAUI app on Windows, or on Avalonia's MAUI backend, gets the tools Avalonia and WPF apps have, with no package or code in the app.
- The agent uses two MAUI internals (the specificity of a value, for its source; the agent falls back without it) and the public loader; a MAUI release that changes them costs the source column, not the tree.
- Testing doesn't need the MAUI workloads: `tests/Codalus.MauiApp.Fake` is a MAUI app on Avalonia's headless backend, run with the hook on every OS.
- Devices and paired machines are the next step, on the device connections that the debugger already has.
