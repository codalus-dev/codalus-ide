# Godot's GDScript test scripts

The `parser/`, `analyzer/` and `runtime/` folders are copied unchanged from Godot Engine's
`modules/gdscript/tests/scripts/`, tag `4.7.2-stable` (https://github.com/godotengine/godot). Each `.gd` script's
`.out` file is the output Godot's test runner expects: its first line is the result (`GDTEST_OK`,
`GDTEST_PARSER_ERROR`, `GDTEST_ANALYZER_ERROR`, `GDTEST_RUNTIME_ERROR`), and a parser error's message follows it.
`*.notest.gd` files are helpers other scripts load, and have no expected output.

`GodotScriptTests` runs every script through `Codalus.GDScript`'s tokenizer and parser: a parser error script must
fail with Godot's first error message, every other script must parse without errors, and the warnings Godot's parser
raises must match the `~~ WARNING` lines. The analyzer and runtime results are for the analyzer port.

To update them for a later Godot tag, copy the three folders again and update the tag here, in the ported files'
headers and in `THIRD-PARTY-NOTICES.md`.

## License

Godot Engine is under the MIT license:

```
Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md).
Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```
