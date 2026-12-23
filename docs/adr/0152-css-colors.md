# 0152. CSS colors are read by the shell, not by the CSS language server

- **Status:** accepted (2026-12-23; held for 1.6 by the maintainer)
- **Date:** 2026-12-23
- **Deciders:** maintainer
- **Builds on:** ADR 0005 (the editor and its language services), ADR 0024 (Node.js and the web language servers), ADR 0027 (web front-end depth)

## Context

Issue #903 asks for a square of its color before each color in CSS, and for a way to change it and to write it in another format, as browsers' developer tools do.

The CSS language server has requests for this (`textDocument/documentColor`, `textDocument/colorPresentation`). It runs on Node.js, which is downloaded only when the user agrees, sees Razor's CSS only through a projection of the markup, and answers after a round trip, while a picker changes the text many times a second.

## Decision

- **A scanner in the workbench** (`CssColorScanner`, `CssColor`) finds colors in the text itself: in CSS, SCSS and Less, and in HTML's and Razor's `<style>` blocks and `style` attributes. It knows where a value can be, so `#add` in a selector or `red` as an animation's name isn't a color. Squares are there without any server, as soon as the file opens.
- **The squares are elements of the editor's lines without a length in the document** (`ColorSwatches`), as inlay hints are: they never reach the text, a copy or a search.
- **The picker writes into the document as it goes** (`ColorPicker`), all in one undo step. Escape writes the first text back; any edit that isn't its own closes it.
- **What it writes keeps the way the color was written** (commas, `rgba`, case), and has just enough decimals to read back as the same color, so converting back and forth changes nothing.

## Consequences

- One thing to maintain that VS Code gets from its server: new CSS color syntax has to be added here. `color()`, `color-mix()` and relative colors aren't read yet.
- Plugins' languages get no squares: there is no plugin API for colors. It can be added when one needs it.
