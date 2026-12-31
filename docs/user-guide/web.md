# Web development

Codalus IDE runs ASP.NET Core projects with Kestrel, using their launch profiles: `applicationUrl` becomes the app's URLs, and `launchBrowser` opens your browser. Start with `F5` (debugging) or `Ctrl+F5`.

## HTML, CSS, JavaScript and TypeScript

Codalus IDE colors these files out of the box. Completion, errors, hover, navigation and formatting come from the same open-source language servers VS Code uses:
- VS Code's HTML and CSS servers, for HTML (with the CSS and JavaScript inside it), CSS, SCSS and Less;
- `typescript-language-server` with TypeScript 5.9, for JavaScript, TypeScript, JSX and TSX.

They run on Node.js. The first time you open such a file, Codalus IDE offers to download Node.js and the servers once, about 70 MB, into its cache folder. It uses a pinned Node.js release, checks its checksum, and installs the servers from a lockfile. Your own Node.js installation isn't used or changed.
- **Install** downloads them now. **Never** turns the offer off.
- The **Web Language Servers** setting (`web.languageServers`) chooses between asking (the default), downloading without asking, and off.
- **Install the Web Language Servers** in the command palette downloads them at any time.

The HTML server also serves the markup of Razor files: see [Razor and Blazor](#razor-and-blazor).

### CSS colors

Each color in CSS, SCSS and Less, and in the `<style>` blocks and `style` attributes of HTML and Razor files, has a small square of that color before it. This needs no language server. Click the square (or put the caret on the color and run **Edit Color**, in **Edit → Advanced**, the editor's context menu and the command palette) to open the color picker:

- **The area and the two bars** set the saturation and brightness, the hue and the opacity. The code changes as you drag, and so does the square.
- **The format list** rewrites the color as HEX, RGB, HSL, HWB, Lab, LCH, Oklab or OKLCH, or as its name when CSS has one for it, and shows what each would be. **Shift+click** on a square goes to the next format without opening the picker.
- **The boxes** take each number of the format: `Up` and `Down` change it by one step.
- **Colors in this file** takes over a color the file already uses.

`Enter` or a click elsewhere keeps the color, `Escape` puts back the one that was there, and `Ctrl+Z` undoes the whole change in one step. The way the color was written is kept: commas or spaces, `rgb` or `rgba`, upper or lower case hex. The **Color Squares** setting (`editor.colorDecorators`) turns the squares off; **Edit Color** still works.

*Limits:*
- `color()`, `color-mix()` and relative colors (`rgb(from …)`), and colors with `var()` or `calc()` in them, have no square of their own; the plain colors inside them do. A variable has its square where it's defined, not where it's used.
- A line over 3,000 characters (a minified file), a file so large that the editor turns its extras off, and diff views show no squares.
- Colors outside sRGB are shown as the nearest one the screen has.

### ESLint

When a JavaScript or TypeScript file is under an ESLint configuration (`eslint.config.js`, `.mjs`, `.cjs` or `.ts`, or an older `.eslintrc*`), Codalus IDE lints it with the project's own ESLint (from its `node_modules`), as you type:
- **Problems** appear in the editor and the Error List next to TypeScript's, with the rule as the code (`no-unused-vars`).
- **Quick actions** (`Ctrl+.`) offer the rule's fix when it has one, and disabling the rule for the line or the file.
- **No ESLint installed** (`npm install` not run yet): nothing is linted, and the Language Services output says why.
- **The ESLint setting** (`web.eslint`) turns it off.

### Prettier

When a project uses Prettier (installed in its `node_modules`, with a `.prettierrc*` or `prettier.config.*` file, or a `"prettier"` key in `package.json`), **Format Document** (`Ctrl+K, Ctrl+D`) and format on save run it, with the project's configuration, for the files it formats: JavaScript, TypeScript, CSS, HTML, JSON, Markdown, YAML and more. Otherwise the language servers format. The **Prettier** setting (`web.prettier`) turns it off.

### npm

**View → Other Windows → Task Runner Explorer** (`Ctrl+Alt+Backspace`) lists the scripts of the solution's `package.json` files (the solution's folder and its projects', not `node_modules`).
- **Run a script:** double-click it. It runs as `npm run <script>` in a terminal of its own. **Run npm Script…** in the command palette picks one too.
- **Restore Packages** (the Task Runner Explorer's button, a `package.json`'s context menu, or Project → Restore npm Packages) runs `npm install`, with its output in the npm output.
- **Packages not installed when a solution opens:** Codalus IDE offers to restore them. The **Restore npm Packages on Open** setting (`npm.restoreOnOpen`) can make it restore without asking, or never.
- **Bindings** in `package.json` run scripts on IDE events, in the format other IDEs' Task Runner Explorer writes:

  ```json
  "-vs-binding": { "BeforeBuild": ["lint"], "AfterBuild": ["copy"], "Clean": ["clean"], "ProjectOpen": ["watch"] }
  ```

  A Before Build script that fails stops the build. The Task Runner Explorer shows a script's bindings.
- **Which npm:** yours, on `PATH`. Without one, or with the **npm** setting (`npm.runtime`) set to `builtIn`, the built-in Node.js's npm runs them (downloaded once, as for the language servers).

Scripts and installs run the project's code, so packages are restored only in trusted folders.

## Hot Reload

Debug → **Start with Hot Reload** runs the startup project under `dotnet watch`, with its launch profile. Save a file, or press `Alt+F10` (Apply Code Changes, which saves every modified file), and the change is applied to the running app:
- **Web apps:** the browser refreshes, including after CSS changes.
- **Edits that can't be applied** to a running app (a *rude edit*, such as a changed method signature): the app restarts, and a notification says so.
- **Edits that don't compile:** they wait until they do.
- **While Hot Reload is still starting** (the status bar says *starting*), `dotnet watch` doesn't see a saved file yet, even when the app already answers. Apply Code Changes waits until it watches, then saves.

The toolbar's **Hot Reload** button (the flame, next to Start) starts with Hot Reload, and while the app runs applies the code changes. Its menu also has Stop Running Programs, the Hot Reload on Start Without Debugging switch and the settings.

The status bar shows the state (watching, applied in N ms, compile errors, restarting); click it to see the output. The **Hot Reload on Start Without Debugging** setting (`run.hotReload`) makes `Ctrl+F5` start with Hot Reload. It needs .NET 6 or later: for an older startup project the command is disabled, and its menu item says so.

Console apps run with Hot Reload where `run.console` says, as without it: in a **console window** (Windows' default) or the **integrated terminal**, `dotnet watch` runs there, so the app takes input and its output, colors and errors stay in its console, next to `dotnet watch`'s messages. The status bar still follows the session, and Output → Run: *project* has `dotnet watch`'s messages. With `outputWindow` everything goes to the Output window.

**Under the Codalus debugger** (`debug.adapter`), every app takes edits while you debug it, a Blazor Web App's server and its WebAssembly components in the browser included ([Hot Reload while debugging](debugging.md#hot-reload-while-debugging)).

**While debugging a Blazor WebAssembly app**, Hot Reload works too: Start Debugging runs its dev server under `dotnet watch`, so saving a file (or `Alt+F10`) applies the edit to the app in the browser while the debugger stays attached, and breakpoints stop in the changed code. **In a Blazor Web App**, edits to WebAssembly components update in the browser while you debug the server and the page; edits to code the server runs wait for Restart, and edits that need a restart restart the app ([Debugging the server and the page together](#debugging-the-server-and-the-page-together)). The **Hot Reload while debugging** setting (`debug.hotReload`, on by default) turns it off. Under netcoredbg, other apps run under the debugger itself, and the .NET runtime refuses Hot Reload's updates to a program a debugger runs: restart the session to see an edit there, or use Start with Hot Reload.

## Razor and Blazor

`.razor` and `.cshtml` files are served by the C# language service, through the same Razor compiler the build uses:
- **Colors** as the classic IDE gives them, in every theme: components (like types) and their parameters (in the component's color, bold in Classic, so they stand apart from HTML attributes), HTML elements, attributes and values, `@` transitions and directives (`@using`, `@inject`, `@code`), Razor (`@* *@`) and HTML comments, tag helpers in `.cshtml`, and the C# inside the markup as in a `.cs` file. A component is colored as one only when it resolves to a component, so a misspelled tag stays an HTML element. Each kind has its own entry in Fonts and Colors (Razor component element, Markup element…). Until the project has loaded, and for a Razor file outside a project, the Razor grammar colors the file.
- **C# in a Razor file** (expressions like `@count`, event handlers like `@onclick="Increment"`, `@code` blocks): completion, hover, parameter info, Go to Definition, Find All References, highlighting and rename (`F2`): renaming a field, method or property renames its uses in C# files and in every Razor file, a component parameter's attributes in other components' markup included. Errors appear in the editor and the Error List as you type.
- **Markup:**
  - after `<`: component names (your own and the framework's), with HTML elements;
  - inside a component's tag: its parameters (`[Parameter]` properties) and directive attributes such as `@onclick` and `@bind`;
  - after `@` at the start of a line: directives (`@page`, `@inject`, `@code`…).
- **Hover and Go to Definition** work on a component's tag and on its parameters.
- **Navigating to a component** from a `.cs` file opens its `.razor` file.
- **HTML and CSS** (with the web language servers): in markup, the HTML server completes elements, attributes and their values, and describes them on hover. CSS in `<style>` blocks gets CSS completion. The C# and the Razor syntax are left out of what it sees, so these work between them, in `@if` and `@foreach` blocks too.
- **Scoped CSS:** `Counter.razor.css` styles `Counter.razor` only, and Solution Explorer shows it under the component. In its selectors, completion offers the class names and ids of the component's markup, and Blazor's `::deep`.

Run, Debug and Hot Reload work as for other ASP.NET Core apps: with Hot Reload, saving a component applies markup and code changes to the running app.

Not available in Razor files yet: quick actions, formatting and folding. Errors that the Razor compiler itself reports (`RZ…`) appear after a build.

## Blazor WebAssembly

A standalone Blazor WebAssembly app (`dotnet new blazorwasm`) runs on the WebAssembly dev server, and its components run in the browser.
- **Run** (`Ctrl+F5`) starts the dev server; the launch profile's `launchBrowser` opens the page.
- **Debug** (`F5`) debugs the app in the browser:
  - Codalus starts the dev server, then opens the page in Chrome, Edge or Chromium through the dev server's debugging proxy (the profile's `inspectUri`, which `dotnet new` puts there).
  - Breakpoints in `.razor` and `.cs` files stop the component's C# in the browser, with the call stack, locals, watches and stepping, as in any session. Breakpoints in the app's JavaScript files work in the same session.
  - The browser gets a profile of its own (`debug-browser` in the IDE's state folder), so your own browser, its tabs and its extensions aren't touched, and a page you sign in to stays signed in for the next session. A page debugged while another one's browser is open (a second web app [started into the session](debugging.md#starting-another-project-while-you-debug), or one debugged in another Codalus window) opens in a browser of its own, with the next profile (`debug-browser-2`, and on), which keeps its sign-ins apart. Its debugging port listens on this machine only; [an agent's browser tools](ai.md#the-ides-tools) drive the same page. Stopping the session closes it and stops the dev server.
  - The first session downloads the browser debugger, vscode-js-debug (about 1.2 MB), and Node.js if the web language servers haven't already. The Debug Console shows the progress.
  - The setting **Browser** (`debug.browser`) picks the browser: `auto` (Chrome, then Edge, then Chromium), `chrome`, `edge`, `chromium`, or a path.
  - On Linux, a browser installed from Flatpak (Flathub's Chrome, Edge or Chromium) is found too, after one installed from your distribution's packages. Its sandbox is given its debugging profile's folder for each session, and read access to the page's folder when **Debug a Web Page** opens an HTML file, and nothing else; a path to another Flatpak browser's launcher (`/var/lib/flatpak/exports/bin/<app id>`, or `~/.local/share/flatpak/exports/bin/<app id>`) works as well.
- **Hot Reload** works once the page is open in a browser, because the components run there: start with Hot Reload, open the page (or let `launchBrowser` open it), then save. The status bar says when the change was applied.

## Debugging the server and the page together

A **Blazor Web App with WebAssembly components** (its launch profile has `inspectUri`, as `dotnet new blazor --interactivity WebAssembly` or `Auto` writes it) debugs as one session: `F5` starts the server under the .NET debugger and, once it listens, opens the page in the browser under the browser debugger.
- **A breakpoint in a component's C#** stops on the server while it prerenders the page, then again in the browser when the component runs there. The Call Stack and Threads windows say which: the browser's threads are named `Browser: …`.
- **Breakpoints in the page's scripts** stop in the browser too.
- **One stop shows at a time.** If the server and the browser both stop, the second shows when you continue the first. **Break All** pauses both.
- **Ending:** stopping the session closes the browser and stops the server. Closing the browser ends the session.
- **The startup project:** a Blazor Web App's server is the default startup project, even when the solution lists its `.Client` project first (on its own, the client's dev host serves nothing at `/`).

**Under the Codalus debugger** (the default), `F5` starts the server under the debugger, and edits apply to the server and to the page while you debug both: save the file, press `Alt+F10`, or continue from a breakpoint. The server's startup code stops at breakpoints, and an edit that needs a restart asks whether to restart. This needs WebAssembly components that target .NET 10 or later and a .NET 10 SDK (SDK 11's browser tools aren't supported yet); see [Hot Reload while debugging](debugging.md#hot-reload-while-debugging).

**Under netcoredbg** (`debug.adapter` set to `netcoredbg`), **with Hot Reload** (the setting `debug.hotReload`, on by default), `F5` runs the server under `dotnet watch`, as Start with Hot Reload does, and the debugger attaches to it once it serves:
- **Edits to WebAssembly components apply while you debug:** save the file (or `Alt+F10`), and the browser runs the changed code; breakpoints stop in it. The status bar says *Hot Reload: sent to the browser*: whether the browser applied it isn't reported back.
- **Edits to code the server runs** take effect after Restart (`Ctrl+Shift+F5`): the .NET runtime doesn't apply edits to a program a debugger is attached to. That includes components the server prerenders, or runs interactively (InteractiveServer, or InteractiveAuto before WebAssembly loads). Codalus IDE says so once per session, and the server's breakpoints in edited files wait for the restart, with the reason in the margin and the Breakpoints window; the page still stops at them.
- **Edits that need a restart** (a changed signature or field type, `Program.cs`) restart the app, and debugging follows it: the debugger attaches to the new server and the page opens again in a new browser window. An edit made while stopped in the browser applies when you continue.
- **The server's startup code** has already run when the debugger attaches, so its breakpoints don't stop. Set a breakpoint in the server's `Program.cs` (or `Startup.cs`) and `F5` debugs the server from its start instead, without Hot Reload; the Debug Console says why.
- **The server's console output** shows in the Debug Console and in Output, *Run: <name>*.
- **It needs the .NET SDK 10.0.400 or later** (or 11); with an older SDK, `F5` debugs without Hot Reload and the Debug Console says why.
- If the debugger can't attach to the server, only the page is debugged, with Hot Reload, and a notification says so. Turn off `debug.hotReload` to debug the server from its start.
- A Blazor Web App made by the .NET 11 template has no `inspectUri`: .NET 11 expects the IDE to start the WebAssembly debugging proxy, which Codalus IDE doesn't do yet. Its page opens under the browser debugger for scripts, but breakpoints in its WebAssembly components don't bind yet. Add the `inspectUri` line and `app.UseWebAssemblyDebugging()` from the .NET 10 template to debug them.

**Other ASP.NET Core apps** whose launch profile opens a browser (`launchBrowser`) debug their page's scripts the same way. The **JavaScript debugging for ASP.NET Core** setting (`debug.javaScript`, on by default) controls it; off, the profile's browser opens as a plain browser. The Start button's drop-down sets it (**Script Debugging**) and the browser (**Web Browser**, `debug.browser`) too.

Without Chrome, Edge or Chromium, the server is debugged alone.

## Debugging a web page

**Debug → Debug a Web Page…** opens any page in the browser under the browser debugger, with no .NET server: an `http` or `https` URL (a site served by something else), or an HTML file. `F5` with an HTML file open and no startup project does the same for that file, and so does **Debug in Browser** on an HTML file in Solution Explorer. Breakpoints in its scripts stop as in any session.

Not available:
- breakpoints in scripts referenced through `@Assets["…"]`, which are served under fingerprinted names (`app.abc123.js`): reference the plain path (`app.js`) to debug them;
- Firefox and Safari, which the browser debugger doesn't support.

## The Endpoints Explorer

View → Endpoints Explorer lists every endpoint of the solution's ASP.NET Core projects, by project:
- **Minimal APIs:** `MapGet`, `MapPost`… and `MapMethods`, with the prefixes of the `MapGroup` calls they are made on.
- **Controller actions:** from `[Route]` and `[HttpGet]`… templates, with `[controller]` and `[action]` filled in. Actions without route attributes use the default `{controller}/{action}` route.
- **gRPC methods** (from 1.9): each method of the services given to `MapGrpcService`, as `/package.Service/Method`.

Double-click an endpoint to open its handler. Right-click → **Generate Request** adds a request for it to the project's `.http` file. The file is created if needed, with a `@<Project>_HostAddress` variable from the launch profile; route parameters become `{{variables}}` to fill in, and a gRPC method gets its whole message with each field at its default. The list refreshes when you save a C# file. Endpoints built at run time, Razor Pages and endpoints added by libraries aren't listed.

## The Requests window

While your app runs, **Debug → Windows → Requests** lists each request it serves with the database commands it ran (EF Core, SqlClient, Npgsql), N+1 queries and slow ones marked, and goes to the endpoint that handled it or copies it as a `.http` request ([profiling.md](profiling.md#the-requests-window)).

## The OpenTelemetry window

**Debug → Windows → OpenTelemetry** (from 1.9) shows the traces, logs and metrics of the app you run or debug, a request's calls to your other services included, and offers to set OpenTelemetry up in an app that doesn't use it ([profiling.md](profiling.md#the-opentelemetry-window)).

## .http files

`.http` (and `.rest`) files describe HTTP requests, in the format of the classic IDE and VS Code's REST Client:

```http
@host = http://localhost:5248

GET {{host}}/api/todos/1
Accept: application/json

###

# @name create
POST {{host}}/api/todos
Content-Type: application/json

{ "id": 3, "title": "Write docs" }

###

GET {{host}}/api/todos/{{create.response.body.$.id}}
```

- **Send a request:** click the green ▶ next to it, press `Ctrl+Alt+R` with the caret in it, or right-click → Send Request. The response appears in the **HTTP Response** window, which opens beside the file, among the documents (narrow, its history moves under the response):
  - the status as a colored chip (green for 2xx, amber for 3xx, red for 4xx, 5xx and a request that failed) with the HTTP version, the time and the size;
  - the request's method and URL, with a link to it in its `.http` file;
  - **Body**, **Headers** (with their count) and **Request** (as sent, variables filled in) as tabs. The body is colored; **Pretty** formats JSON and XML, **Raw** shows it as received, and the wrap button wraps long lines;
  - **Send Again** sends the request again from its file; the toolbar copies the body, saves it to a file, or opens it in an editor;
  - the **History** of requests, newest first, each with its method and status, its time and when it was sent. Select one to see it again; the clear button empties the history.
- **Variables:**
  - `@name = value` lines (values can use other variables);
  - `{{$guid}}`, `{{$randomInt 1 100}}`, `{{$timestamp}}`, `{{$datetime iso8601}}`, `{{$localDatetime rfc1123}}` and `{{$processEnv NAME}}`;
  - the results of named requests (`# @name create`): `{{create.response.body.$.id}}` (a JSONPath) and `{{create.response.headers.Location}}`.

  A request with an unknown variable isn't sent.
- **Environments:** an `http-client.env.json` file next to the `.http` file (or in a parent folder) defines them, with `$shared` values for all. `http-client.env.json.user` overrides it (keep that one out of source control). Right-click → **Select the Environment for .http Requests** picks one; the first is used until then.

  ```json
  { "$shared": { "version": "v1" }, "dev": { "host": "http://localhost:5248" }, "staging": { "host": "https://staging.example.com" } }
  ```
- **Bodies** can come from a file: `< ./payload.json`.
- **Certificates:** a server on localhost is accepted even before its development certificate is trusted. Other hosts must have a valid certificate.

### gRPC requests

From 1.9, `GRPC` calls a gRPC method from the same files. The URL is the server's address, the service with its package, and the method:

```http
@host = https://localhost:7262

GRPC {{host}}/contoso.catalog.Catalog/GetProduct
x-shop: athens
grpc-timeout: 5S

{ "id": 1 }
```

- **The message** is JSON, as protobuf writes it: field names in camelCase or as in the `.proto` file, an enum's value by its name, 64-bit numbers as text, a `Timestamp` as `"2026-01-31T12:00:00Z"`. A request without a body sends an empty message.
- **Headers** are the call's metadata. `grpc-timeout` is its deadline: a number and `H`, `M`, `S` (hours, minutes, seconds), `m` (milliseconds), `u` or `n`.
- **A stream of requests** is several JSON messages, one after the other. **A stream of answers** shows as a JSON array that fills as they come, with the latest 1,000 messages.
- **Variables, environments and named requests** work as for HTTP: `{{create.response.body.$.id}}` reads an earlier call's answer.
- **Completion** offers the services and methods in the URL, and the fields and enum values in the message, with their types.
- **HTTP Response** shows the call's status (`OK`, `NOT_FOUND`…) and the server's message, the answer as JSON, and the headers and trailers. **Stop** ends a call that is still running, and what it received stays.

Codalus IDE knows a service from the `.proto` files of the solution's projects (their `Protobuf` items), once their packages are restored; otherwise it asks the server, when that has [reflection](https://learn.microsoft.com/aspnet/core/grpc/test-tools) turned on. Without TLS (`http://`), the server's endpoint has to speak HTTP/2 only (`"Protocols": "Http2"` in Kestrel's settings), as for every gRPC client.

Not available: typing a message into a stream that is open already, gRPC-Web, and protobuf groups.

## The environment

Debug → **Select the ASP.NET Core Environment** sets `ASPNETCORE_ENVIRONMENT` (and `DOTNET_ENVIRONMENT`) for every run and debug session, over the launch profile's: Development, Staging, Production or another name. "Use the launch profile's" turns it off. The choice is saved with the solution.

## Public tunnels

A tunnel (from 1.6) gives the app on your machine a public URL while it runs, to try it on a phone, receive a webhook or show it to someone. It goes through a service you choose, with your own copy of its tool: Cloudflare (`cloudflared`, no account) or ngrok (`ngrok`, your account). Nothing connects until you create a tunnel and use it.

1. Choose **Tunnel → New Tunnel…** in the Start button's drop-down, or **Debug → Windows → Tunnels** and **New Tunnel…**.
2. Name it and choose the service:

   | | Cloudflare | ngrok |
   |---|---|---|
   | Account | none | yours, free or paid; run `ngrok config add-authtoken <token>` once |
   | URL | a new one each time a tunnel opens | your account's domain, the same each time |
   | People you list | a one-time PIN by email | sign in with a Google account |
   | Limits | 200 requests at once, no Server-Sent Events | on the free plan one service at a time, a monthly allowance of requests and visitors who sign in, and ngrok's warning page before yours in a browser |
3. Choose who can open its URLs. Nothing is picked for you:
   - **Only people I list**: the email addresses you enter next, or everyone of a domain (`*@contoso.com`). Webhooks and other programs can't get in.
   - **Anyone with the URL**: your app is open to the internet, with its test data and error pages.
4. Start the app (`F5` or `Ctrl+F5`). Its launch profile's page opens at the public URL, which the run's output names too. The program has the URL in the environment variable `CODALUS_TUNNEL_URL`, and in `VS_TUNNEL_URL` for projects written for the classic IDE.

If the tool isn't installed, a notification offers to install it. The settings **Tunnels → cloudflared** (`tunnels.cloudflared`) and **Tunnels → ngrok** (`tunnels.ngrok`) name another one. Codalus IDE never asks for your ngrok authtoken or reads it: ngrok keeps it. When your ngrok is too old for your account, the message says which copy ran and which version you need, and **Update ngrok** runs `ngrok update`.

**While Cloudflare publishes the URL.** A Cloudflare tunnel gets a new name each time, and Cloudflare can take from seconds to several minutes to publish it. Until then a browser says that the server's address can't be found. Codalus IDE checks for the name, and the Tunnels window says *not published yet*. A launch profile's page waits a few seconds for it; when it takes longer, the page opens at its local address, and a notification says when the public URL works. Keep the tunnel open meanwhile: a new one gets another name, and the wait starts again. An ngrok URL works at once.

**The Tunnels window** lists the solution's tunnels, and under each the addresses open through it, with their public URLs. Its toolbar creates and deletes tunnels, picks the one your runs use, copies a URL, opens it and closes it. **Expose a Port…** gives a public URL to anything else on this machine: a container's published port, or an app that Codalus IDE didn't start.

**How long it lasts.** A tunnel stays open between runs, so its URL stays the same until you close it, use another tunnel or none, close the solution or close Codalus IDE. The next time it opens, a Cloudflare URL is a new one, and an ngrok URL the same. A solution always opens with no tunnel in use: pick one again in the Start button's drop-down.

**Several startup projects.** The first time several projects start with a tunnel, Codalus IDE asks which of them get a public URL, with none ticked. **Choose Services…** in the Tunnels window changes it. Each program also has the URLs of the ones that started before it, as `CODALUS_TUNNEL_URL_<project>`.

**Compose services, Aspire resources and containers.** With a tunnel in use, Compose Up, Debug Compose or an Aspire AppHost asks once which of its services get a public URL, with none ticked: a compose service is offered with each port it publishes, an Aspire resource with its web endpoint. The tunnels open once the services run, and their URLs are in the **Container Tools** or **Aspire** output and in the Tunnels window. **Choose Services…** changes the choice while they run too. A project that runs in a [container of its own](containers.md) gets a tunnel as any startup project does, and is told its URL.

Compose Down closes its services' tunnels. When an AppHost or a container stops, tunnels to a port the system had picked for it (32768 and up) close, as another program may get that port next; the others stay for the next run.

### Limits of tunnels

- Through Cloudflare, Server-Sent Events don't work, a tunnel serves at most 200 requests at once, and there's no uptime guarantee. The URL changes with each new tunnel, so for a webhook with a fixed address use ngrok. A program that registers `CODALUS_TUNNEL_URL` with a service as it starts can do so before Cloudflare has published the name.
- To know when Cloudflare has published a name, Codalus IDE asks Cloudflare's public DNS (`cloudflare-dns.com`) for it. Where that is blocked, it can't tell, and takes the URL as working once the tunnel is connected.
- Through ngrok's free plan, a second service at the same time fails with "is already online", as the account has one domain. What the plan allows a month is on [ngrok's site](https://ngrok.com/docs/pricing-limits/free-plan-limits/).
- When Codalus IDE debugs the page's scripts, its browser opens the local address; the public URL is in the Tunnels window.
- Tunnels need a trusted folder, and aren't available in a remote window. Compose services and Aspire resources aren't told their URLs in a variable, as their ports are known only once they run. An Aspire AppHost's dashboard never gets one, as it shows its apps' settings and logs.
- AI features and agents can't create or open a tunnel.
- **Only people I list** needs a `cloudflared` or `ngrok` that has it; an older one refuses to start, and Codalus IDE says so rather than opening the tunnel to everyone.

## HTTPS development certificate

Before the first run of a project with an `https` URL, Codalus IDE checks the ASP.NET Core development certificate and offers to trust it if needed. Debug → **Check the HTTPS Development Certificate** and **Trust the HTTPS Development Certificate** do it at any time. They use `dotnet dev-certs https`:
- **Windows and macOS** ask you to confirm.
- **Linux:** `--trust` covers .NET, and the browsers and OpenSSL where it can. If a browser still warns:
  1. Export the certificate: `dotnet dev-certs https --export-path ~/aspnetcore-dev.crt --format PEM`.
  2. Import it into that browser, or add it to the system store. On Debian and Ubuntu, copy it to `/usr/local/share/ca-certificates/` and run `sudo update-ca-certificates`.

## User secrets

Project → **Manage User Secrets** (also on a project's context menu) opens the project's `secrets.json`. If the project has no `UserSecretsId` yet, `dotnet user-secrets init` adds one to the project file first. The file lives outside the project folder, so it stays out of source control:
- **Windows:** `%APPDATA%\Microsoft\UserSecrets\<id>\secrets.json`
- **Linux and macOS:** `~/.microsoft/usersecrets/<id>/secrets.json`

It is completed with the same schema as `appsettings.json`.

## Scaffolding

**Add New Scaffolded Item** (a project's or a folder's context menu → New Scaffolded Item, or Project → Add New Scaffolded Item) adds controllers, views, pages, components, endpoints and Identity. Pick a category (API, MVC, Razor Pages, Blazor, Minimal API, Identity) and a scaffolder; the form shows that scaffolder's options. Opened on a folder, the Folder field starts there. The first new file opens in the editor, and the Scaffolding output shows what ran.

- **Empty items** (an API or MVC controller, empty or with read/write actions; a Razor Page, view or component) come from the SDK's item templates, with the folder's namespace. An empty **minimal API endpoint group** is a static class with a `Map…Endpoints` method to call from `Program.cs`.
- **The Entity Framework scaffolders** (an API controller with actions, an MVC controller with views, a Razor view from a template, Razor Pages CRUD, Blazor CRUD, minimal API endpoints) and **Identity** run your `dotnet aspnet-codegenerator` in the project's folder; they build the project first. The model and DbContext fields offer the contexts and entity types the C# language service found, and take any name (a new DbContext name creates one). The database provider follows the project's EF Core provider.
- The code generator needs a local or global `dotnet-aspnet-codegenerator`, and the project needs `Microsoft.VisualStudio.Web.CodeGeneration.Design` (and `Microsoft.EntityFrameworkCore.Tools` for the Entity Framework scaffolders). When something is missing the form says so; **Install** restores or installs the tool as a local tool of the solution and adds the packages, at the project's .NET version.
- Scaffolding runs only in trusted folders: the code generator builds and loads your project.

## Service references (OpenAPI, gRPC and WCF)

A project's context menu → **Service References…** (or Project → Service References) lists its OpenAPI, gRPC and WCF references and adds new ones:
- **OpenAPI:** an OpenAPI (Swagger) document, from a file or a URL. The project gets an `OpenApiReference` item and the `NSwag.ApiDescription.Client` and `Microsoft.Extensions.ApiDescription.Client` packages, and NSwag generates a C# (or TypeScript) client when the project builds. Set the namespace and class name, and NSwag options such as `/UseBaseUrl:false`.
- **WCF:** a WCF or CoreWCF service's metadata or a WSDL file, generated by `dotnet-svcutil` into `Connected Services`, as the classic IDE does. See [WCF](wcf.md#add-service-reference).
- **gRPC:** a `.proto` file, from a file or a URL. The project gets a `Protobuf` item and the gRPC packages (`Grpc.Net.ClientFactory`, `Google.Protobuf` and `Grpc.Tools` for a client; `Grpc.AspNetCore` for a service), and `Grpc.Tools` generates the client or the service base when the project builds. Choose Client, Server, Both or None.

A document outside the project is copied into its `OpenAPIs` or `Protos` folder; a URL is downloaded there, and **Refresh** downloads it again. **Remove** removes the reference and keeps the document and the packages. These are the items `dotnet-openapi` and the classic IDE write, so the project builds the same way from the command line. `.proto` files are colored.
